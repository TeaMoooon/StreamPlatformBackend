using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.DTO.StaffDTO;
using StreamPlatformBackend.Models;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Models.Staff;
using StreamPlatformBackend.Services.NotificationService;
using System.Text.Json;

namespace StreamPlatformBackend.Services
{
    public interface IPlatformSanctionService
    {
        Task<(PlatformSanctionDto? sanction, string? error)> IssueAsync(int actorUserId, IssuePlatformSanctionDto dto);
        Task<(PlatformSanctionDto? sanction, string? error)> RevokeAsync(int actorUserId, long sanctionId, string? reason);
        Task<List<PlatformSanctionDto>> GetForUserAsync(int targetUserId, bool activeOnly = true);
        Task<List<PlatformSanctionDto>> GetActiveAsync(int take = 100);
        /// <summary>Marks overdue temporary sanctions as expired. Returns how many were expired.</summary>
        Task<int> ExpireOverdueAsync();
        Task<bool> BlocksLoginAsync(int userId);
        Task<bool> BlocksStreamingAsync(int userId);
        Task<bool> BlocksChatAsync(int userId);
        Task<string?> GetBlockMessageAsync(int userId, params string[] types);
        Task<ActiveBlockInfo?> GetActiveBlockAsync(int userId, params string[] types);
    }

    public sealed class ActiveBlockInfo
    {
        public long SanctionId { get; init; }
        public string Type { get; init; } = string.Empty;
        public string Reason { get; init; } = string.Empty;
        public DateTime? ExpiresAt { get; init; }
        public string Message { get; init; } = string.Empty;
    }

    public class PlatformSanctionService : IPlatformSanctionService
    {
        private readonly AppDbContext _context;
        private readonly IStaffAuditService _audit;
        private readonly INotificationRepository _notifications;
        private readonly INotificationSender _notificationSender;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<PlatformSanctionService> _logger;

        public PlatformSanctionService(
            AppDbContext context,
            IStaffAuditService audit,
            INotificationRepository notifications,
            INotificationSender notificationSender,
            IServiceScopeFactory scopeFactory,
            ILogger<PlatformSanctionService> logger)
        {
            _context = context;
            _audit = audit;
            _notifications = notifications;
            _notificationSender = notificationSender;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<(PlatformSanctionDto? sanction, string? error)> IssueAsync(int actorUserId, IssuePlatformSanctionDto dto)
        {
            if (dto.TargetUserId <= 0)
                return (null, "Не указан пользователь");

            var type = (dto.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (!PlatformSanctionTypes.IsKnown(type))
                return (null, "Неизвестный тип санкции");

            var reason = (dto.Reason ?? string.Empty).Trim();
            if (reason.Length < 3)
                return (null, "Укажите причину (минимум 3 символа)");
            if (reason.Length > 500)
                return (null, "Причина слишком длинная");

            var target = await _context.Users.FirstOrDefaultAsync(u => u.Id == dto.TargetUserId);
            if (target == null)
                return (null, "Пользователь не найден");

            if (dto.TargetUserId == actorUserId)
                return (null, "Нельзя применить санкцию к себе");

            var actorRole = UserRole.Normalize(
                await _context.Users.AsNoTracking()
                    .Where(u => u.Id == actorUserId)
                    .Select(u => u.Role)
                    .FirstOrDefaultAsync());

            // Strict outrank: peers and higher ranks cannot be sanctioned (Admin ↛ Owner/Admin).
            if (UserRole.Rank(actorRole) <= UserRole.Rank(target.Role))
                return (null, "Нельзя применить санкцию к пользователю с равным или более высоким рангом");

            if (!UserRole.TryValidateSanctionScope(actorRole, type, dto.DurationMinutes, out var scopeError))
                return (null, scopeError);

            await ExpireOverdueAsync();

            DateTime? expiresAt = null;
            if (dto.DurationMinutes is > 0)
                expiresAt = DateTime.UtcNow.AddMinutes(dto.DurationMinutes.Value);

            var sanction = new PlatformSanction
            {
                TargetUserId = dto.TargetUserId,
                Type = type,
                Status = PlatformSanctionStatuses.Active,
                Reason = reason,
                IssuedByUserId = actorUserId,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt
            };

            _context.PlatformSanctions.Add(sanction);
            await _context.SaveChangesAsync();

            await _audit.WriteAsync(
                actorUserId,
                StaffAuditActions.SanctionIssued,
                targetUserId: dto.TargetUserId,
                entityType: "PlatformSanction",
                entityId: sanction.Id.ToString(),
                details: $"{type}: {reason}");

            await NotifyUserAsync(
                dto.TargetUserId,
                sanction.Id,
                type,
                BuildIssueMessage(type, reason, expiresAt));

            if (type is PlatformSanctionTypes.StreamBan or PlatformSanctionTypes.FullBan)
            {
                try
                {
                    // Resolve via scope to avoid circular DI with StreamService -> IPlatformSanctionService.
                    using var scope = _scopeFactory.CreateScope();
                    var streams = scope.ServiceProvider.GetRequiredService<IStreamService>();
                    await streams.ForceTerminateActiveStreamAsync(
                        dto.TargetUserId,
                        reason: $"sanction:{type}:{sanction.Id}");
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to force-end stream after {Type} for user {TargetUserId}",
                        type, dto.TargetUserId);
                }
            }

            // Login/full ban must drop existing sessions: JWT validation checks session family
            // activity, so revoke → next authenticated request fails and the SPA reloads logged out.
            if (type is PlatformSanctionTypes.LoginBan or PlatformSanctionTypes.FullBan)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
                    await refreshTokens.RevokeAllForUserAsync(dto.TargetUserId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to revoke sessions after {Type} for user {TargetUserId}",
                        type, dto.TargetUserId);
                }
            }

            _logger.LogWarning(
                "Platform sanction {SanctionId} ({Type}) issued to user {TargetUserId} by {ActorUserId}",
                sanction.Id, type, dto.TargetUserId, actorUserId);

            return (await MapAsync(sanction.Id), null);
        }

        public async Task<(PlatformSanctionDto? sanction, string? error)> RevokeAsync(int actorUserId, long sanctionId, string? reason)
        {
            await ExpireOverdueAsync();

            var sanction = await _context.PlatformSanctions.FirstOrDefaultAsync(s => s.Id == sanctionId);
            if (sanction == null)
                return (null, "Санкция не найдена");

            if (sanction.Status != PlatformSanctionStatuses.Active)
                return (null, "Санкция уже не активна");

            var actorRole = UserRole.Normalize(
                await _context.Users.AsNoTracking()
                    .Where(u => u.Id == actorUserId)
                    .Select(u => u.Role)
                    .FirstOrDefaultAsync());

            var targetRole = UserRole.Normalize(
                await _context.Users.AsNoTracking()
                    .Where(u => u.Id == sanction.TargetUserId)
                    .Select(u => u.Role)
                    .FirstOrDefaultAsync());

            if (UserRole.Rank(actorRole) <= UserRole.Rank(targetRole))
                return (null, "Нельзя снять санкцию с пользователя с равным или более высоким рангом");

            var issuerRole = UserRole.Normalize(
                await _context.Users.AsNoTracking()
                    .Where(u => u.Id == sanction.IssuedByUserId)
                    .Select(u => u.Role)
                    .FirstOrDefaultAsync());

            if (UserRole.Rank(actorRole) < UserRole.Rank(issuerRole))
                return (null, "Нельзя снять санкцию, выданную сотрудником с более высоким рангом");

            sanction.Status = PlatformSanctionStatuses.Revoked;
            sanction.RevokedAt = DateTime.UtcNow;
            sanction.RevokedByUserId = actorUserId;
            sanction.RevokeReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

            await _context.SaveChangesAsync();

            await _audit.WriteAsync(
                actorUserId,
                StaffAuditActions.SanctionRevoked,
                targetUserId: sanction.TargetUserId,
                entityType: "PlatformSanction",
                entityId: sanction.Id.ToString(),
                details: sanction.RevokeReason);

            await NotifyUserAsync(
                sanction.TargetUserId,
                sanction.Id,
                sanction.Type,
                string.IsNullOrWhiteSpace(sanction.RevokeReason)
                    ? BuildRevokeMessage(sanction.Type, null)
                    : BuildRevokeMessage(sanction.Type, sanction.RevokeReason));

            return (await MapAsync(sanction.Id), null);
        }

        public async Task<List<PlatformSanctionDto>> GetForUserAsync(int targetUserId, bool activeOnly = true)
        {
            await ExpireOverdueAsync();

            var query = _context.PlatformSanctions.AsNoTracking()
                .Where(s => s.TargetUserId == targetUserId);

            if (activeOnly)
                query = query.Where(s => s.Status == PlatformSanctionStatuses.Active);

            var items = await query
                .OrderByDescending(s => s.CreatedAt)
                .Take(100)
                .Include(s => s.TargetUser)
                .Include(s => s.IssuedByUser)
                .Include(s => s.RevokedByUser)
                .ToListAsync();

            return items.Select(Map).ToList();
        }

        public async Task<List<PlatformSanctionDto>> GetActiveAsync(int take = 100)
        {
            await ExpireOverdueAsync();
            take = Math.Clamp(take, 1, 200);

            var items = await _context.PlatformSanctions.AsNoTracking()
                .Where(s => s.Status == PlatformSanctionStatuses.Active)
                .OrderByDescending(s => s.CreatedAt)
                .Take(take)
                .Include(s => s.TargetUser)
                .Include(s => s.IssuedByUser)
                .Include(s => s.RevokedByUser)
                .ToListAsync();

            return items.Select(Map).ToList();
        }

        public async Task<int> ExpireOverdueAsync()
        {
            var now = DateTime.UtcNow;
            var overdue = await _context.PlatformSanctions
                .Where(s => s.Status == PlatformSanctionStatuses.Active
                            && s.ExpiresAt != null
                            && s.ExpiresAt <= now)
                .ToListAsync();

            if (overdue.Count == 0) return 0;

            foreach (var s in overdue)
                s.Status = PlatformSanctionStatuses.Expired;

            await _context.SaveChangesAsync();

            foreach (var s in overdue)
            {
                try
                {
                    await NotifyUserAsync(
                        s.TargetUserId,
                        s.Id,
                        s.Type,
                        BuildExpireMessage(s.Type));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to notify user {UserId} about expired sanction {Id}", s.TargetUserId, s.Id);
                }
            }

            return overdue.Count;
        }

        private static string FriendlyType(string type) => type switch
        {
            PlatformSanctionTypes.Warning => "предупреждение",
            PlatformSanctionTypes.ChatMute => "мут чата",
            PlatformSanctionTypes.StreamBan => "бан стрима",
            PlatformSanctionTypes.LoginBan => "бан входа",
            PlatformSanctionTypes.FullBan => "полный бан",
            _ => type
        };

        private static string BuildIssueMessage(string type, string reason, DateTime? expiresAt)
        {
            var until = expiresAt.HasValue
                ? $" Срок: до {expiresAt.Value:dd.MM.yyyy HH:mm} UTC."
                : type == PlatformSanctionTypes.Warning
                    ? ""
                    : " Срок: бессрочно.";

            var headline = type switch
            {
                PlatformSanctionTypes.Warning => "Вам выдали предупреждение",
                PlatformSanctionTypes.ChatMute => "Вам выдали мут чата",
                PlatformSanctionTypes.StreamBan => "Вам выдали бан стрима",
                PlatformSanctionTypes.LoginBan => "Вам выдали бан входа",
                PlatformSanctionTypes.FullBan => "Вам выдали полный бан",
                _ => $"Вам выдали ограничение: {FriendlyType(type)}"
            };

            var appealHint = type == PlatformSanctionTypes.Warning
                ? ""
                : " Обжаловать можно в Настройки → Поддержка.";

            return $"{headline}. Причина: {reason}.{until}{appealHint}";
        }

        private static string BuildRevokeMessage(string type, string? reason)
        {
            var headline = type switch
            {
                PlatformSanctionTypes.Warning => "С вас сняли предупреждение",
                PlatformSanctionTypes.ChatMute => "С вас сняли мут чата",
                PlatformSanctionTypes.StreamBan => "С вас сняли бан стрима",
                PlatformSanctionTypes.LoginBan => "С вас сняли бан входа",
                PlatformSanctionTypes.FullBan => "С вас сняли полный бан",
                _ => $"С вас сняли ограничение ({FriendlyType(type)})"
            };

            return string.IsNullOrWhiteSpace(reason) ? $"{headline}." : $"{headline}: {reason}";
        }

        private static string BuildExpireMessage(string type) => type switch
        {
            PlatformSanctionTypes.Warning => "Срок предупреждения истёк",
            PlatformSanctionTypes.ChatMute => "Срок мута чата истёк — ограничение снято",
            PlatformSanctionTypes.StreamBan => "Срок бана стрима истёк — ограничение снято",
            PlatformSanctionTypes.LoginBan => "Срок бана входа истёк — ограничение снято",
            PlatformSanctionTypes.FullBan => "Срок полного бана истёк — ограничение снято",
            _ => $"Срок ограничения ({FriendlyType(type)}) истёк — ограничение снято"
        };

        public Task<bool> BlocksLoginAsync(int userId) =>
            HasActiveAsync(userId, PlatformSanctionTypes.LoginBan, PlatformSanctionTypes.FullBan);

        public Task<bool> BlocksStreamingAsync(int userId) =>
            HasActiveAsync(userId, PlatformSanctionTypes.StreamBan, PlatformSanctionTypes.FullBan);

        public Task<bool> BlocksChatAsync(int userId) =>
            HasActiveAsync(userId, PlatformSanctionTypes.ChatMute, PlatformSanctionTypes.FullBan);

        public async Task<string?> GetBlockMessageAsync(int userId, params string[] types)
        {
            var info = await GetActiveBlockAsync(userId, types);
            return info?.Message;
        }

        public async Task<ActiveBlockInfo?> GetActiveBlockAsync(int userId, params string[] types)
        {
            await ExpireOverdueAsync();

            var sanction = await _context.PlatformSanctions.AsNoTracking()
                .Where(s => s.TargetUserId == userId
                            && s.Status == PlatformSanctionStatuses.Active
                            && types.Contains(s.Type))
                .OrderByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync();

            if (sanction == null) return null;

            var typeLabel = FriendlyType(sanction.Type);
            var until = sanction.ExpiresAt.HasValue
                ? $"Срок: до {sanction.ExpiresAt.Value:dd.MM.yyyy HH:mm} UTC"
                : "Срок: бессрочно";

            var headline = sanction.Type switch
            {
                PlatformSanctionTypes.LoginBan => "Вход запрещён",
                PlatformSanctionTypes.ChatMute => "Чат недоступен",
                PlatformSanctionTypes.StreamBan => "Трансляция запрещена",
                PlatformSanctionTypes.FullBan => "Аккаунт заблокирован",
                _ => $"Ограничение: {typeLabel}"
            };

            return new ActiveBlockInfo
            {
                SanctionId = sanction.Id,
                Type = sanction.Type,
                Reason = sanction.Reason,
                ExpiresAt = sanction.ExpiresAt,
                Message = $"{headline} ({typeLabel}). {until}. Причина: {sanction.Reason}"
            };
        }

        private async Task NotifyUserAsync(int userId, long sanctionId, string type, string message)
        {
            var typeLabel = type switch
            {
                PlatformSanctionTypes.Warning => "Предупреждение",
                PlatformSanctionTypes.ChatMute => "Мут чата",
                PlatformSanctionTypes.StreamBan => "Бан стрима",
                PlatformSanctionTypes.LoginBan => "Бан входа",
                PlatformSanctionTypes.FullBan => "Полный бан",
                _ => "Наказание"
            };

            var notification = new NotificationModel
            {
                UserId = userId,
                Type = NotificationType.PlatformSanction,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    SanctionId = sanctionId,
                    Type = type,
                    Title = typeLabel,
                    Message = message
                }),
                CreatedAt = DateTime.UtcNow
            };
            await _notifications.CreateNotificationAsync(notification);
            try
            {
                await _notificationSender.SendToUserAsync(notification);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to push sanction notification to user {UserId}", userId);
            }
        }

        private async Task<bool> HasActiveAsync(int userId, params string[] types)
        {
            if (userId <= 0) return false;
            await ExpireOverdueAsync();

            return await _context.PlatformSanctions.AsNoTracking()
                .AnyAsync(s => s.TargetUserId == userId
                               && s.Status == PlatformSanctionStatuses.Active
                               && types.Contains(s.Type));
        }

        private async Task<PlatformSanctionDto?> MapAsync(long id)
        {
            var s = await _context.PlatformSanctions.AsNoTracking()
                .Include(x => x.TargetUser)
                .Include(x => x.IssuedByUser)
                .Include(x => x.RevokedByUser)
                .FirstOrDefaultAsync(x => x.Id == id);
            return s == null ? null : Map(s);
        }

        private static PlatformSanctionDto Map(PlatformSanction s) => new()
        {
            Id = s.Id,
            TargetUserId = s.TargetUserId,
            TargetNickname = s.TargetUser?.Nickname,
            Type = s.Type,
            Status = s.Status,
            Reason = s.Reason,
            IssuedByUserId = s.IssuedByUserId,
            IssuedByNickname = s.IssuedByUser?.Nickname,
            RevokedByUserId = s.RevokedByUserId,
            RevokedByNickname = s.RevokedByUser?.Nickname,
            RevokeReason = s.RevokeReason,
            CreatedAt = s.CreatedAt,
            ExpiresAt = s.ExpiresAt,
            RevokedAt = s.RevokedAt
        };
    }
}
