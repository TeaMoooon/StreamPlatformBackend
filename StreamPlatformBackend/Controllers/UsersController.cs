using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.DTO;
using StreamPlatformBackend.DTO.StreamDTO;
using StreamPlatformBackend.DTO.UserDTO;
using StreamPlatformBackend.Models.Stream;
using StreamPlatformBackend.Models.User;
using StreamPlatformBackend.Services;
using System.Security.Claims;

namespace StreamPlatformBackend.Controllers
{
    [ApiController]
    [Route("api/users")]
    public class UsersController : ControllerBase
    {
        private readonly IUserService _userService;
        private readonly ILogger<UsersController> _logger;
        private readonly IRefreshTokenService _refreshTokenService;
        private readonly ILoginHistoryService _loginHistory;
        private readonly IUserSecurityEventService _securityEvents;
        private readonly IAuthCookieService _authCookies;
        private readonly IStreamService _streamService;
        private readonly IPlatformSanctionService _platformSanctions;
        private readonly ICatalogCache _catalogCache;


        public UsersController(
            IUserService userService,
            IStreamService streamService,
            IRefreshTokenService refreshTokenService,
            ILoginHistoryService loginHistory,
            IUserSecurityEventService securityEvents,
            IAuthCookieService authCookies,
            IPlatformSanctionService platformSanctions,
            ICatalogCache catalogCache,
            ILogger<UsersController> logger)
        {
            _userService = userService;
            _refreshTokenService = refreshTokenService;
            _loginHistory = loginHistory;
            _securityEvents = securityEvents;
            _authCookies = authCookies;
            _logger = logger;
            _streamService = streamService;
            _platformSanctions = platformSanctions;
            _catalogCache = catalogCache;
        }

        /// <summary>
        /// Регистрация нового пользователя.
        /// </summary>
        /// <param name="dto">Данные для регистрации.</param>
        /// <response code="200">Пользователь успешно зарегистрирован. Возвращает id, email, nickname.</response>
        /// <response code="400">Неверные входные данные или email/nickname уже заняты.</response>
        /// <response code="500">Внутренняя ошибка сервера.</response>
        [HttpPost("register")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Register([FromBody] UserCreateDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            try
            {
                var user = await _userService.CreateUserAsync(dto);
                return Ok(new
                {
                    user.Id,
                    user.Email,
                    user.Nickname
                });
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning("Ошибка регистрации: {Message}", ex.Message);
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при регистрации пользователя с email {Email}", dto.Email);
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        /// <summary>
        /// Вход пользователя. Access/refresh выдаются в HttpOnly cookies (не в JSON).
        /// </summary>
        /// <param name="dto">Email/логин и пароль.</param>
        /// <response code="200">Авторизация успешна.</response>
        /// <response code="401">Неверный email или пароль.</response>
        /// <response code="500">Внутренняя ошибка сервера.</response>
        [HttpPost("login")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Login([FromBody] UserLoginDto dto)
        {
            var client = SessionClientInfo.FromRequest(Request);
            var login = await _userService.LoginAsync(dto.LoginOrEmail, dto.Password);

            if (login.User == null)
            {
                if (login.FailedUserId is int failedUserId)
                {
                    await _securityEvents.RecordAsync(
                        failedUserId,
                        UserSecurityActions.LoginFailed,
                        client.IpAddress,
                        client.DeviceLabel);
                }

                return Unauthorized(new { message = "Invalid login/email or password" });
            }

            var user = login.User;
            var loginBlock = await _platformSanctions.GetActiveBlockAsync(
                user.Id,
                PlatformSanctionTypes.LoginBan,
                PlatformSanctionTypes.FullBan);
            if (loginBlock != null)
            {
                await _securityEvents.RecordAsync(
                    user.Id,
                    UserSecurityActions.LoginBlocked,
                    client.IpAddress,
                    client.DeviceLabel,
                    LoginBlockDetail(loginBlock.Type));

                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = string.IsNullOrWhiteSpace(loginBlock.Message)
                        ? "Аккаунт заблокирован"
                        : loginBlock.Message
                });
            }

            var pair = await _refreshTokenService.IssueAsync(user, client);
            _authCookies.AppendAuthCookies(Response, Request, pair);

            await _loginHistory.RecordSuccessfulLoginAsync(
                user.Id,
                client.IpAddress,
                client.DeviceLabel);

            // Tokens stay in HttpOnly cookies — never expose them to JS.
            return Ok(new
            {
                authenticated = true,
                expiresIn = pair.ExpiresInSeconds
            });
        }

        /// <summary>
        /// Обмен refresh-токена на новую пару access + refresh (rotation).
        /// Refresh только из HttpOnly cookie (не из JSON body — XSS-устойчивее).
        /// </summary>
        [HttpPost("refresh")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Refresh()
        {
            var refreshToken = _authCookies.ReadRefreshToken(Request);

            if (string.IsNullOrWhiteSpace(refreshToken))
                return BadRequest(new { message = "Refresh token is required" });

            var pair = await _refreshTokenService.RotateAsync(
                refreshToken,
                SessionClientInfo.FromRequest(Request));
            if (pair == null)
            {
                _authCookies.ClearAuthCookies(Response, Request);
                return Unauthorized(new { message = "Invalid or expired refresh token" });
            }

            var refreshBlock = await _platformSanctions.GetActiveBlockAsync(
                pair.UserId,
                PlatformSanctionTypes.LoginBan,
                PlatformSanctionTypes.FullBan);
            if (refreshBlock != null)
            {
                var refreshClient = SessionClientInfo.FromRequest(Request);
                await _securityEvents.RecordAsync(
                    pair.UserId,
                    UserSecurityActions.LoginBlocked,
                    refreshClient.IpAddress,
                    refreshClient.DeviceLabel,
                    LoginBlockDetail(refreshBlock.Type));
                await _refreshTokenService.RevokeAllForUserAsync(pair.UserId);
                _authCookies.ClearAuthCookies(Response, Request);
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = string.IsNullOrWhiteSpace(refreshBlock.Message)
                        ? "Аккаунт заблокирован"
                        : refreshBlock.Message
                });
            }

            _authCookies.AppendAuthCookies(Response, Request, pair);

            return Ok(new
            {
                authenticated = true,
                expiresIn = pair.ExpiresInSeconds
            });
        }

        /// <summary>
        /// Отзыв refresh-токена (logout) и очистка auth cookies.
        /// Refresh только из HttpOnly cookie.
        /// </summary>
        [HttpPost("logout")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Logout()
        {
            var refreshToken = _authCookies.ReadRefreshToken(Request);

            int? loggedOutUserId = null;
            if (!string.IsNullOrWhiteSpace(refreshToken))
                loggedOutUserId = await _refreshTokenService.RevokeAsync(refreshToken);

            if (loggedOutUserId is > 0)
            {
                var client = SessionClientInfo.FromRequest(Request);
                await _securityEvents.RecordAsync(
                    loggedOutUserId.Value,
                    UserSecurityActions.Logout,
                    client.IpAddress,
                    client.DeviceLabel);
            }

            _authCookies.ClearAuthCookies(Response, Request);
            return Ok(new { message = "Logged out" });
        }



        /// <summary>
        /// Получить публичный профиль по никнейму.
        /// </summary>
        /// <param name="nickname">Никнейм пользователя.</param>
        /// <response code="200">Возвращает публичный профиль.</response>
        /// <response code="404">Пользователь не найден.</response>
        /// <response code="500">Внутренняя ошибка сервера.</response>
        [HttpGet("by-nickname/{nickname}")]
        public async Task<IActionResult> GetPublicProfileByNickname(string nickname)
        {
            try
            {
                var normalized = CatalogCacheKeys.NormalizeNickname(nickname);
                if (string.IsNullOrEmpty(normalized))
                    return NotFound(new { message = "Пользователь не найден" });

                var cacheKey = _catalogCache.ChannelKey(normalized);
                var dto = await _catalogCache.GetOrSetAsync(cacheKey, _catalogCache.ChannelTtl, async () =>
                {
                    var user = await _userService.GetUserByNameAsync(normalized);
                    if (user == null)
                        return null;

                    var profile = MapPublicProfile(user);
                    await _catalogCache.BindChannelAsync(user.Id, user.Nickname);
                    return profile;
                });

                if (dto == null)
                    return NotFound(new { message = "Пользователь не найден" });

                return Ok(dto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при получении публичного профиля для никнейма {Nickname}", nickname);
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        /// <summary>
        /// Public nickname search for header autocomplete (no email).
        /// </summary>
        [HttpGet("search")]
        [EnableRateLimiting("search")]
        public async Task<IActionResult> SearchUsers([FromQuery] string q = "", [FromQuery] int take = 8)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
                    return Ok(Array.Empty<object>());

                var users = await _userService.SearchUsersPublicAsync(q, take);
                var result = users.Select(u => new
                {
                    u.Id,
                    u.Nickname,
                    ProfileImage = GetMediaUrl(u.ProfileImage),
                    u.IsOnline,
                    u.StreamName
                });
                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка публичного поиска пользователей q={Query}", q);
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        /// <summary>
        /// Получить личный профиль текущего авторизованного пользователя.
        /// </summary>
        /// <response code="200">Возвращает личный профиль.</response>
        /// <response code="401">Пользователь не авторизован.</response>
        /// <response code="404">Пользователь не найден.</response>
        /// <response code="500">Внутренняя ошибка сервера.</response>
        [Authorize]
        [HttpGet("profile")]
        public async Task<IActionResult> GetMyProfile()
        {
            try
            {
                var userId = GetCurrentUserId();
                var user = await _userService.GetUserByIdAsync(userId);
                if (user == null) return NotFound(new { message = "Пользователь не найден" });

                var dto = new UserProfileDto
                {
                    Id = user.Id,
                    Email = user.Email,
                    Nickname = user.Nickname,
                    ProfileDescription = user.ProfileDescription,
                    ProfileImage = GetMediaUrl(user.ProfileImage),
                    BackgroundImage = GetMediaUrl(user.BackgroundImage),
                    RegistrationDate = user.RegistrationDate,
                    CashBalance = user.CashBalance,
                    IsOnline = user.IsOnline,
                    SocialLinks = user.SocialLinks.Select(link => new UserSocialLinkDto
                    {
                        Platform = link.Platform,
                        Url = link.Url
                    }).ToList()
                };

                return Ok(dto);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning("Не удалось получить ID текущего пользователя: {Message}", ex.Message);
                return Unauthorized(new { message = "Неверный токен авторизации" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при получении профиля текущего пользователя");
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        

        

        /// <summary>
        /// Получить текущий streamKey (только для авторизованного пользователя).
        /// </summary>
        /// <response code="200">Возвращает streamKey.</response>
        /// <response code="401">Не авторизован.</response>
        /// <response code="404">Пользователь не найден.</response>
        [Authorize]
        [HttpGet("stream-key")]
        [EnableRateLimiting("sensitive_read")]
        public async Task<IActionResult> GetMyStreamKey()
        {
            try
            {
                var userId = GetCurrentUserId();
                var user = await _userService.GetUserByIdAsync(userId);
                if (user == null) return NotFound(new { message = "Пользователь не найден" });

                var streamingBlocked = await _platformSanctions.BlocksStreamingAsync(userId);
                string? blockMessage = null;
                string? blockType = null;
                string? blockReason = null;
                DateTime? blockExpiresAt = null;
                long? blockSanctionId = null;

                if (streamingBlocked)
                {
                    var info = await _platformSanctions.GetActiveBlockAsync(
                        userId,
                        PlatformSanctionTypes.StreamBan,
                        PlatformSanctionTypes.FullBan);
                    if (info != null)
                    {
                        blockMessage = info.Message;
                        blockType = info.Type;
                        blockReason = info.Reason;
                        blockExpiresAt = info.ExpiresAt;
                        blockSanctionId = info.SanctionId;
                    }
                }

                return Ok(new
                {
                    streamKey = user.StreamKey,
                    streamingBlocked,
                    blockMessage,
                    blockType,
                    blockReason,
                    blockExpiresAt,
                    blockSanctionId
                });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Неверный токен авторизации" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при получении streamKey для {UserId}", GetCurrentUserIdSafe());
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        /// <summary>
        /// Получить список текущих стримов (публичный, с пагинацией).
        /// </summary>
        /// <param name="page">Номер страницы (по умолчанию 1)</param>
        /// <param name="pageSize">Количество стримов на страницу (по умолчанию 25)</param>
        [HttpGet("online/streams")]
        public async Task<IActionResult> GetOnlineStreams(
            int page = 1,
            int pageSize = 25,
            [FromQuery] int? categoryId = null,
            [FromQuery] string? tag = null)
        {
            try
            {
                if (page < 1) page = 1;
                if (pageSize < 1) pageSize = 25;

                var cacheKey = await _catalogCache.GetLivePageKeyAsync(page, pageSize, categoryId, tag);
                var cached = await _catalogCache.GetOrSetAsync(cacheKey, _catalogCache.LiveTtl, async () =>
                {
                    var (streams, totalCount) = await _userService.GetOnlineStreamersAsync(page, pageSize, categoryId, tag);
                    return new CachedLiveStreamsPage
                    {
                        TotalStreams = totalCount,
                        Streams = streams.Select(MapOnlineStreamCard).ToList()
                    };
                }) ?? new CachedLiveStreamsPage();

                foreach (var stream in cached.Streams)
                    stream.ViewerCount = StreamViewerStore.GetViewerCount(stream.UserId);

                return Ok(new
                {
                    Page = page,
                    PageSize = pageSize,
                    TotalStreams = cached.TotalStreams,
                    Streams = cached.Streams
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при получении списка текущих стримов");
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }






        /// <summary>
        /// Получить количество онлайн-пользователей (публичный).
        /// </summary>
        [HttpGet("online/count")]
        public async Task<IActionResult> GetOnlineUsersCount()
        {
            try
            {
                var count = await _userService.GetOnlineUsersCountAsync();
                return Ok(new { count });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при подсчёте онлайн-пользователей");
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        /// <summary>
        /// Проверка существования email (публичный — удобен для валидации на клиенте).
        /// </summary>
        [HttpGet("exists/email/{email}")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> CheckEmail(string email)
        {
            try
            {
                var exists = await _userService.EmailExistsAsync(email);
                return Ok(new { exists });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при проверке существования email {Email}", email);
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        /// <summary>
        /// Проверка существования никнейма (публичный, тот же лимит, что у входа).
        /// </summary>
        [HttpGet("exists/nickname/{nickname}")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> CheckNickname(string nickname)
        {
            try
            {
                var exists = await _userService.NicknameExistsAsync(nickname);
                return Ok(new { exists });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при проверке существования никнейма {Nickname}", nickname);
                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }

        // -------------------------
        // Helpers
        // -------------------------
        private static string? LoginBlockDetail(string type) =>
            type is PlatformSanctionTypes.LoginBan or PlatformSanctionTypes.FullBan ? type : null;

        private int GetCurrentUserId()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var id))
                throw new UnauthorizedAccessException("Неверный токен авторизации");
            return id;
        }

        // Возвращает id если он есть, иначе -1 (для логирования в catch-блоках)
        private int GetCurrentUserIdSafe()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (int.TryParse(userIdClaim, out var id)) return id;
            return -1;
        }

        // Внутри UsersController
        private string GetMediaUrl(string? path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            return path.StartsWith("/") ? path : $"/media/{path}";
        }

        private async Task<UserModel> GetCurrentUserAsync()
        {
            var userId = GetCurrentUserId();
            var user = await _userService.GetUserByIdAsync(userId);
            if (user == null) throw new ArgumentException("Пользователь не найден");
            return user;
        }

        private string GetStreamMediaUrl(int userId, int streamId, string? filename)
        {
            if (string.IsNullOrEmpty(filename)) return string.Empty;
            return filename.StartsWith("/") ? filename : $"/media/users/{userId}/streams/{streamId}/{filename}";
        }

        private static PublicStreamCardDto? MapPublicStream(StreamModel? stream)
        {
            if (stream == null)
                return null;

            return new PublicStreamCardDto
            {
                Id = stream.Id,
                StreamName = stream.StreamName,
                PreviewUrl = stream.PreviewUrl,
                TotalViews = stream.TotalViews,
                StartedAt = stream.StartedAt,
                EndedAt = stream.EndedAt,
                IsLive = stream.IsLive,
                CategoryId = stream.CategoryId,
                PublicId = stream.PublicId ?? string.Empty
            };
        }

        private UserPublicProfileDto MapPublicProfile(UserModel user)
        {
            return new UserPublicProfileDto
            {
                Id = user.Id,
                Nickname = user.Nickname,
                ProfileDescription = user.ProfileDescription,
                ProfileImage = GetMediaUrl(user.ProfileImage),
                BackgroundImage = GetMediaUrl(user.BackgroundImage),
                RegistrationDate = user.RegistrationDate,
                IsOnline = user.IsOnline,
                CurrentStream = MapPublicStream(user.CurrentStream),
                SocialLinks = user.SocialLinks.Select(link => new UserSocialLinkDto
                {
                    Platform = link.Platform,
                    Url = link.Url
                }).ToList()
            };
        }

        private OnlineUserListDto MapOnlineStreamCard(OnlineUserListDto stream)
        {
            return new OnlineUserListDto
            {
                UserId = stream.UserId,
                Nickname = stream.Nickname,
                ProfileImage = GetMediaUrl(stream.ProfileImage),
                IsOnline = stream.IsOnline,
                StreamersLeague = stream.StreamersLeague,
                PreviewUrl = ResolveOnlinePreviewUrl(stream),
                StreamName = stream.StreamName,
                StreamId = stream.StreamId,
                TotalViews = stream.TotalViews,
                ViewerCount = 0,
                CategoryId = stream.CategoryId,
                CategoryName = stream.CategoryName
            };
        }

        private string ResolveOnlinePreviewUrl(OnlineUserListDto stream)
        {
            if (!string.IsNullOrWhiteSpace(stream.PreviewUrl))
            {
                var preview = GetStreamMediaUrl(stream.UserId, stream.StreamId ?? 0, stream.PreviewUrl);
                if (!string.IsNullOrEmpty(preview))
                    return preview;
            }

            return GetMediaUrl(stream.ProfileImage);
        }


        /// <summary>
        /// Получает историю стримов указанного пользователя.
        /// Возвращает только стримы, для которых существует запись (архив).
        /// Поддерживает пагинацию.
        /// </summary>
        /// <param name="nickname">Никнейм стримера.</param>
        /// <param name="page">Номер страницы (начиная с 1).</param>
        /// <param name="pageSize">Количество элементов на странице.</param>
        /// <returns>
        /// Объект с информацией о странице и списком стримов:
        /// <para>• Page — номер текущей страницы</para>
        /// <para>• PageSize — количество элементов на странице</para>
        /// <para>• TotalStreams — общее количество стримов с записью</para>
        /// <para>• Streams — массив объектов StreamHistoryItemDto</para>
        /// </returns>
        /// <response code="200">История стримов успешно получена.</response>
        /// <response code="404">Пользователь с таким никнеймом не найден.</response>
        /// <response code="500">Ошибка на стороне сервера.</response>
        [HttpGet("{nickname}/streams/history")]
        public async Task<IActionResult> GetUserStreamHistory(
            string nickname, int page = 1, int pageSize = 25)
        {
            try
            {
                if (page < 1) page = 1;
                if (pageSize < 1) pageSize = 25;

                var user = await _userService.GetUserByNameAsync(nickname);
                if (user == null)
                    return NotFound(new { message = "Пользователь не найден" });

                // Получаем все стримы пользователя
                var streams = await _userService.GetUserStreamHistoryAsync(user.Id);

                // Фильтруем только стримы, где есть запись
                var recordedStreams = streams
                    .Where(s => !string.IsNullOrEmpty(s.RecordPath))
                    .OrderByDescending(s => s.StartedAt)
                    .ToList();

                // Пагинация
                var pagedStreams = recordedStreams
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                // DTO
                var result = pagedStreams.Select(s => new StreamHistoryItemDto
                {
                    Id = s.Id,
                    StartedAt = s.StartedAt,
                    EndedAt = s.EndedAt,
                    HasRecord = !string.IsNullOrEmpty(s.RecordPath),
                    RecordPath = null,
                    StreamName = s.StreamName,
                    CategoryName = s.Category?.Name,
                    Tags = s.Tags.Select(st => st.Tag.Name).ToList()

                }).ToList();

                return Ok(new
                {
                    Page = page,
                    PageSize = pageSize,
                    TotalStreams = recordedStreams.Count,
                    Streams = result
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Ошибка при получении истории стримов пользователя {Nickname}", nickname);

                return StatusCode(500, new { message = "Внутренняя ошибка сервера" });
            }
        }





    }
}
