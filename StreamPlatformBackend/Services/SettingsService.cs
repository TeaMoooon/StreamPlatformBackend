using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.DTO;
using StreamPlatformBackend.DTO.StreamDTO;
using StreamPlatformBackend.DTO.UserDTO;
using StreamPlatformBackend.Models.Stream;
using StreamPlatformBackend.Models.User;
using StreamPlatformBackend.Services.NotificationService;
using System.Globalization;

namespace StreamPlatformBackend.Services
{
    public interface ISettingsService 
    {
        /// <summary>Обновление профиля пользователя.</summary>
        /// <param name="userId">Id пользователя.</param>
        /// <param name="dto">Данные профиля.</param>
        /// <param name="keepRefreshToken">
        /// После смены пароля все сеансы кроме этого refresh отзываются.
        /// </param>
        Task UpdateUserProfileAsync(int userId, UserUpdateDataDto dto, string? keepRefreshToken = null);
        Task<string> RegenerateStreamKeyAsync(int userId);
        
        // Stream settings
        Task<bool> UpdateStreamSettingsAsync(int userId, StreamUpdateDto dto);
        Task<string> UploadStreamPreviewForUserAsync(int userId, IFormFile file);
        Task<(List<StreamCategoryForSettingsDto> categories, int totalCount)> GetCategoriesAsync(string? search, int page, int pageSize);



    }
    public class SettingsService : ISettingsService
    {
        private readonly AppDbContext _context;
        private readonly IPasswordHasherService _passwordHasher;
        private readonly IRefreshTokenService _refreshTokens;
        private readonly ILogger<SettingsService> _logger;
        private readonly ICatalogCache _catalogCache;
        private readonly IImageUploadValidator _imageUploadValidator;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly string _mediaPath;
        public SettingsService(AppDbContext context, IConfiguration configuration, 
                               IPasswordHasherService passwordHasher, INotificationRepository notificationRepository, 
                               INotificationSender notificationSender, ILogger<SettingsService> logger,
                               ICatalogCache catalogCache,
                               IImageUploadValidator imageUploadValidator,
                               IRefreshTokenService refreshTokens,
                               IServiceScopeFactory scopeFactory)
        {
            _context = context;
            _passwordHasher = passwordHasher;
            _refreshTokens = refreshTokens;
            _logger = logger;
            _mediaPath = configuration["Media:Path"];
            _catalogCache = catalogCache;
            _imageUploadValidator = imageUploadValidator;
            _scopeFactory = scopeFactory;
        }

        // ==================================================
        // User settings
        // ==================================================
        public async Task UpdateUserProfileAsync(int userId, UserUpdateDataDto dto, string? keepRefreshToken = null)
        {
            try
            {
                var user = await _context.Users
                    .Include(u => u.SocialLinks)
                    .FirstOrDefaultAsync(u => u.Id == userId);

                if (user == null)
                    throw new ArgumentException("Пользователь не найден");

                var previousNickname = user.Nickname;
                bool hasChanges = false;

                hasChanges |= await UpdateEmailAsync(user, dto.Email, dto.CurrentPassword);
                hasChanges |= await UpdateNicknameAsync(user, dto.Nickname);
                hasChanges |= UpdateProfileDescription(user, dto.ProfileDescription);
                hasChanges |= UpdateSocialLinks(user, dto.SocialLinks);
                hasChanges |= UpdateRecordEnabled(user, dto.RecordEnabled);
                var passwordChanged = await UpdatePasswordAsync(user, dto.CurrentPassword, dto.NewPassword);
                hasChanges |= passwordChanged;

                // Файлы
                if (dto.ProfileImage != null)
                {
                    await UpdateProfileImageAsync(user, dto.ProfileImage);
                    hasChanges = true;
                }

                if (dto.BackgroundImage != null)
                {
                    await UpdateBackgroundImageAsync(user, dto.BackgroundImage);
                    hasChanges = true;
                }

                if (hasChanges)
                {
                    await _context.SaveChangesAsync();
                    await InvalidateCatalogAsync(userId, previousNickname, user.Nickname);
                }

                if (passwordChanged)
                {
                    if (!string.IsNullOrWhiteSpace(keepRefreshToken))
                    {
                        await _refreshTokens.RevokeAllExceptAsync(userId, keepRefreshToken);
                        _logger.LogInformation(
                            "Password changed for user {UserId}: other sessions revoked",
                            userId);
                    }
                    else
                    {
                        await _refreshTokens.RevokeAllForUserAsync(userId);
                        _logger.LogWarning(
                            "Password changed for user {UserId} without current refresh cookie — all sessions revoked",
                            userId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при обновлении профиля пользователя {UserId}", userId);
                throw;
            }
        }




        public async Task<string> RegenerateStreamKeyAsync(int userId)
        {
            // Terminate under the OLD key first (separate DbContext) so we do not overwrite
            // ForceTerminate's IsOnline/CurrentStream cleared flags with a stale tracked entity.
            // Fail-closed: never rotate if terminate throws — otherwise OBS can keep publishing
            // under the old key name while the DB already accepts a new key.
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var streams = scope.ServiceProvider.GetRequiredService<IStreamService>();
                await streams.ForceTerminateActiveStreamAsync(userId, reason: "stream_key_rotated");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to terminate active stream before key rotate for {UserId}", userId);
                throw new InvalidOperationException(
                    "Не удалось завершить активный эфир перед сменой ключа. Повторите попытку.",
                    ex);
            }

            try
            {
                var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId)
                    ?? throw new ArgumentException("Пользователь не найден");

                var newStreamKey = GenerateStreamKey(userId);
                user.StreamKey = newStreamKey;
                await _context.SaveChangesAsync();

                return newStreamKey;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при пересоздании StreamKey для пользователя {UserId}", userId);
                throw;
            }
        }



        // ============== User private methods=========

        private async Task<bool> UpdateEmailAsync(UserModel user, string? email, string? currentPassword)
        {
            if (string.IsNullOrEmpty(email) || user.Email == email.ToLower())
                return false;

            if (string.IsNullOrEmpty(currentPassword))
                throw new ArgumentException("Текущий пароль обязателен для смены почты");

            if (!_passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
                throw new ArgumentException("Текущий пароль неверен");

            if (!IsValidEmail(email))
                throw new ArgumentException("Неверный формат email");

            if (await EmailExistsAsync(email))
                throw new ArgumentException("Email уже используется");

            user.Email = email.ToLower();
            return true;
        }


        private async Task<bool> UpdateNicknameAsync(UserModel user, string? nickname)
        {
            if (string.IsNullOrEmpty(nickname) || user.Nickname == nickname.ToLower())
                return false;

            if (nickname.Length is < 3 or > 50)
                throw new ArgumentException("Никнейм должен быть от 3 до 50 символов");

            if (await NicknameExistsAsync(nickname))
                throw new ArgumentException("Никнейм уже используется");

            var normalized = nickname.ToLower();
            var now = DateTime.UtcNow;

            var activeHistory = await _context.UserNicknameHistories
                .Where(h => h.UserId == user.Id && h.EndedAt == null)
                .OrderByDescending(h => h.SetAt)
                .FirstOrDefaultAsync();

            if (activeHistory != null)
                activeHistory.EndedAt = now;

            await _context.UserNicknameHistories.AddAsync(new UserNicknameHistory
            {
                UserId = user.Id,
                Nickname = normalized,
                SetAt = now,
                EndedAt = null
            });

            user.Nickname = normalized;
            return true;
        }


        private bool UpdateProfileDescription(UserModel user, string? description)
        {
            if (description == null || user.ProfileDescription == description)
                return false;

            if (description.Length > 500)
                throw new ArgumentException("Описание не должно превышать 500 символов");

            user.ProfileDescription = description;
            return true;
        }


        private bool UpdateSocialLinks(UserModel user, List<SocialLinkDto>? links)
        {
            if (links == null)
                return false;

            bool changed = false;

            var toRemove = user.SocialLinks
                .Where(s => !links.Any(n => n.Platform == s.Platform))
                .ToList();

            if (toRemove.Any())
            {
                _context.UserSocialLinks.RemoveRange(toRemove);
                changed = true;
            }

            foreach (var newLink in links)
            {
                var existing = user.SocialLinks.FirstOrDefault(s => s.Platform == newLink.Platform);

                if (existing != null)
                {
                    if (existing.Url != newLink.Url)
                    {
                        existing.Url = newLink.Url;
                        changed = true;
                    }
                }
                else
                {
                    user.SocialLinks.Add(new UserSocialLink
                    {
                        UserId = user.Id,
                        Platform = newLink.Platform,
                        Url = newLink.Url
                    });
                    changed = true;
                }
            }

            return changed;
        }


        private bool UpdateRecordEnabled(UserModel user, bool recordEnabled)
        {
            if (user.RecordEnabled == recordEnabled)
                return false;

            user.RecordEnabled = recordEnabled;
            return true;
        }


        private async Task<bool> UpdatePasswordAsync(
                                    UserModel user,
                                    string? currentPassword,
                                    string? newPassword)
        {
            if (string.IsNullOrEmpty(newPassword))
                return false;

            if (string.IsNullOrEmpty(currentPassword))
                throw new ArgumentException("Текущий пароль обязателен для смены пароля");

            if (!_passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
                throw new ArgumentException("Текущий пароль неверен");

            var passwordError = PasswordRules.ValidateNewPassword(newPassword);
            if (passwordError != null)
                throw new ArgumentException(passwordError);

            user.PasswordHash = _passwordHasher.HashPassword(newPassword);
            return true;
        }
        private bool IsValidEmail(string email)
        {
            try
            {
                var addr = new System.Net.Mail.MailAddress(email);
                return addr.Address == email;
            }
            catch
            {
                return false;
            }
        }
        private async Task<bool> EmailExistsAsync(string email)
        {
            return await _context.Users.AsNoTracking().AnyAsync(u => u.Email == email.ToLower());
        }
        private async Task<bool> NicknameExistsAsync(string nickname)
        {
            return await _context.Users.AsNoTracking().AnyAsync(u => u.Nickname == nickname.ToLower());
        }
        private static string GenerateStreamKey(int userId)
        {
            return $"live_{userId}_{Guid.NewGuid():N}";
        }
        private async Task UpdateProfileImageAsync(UserModel user, IFormFile file)
        {
            await SaveUserImageAsync(user, file, "profile");
        }
        private async Task UpdateBackgroundImageAsync(UserModel user, IFormFile file)
        {
            await SaveUserImageAsync(user, file, "background");
        }
        private async Task SaveUserImageAsync(UserModel user, IFormFile file, string type)
        {
            if (user == null)
                throw new ArgumentException("Пользователь не найден");

            if (type is not ("profile" or "background"))
                throw new ArgumentException("Неверный тип изображения");

            var validated = await _imageUploadValidator.ValidateAsync(file);

            string baseMediaPath = _mediaPath ?? "/var/www/streamplatform/media";
            var folderPath = Path.Combine(baseMediaPath, "users", user.Id.ToString());
            Directory.CreateDirectory(folderPath);

            // Unique name so nginx/browser cache (expires 30d on /media/) cannot serve a stale image.
            var fileName = $"{type}_{Guid.NewGuid():N}{validated.Extension}";
            var fullPath = Path.Combine(folderPath, fileName);
            await File.WriteAllBytesAsync(fullPath, validated.Content);

            var previousUrl = type == "profile" ? user.ProfileImage : user.BackgroundImage;
            TryDeletePreviousUserImage(baseMediaPath, user.Id, previousUrl, type);

            // URL для фронтенда (через Nginx /media/)
            string url = $"/media/users/{user.Id}/{fileName}";

            if (type == "profile") user.ProfileImage = url;
            else user.BackgroundImage = url;
        }

        /// <summary>
        /// Removes the previous profile/background file when it belongs to this user folder.
        /// Ignores static defaults like /img/avatars/default.png.
        /// </summary>
        private void TryDeletePreviousUserImage(string baseMediaPath, int userId, string? previousUrl, string type)
        {
            if (string.IsNullOrWhiteSpace(previousUrl))
                return;

            var pathOnly = previousUrl.Split('?', 2)[0];
            var prefix = $"/media/users/{userId}/";
            if (!pathOnly.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return;

            var fileName = Path.GetFileName(pathOnly);
            if (string.IsNullOrEmpty(fileName))
                return;

            // Legacy fixed names (profile.jpg) and versioned names (profile_{guid}.jpg).
            var isLegacy = fileName.StartsWith(type + ".", StringComparison.OrdinalIgnoreCase);
            var isVersioned = fileName.StartsWith(type + "_", StringComparison.OrdinalIgnoreCase);
            if (!isLegacy && !isVersioned)
                return;

            var fullPath = Path.Combine(baseMediaPath, "users", userId.ToString(), fileName);
            try
            {
                if (File.Exists(fullPath))
                    File.Delete(fullPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete previous {Type} image for user {UserId}: {Path}", type, userId, fullPath);
            }
        }


        /* Закоментировано до выяснения необходимости из-за вида ключа (live_id_key)

         private async Task<bool> StreamKeyExistsAsync(string streamKey)
        {
            return await _context.Users.AnyAsync(u => u.StreamKey == streamKey);
        }*/




        // ========================== Stream settings ===============================
        public async Task<bool> UpdateStreamSettingsAsync(int userId, StreamUpdateDto dto)
        {
            var user = await _context.Users
                .Include(u => u.CurrentStream)
                    .ThenInclude(s => s!.Tags)
                .FirstOrDefaultAsync(u => u.Id == userId);
            var stream = user?.CurrentStream;
            if (stream == null || stream.EndedAt != null) return false;

            if (!string.IsNullOrEmpty(dto.StreamName))
                await UpdateStreamNameAsync(stream, dto.StreamName);

            if (dto.PreviewImage != null)
                await UploadStreamPreviewAsync(stream, dto.PreviewImage);

            if (dto.CategoryId.HasValue)
                await UpdateStreamCategoryAsync(stream, dto.CategoryId.Value);

            if (dto.Tags != null)
                await UpdateStreamTagsAsync(stream, dto.Tags.ToList());

            await _context.SaveChangesAsync();
            await InvalidateCatalogAsync(userId, user!.Nickname);
            return true;
        }

        public async Task<string> UploadStreamPreviewForUserAsync(int userId, IFormFile file)
        {
            var user = await _context.Users
                .Include(u => u.CurrentStream)
                .FirstOrDefaultAsync(u => u.Id == userId)
                ?? throw new ArgumentException("Пользователь не найден");

            var liveStream = user.CurrentStream is { EndedAt: null } stream ? stream : null;
            if (liveStream != null)
            {
                var url = await UploadStreamPreviewAsync(liveStream, file);
                user.LastPreviewUrl = url;
                await _context.SaveChangesAsync();
                await InvalidateCatalogAsync(userId, user.Nickname);
                return url;
            }

            var offlineUrl = await UploadOfflineStreamPreviewAsync(user, file);
            user.LastPreviewUrl = offlineUrl;
            await _context.SaveChangesAsync();
            await InvalidateCatalogAsync(userId, user.Nickname);
            return offlineUrl;
        }

        public async Task<(List<StreamCategoryForSettingsDto> categories, int totalCount)> GetCategoriesAsync(string? search, int page, int pageSize)
        {
            var query = _context.StreamCategories.AsQueryable();
            var searchNorm = string.IsNullOrWhiteSpace(search)
                ? null
                : search.Trim().ToLowerInvariant();

            // Поиск только по имени
            if (searchNorm != null)
                query = query.Where(c => c.Name!.ToLower().Contains(searchNorm));

            int total = await query.CountAsync();

            // With search: exact → prefix → substring, then A–Z; without search: A–Z only
            var ordered = searchNorm != null
                ? query
                    .OrderByDescending(c => c.Name!.ToLower() == searchNorm)
                    .ThenByDescending(c => c.Name!.ToLower().StartsWith(searchNorm))
                    .ThenBy(c => c.Name)
                : query.OrderBy(c => c.Name);

            var items = await ordered
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(c => new StreamCategoryForSettingsDto
                {
                    Id = c.Id,
                    Name = c.Name!,
                    BannerImageUrl = c.BannerImageUrl
                })
                .ToListAsync();

            return (items, total);
        }









        // ====================== Stream private methods ========================
        private Task UpdateStreamNameAsync(StreamModel stream, string name)
        {
            stream.StreamName = name.Trim();
            return Task.CompletedTask;
        }

        private async Task UpdateStreamCategoryAsync(StreamModel stream, int categoryId)
        {
            var category = await _context.StreamCategories
                .FirstOrDefaultAsync(c => c.Id == categoryId);

            if (category == null)
                throw new ArgumentException($"Category {categoryId} not found");

            stream.CategoryId = category.Id;
        }

        private async Task UpdateStreamTagsAsync(StreamModel stream, List<string> slugs)
        {
            slugs = slugs
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToLower())
                .Distinct()
                .ToList();

            var existingTags = await _context.Tags
                .Where(t => slugs.Contains(t.Slug))
                .ToListAsync();

            var missing = slugs.Except(existingTags.Select(t => t.Slug));
            foreach (var slug in missing)
            {
                var tag = new TagModel
                {
                    Slug = slug,
                    Name = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(slug)
                };

                existingTags.Add(tag);
                _context.Tags.Add(tag);
            }

            await _context.SaveChangesAsync();

            var targetIds = existingTags.Select(t => t.Id).ToList();
            var currentIds = stream.Tags.Select(t => t.TagId).ToList();

            var toAdd = targetIds.Except(currentIds);
            foreach (var id in toAdd)
                stream.Tags.Add(new StreamTagModel { StreamId = stream.Id, TagId = id });

            var toRemove = currentIds.Except(targetIds);
            stream.Tags = new HashSet<StreamTagModel>(stream.Tags
                .Where(t => !toRemove.Contains(t.TagId)));
        }

        private async Task<string> UploadStreamPreviewAsync(StreamModel stream, IFormFile file)
        {
            var validated = await _imageUploadValidator.ValidateAsync(file);

            string baseMediaPath = _mediaPath ?? "/var/www/streamplatform/media";
            var folderPath = Path.Combine(baseMediaPath, "users", stream.UserId.ToString(), "streams", stream.Id.ToString());

            Directory.CreateDirectory(folderPath);

            string fileName = $"preview{validated.Extension}";
            string fullPath = Path.Combine(folderPath, fileName);
            await File.WriteAllBytesAsync(fullPath, validated.Content);

            string url = $"/media/users/{stream.UserId}/streams/{stream.Id}/{fileName}";
            stream.PreviewUrl = url;

            return url;
        }

        private async Task<string> UploadOfflineStreamPreviewAsync(UserModel user, IFormFile file)
        {
            var validated = await _imageUploadValidator.ValidateAsync(file);

            string baseMediaPath = _mediaPath ?? "/var/www/streamplatform/media";
            var folderPath = Path.Combine(baseMediaPath, "users", user.Id.ToString());

            Directory.CreateDirectory(folderPath);

            string fileName = $"stream-preview{validated.Extension}";
            string fullPath = Path.Combine(folderPath, fileName);
            await File.WriteAllBytesAsync(fullPath, validated.Content);

            return $"/media/users/{user.Id}/{fileName}";
        }

        private async Task InvalidateCatalogAsync(int userId, params string?[] nicknames)
        {
            try
            {
                await _catalogCache.InvalidateLiveListsAsync();
                await _catalogCache.InvalidateChannelAsync(userId, nicknames);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to invalidate catalog cache for user {UserId}", userId);
            }
        }
    }
}
