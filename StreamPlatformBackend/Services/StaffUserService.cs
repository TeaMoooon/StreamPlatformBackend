using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.DTO.StaffDTO;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Models.User;

namespace StreamPlatformBackend.Services
{
    public interface IStaffUserService
    {
        Task<List<StaffUserSearchDto>> SearchAsync(string query, int take = 20);
        Task<List<StaffColleagueDto>> ListColleaguesAsync(string actorRole, string? queue);
        Task<StaffUserDetailDto?> GetByIdAsync(int userId);
        Task<List<StaffHistorySanctionDto>?> ListSanctionHistoryAsync(int userId, int take, long? beforeId);
        Task<List<StaffHistoryTicketDto>?> ListTicketHistoryAsync(int userId, int take, long? beforeId, int actorUserId, string actorRole);
        Task<List<StaffHistoryReportDto>?> ListReportHistoryAsync(int userId, int take, long? beforeId, int actorUserId, string actorRole);
        Task<List<StaffHistoryLoginDto>?> ListLoginHistoryAsync(int userId, int take, long? beforeId);
        Task<List<StaffHistorySecurityDto>?> ListSecurityHistoryAsync(int userId, int take, long? beforeId, string? action = null);
        Task<(StaffUserDetailDto? user, string? error)> SetRoleAsync(int actorUserId, string actorRole, int targetUserId, string newRole);
    }

    public class StaffUserService : IStaffUserService
    {
        private readonly AppDbContext _context;
        private readonly IStaffAuditService _audit;
        private readonly IRefreshTokenService _refreshTokens;
        private readonly ILogger<StaffUserService> _logger;

        public StaffUserService(
            AppDbContext context,
            IStaffAuditService audit,
            IRefreshTokenService refreshTokens,
            ILogger<StaffUserService> logger)
        {
            _context = context;
            _audit = audit;
            _refreshTokens = refreshTokens;
            _logger = logger;
        }

        public async Task<List<StaffUserSearchDto>> SearchAsync(string query, int take = 20)
        {
            take = Math.Clamp(take, 1, 50);
            var q = (query ?? string.Empty).Trim();
            if (q.Length < 1)
                return new List<StaffUserSearchDto>();

            var now = DateTime.UtcNow;
            IQueryable<UserModel> users = _context.Users.AsNoTracking();

            if (int.TryParse(q, out var id))
            {
                users = users.Where(u => u.Id == id || u.Nickname.ToLower().Contains(q.ToLower()));
            }
            else
            {
                var lower = q.ToLowerInvariant();
                users = users.Where(u =>
                    u.Nickname.ToLower().Contains(lower) ||
                    u.Email.ToLower().Contains(lower));
            }

            var rows = await users
                .OrderBy(u => u.Nickname)
                .Take(take)
                .Select(u => new
                {
                    u.Id,
                    u.Nickname,
                    u.Email,
                    u.Role,
                    CreatedAt = u.RegistrationDate,
                    ActiveSanctionCount = _context.PlatformSanctions.Count(s =>
                        s.TargetUserId == u.Id &&
                        s.Status == PlatformSanctionStatuses.Active &&
                        (s.ExpiresAt == null || s.ExpiresAt > now))
                })
                .ToListAsync();

            return rows.Select(u => new StaffUserSearchDto
            {
                Id = u.Id,
                Nickname = u.Nickname,
                Email = u.Email,
                Role = UserRole.Normalize(u.Role),
                CreatedAt = u.CreatedAt,
                ActiveSanctionCount = u.ActiveSanctionCount
            }).ToList();
        }

        public async Task<StaffUserDetailDto?> GetByIdAsync(int userId)
        {
            var now = DateTime.UtcNow;
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return null;

            var sanctions = await _context.PlatformSanctions
                .AsNoTracking()
                .Where(s =>
                    s.TargetUserId == userId &&
                    s.Status == PlatformSanctionStatuses.Active &&
                    (s.ExpiresAt == null || s.ExpiresAt > now))
                .OrderByDescending(s => s.CreatedAt)
                .Take(20)
                .Select(s => new StaffUserSanctionBriefDto
                {
                    Id = s.Id,
                    Type = s.Type,
                    Reason = s.Reason,
                    CreatedAt = s.CreatedAt,
                    ExpiresAt = s.ExpiresAt
                })
                .ToListAsync();

            return new StaffUserDetailDto
            {
                Id = user.Id,
                Nickname = user.Nickname,
                Email = user.Email,
                Role = UserRole.Normalize(user.Role),
                CreatedAt = user.RegistrationDate,
                ActiveSanctionCount = sanctions.Count,
                ActiveSanctions = sanctions
            };
        }

        public Task<List<StaffHistorySanctionDto>?> ListSanctionHistoryAsync(int userId, int take, long? beforeId)
        {
            return PageAsync(userId, take, beforeId, (size, cursor) =>
                _context.PlatformSanctions.AsNoTracking()
                    .Where(s => s.TargetUserId == userId && (cursor == null || s.Id < cursor))
                    .OrderByDescending(s => s.Id)
                    .Take(size)
                    .Select(s => new StaffHistorySanctionDto
                    {
                        Id = s.Id,
                        Type = s.Type,
                        Status = s.Status,
                        Reason = s.Reason,
                        IssuedByNickname = s.IssuedByUser != null ? s.IssuedByUser.Nickname : null,
                        CreatedAt = s.CreatedAt,
                        ExpiresAt = s.ExpiresAt,
                        RevokedByNickname = s.RevokedByUser != null ? s.RevokedByUser.Nickname : null,
                        RevokeReason = s.RevokeReason,
                        RevokedAt = s.RevokedAt
                    })
                    .ToListAsync());
        }

        public async Task<List<StaffColleagueDto>> ListColleaguesAsync(string actorRole, string? queue)
        {
            var role = UserRole.Normalize(actorRole);
            var tickets = string.Equals(queue, "tickets", StringComparison.OrdinalIgnoreCase);
            var reports = string.Equals(queue, "reports", StringComparison.OrdinalIgnoreCase)
                || string.Equals(queue, "appeals", StringComparison.OrdinalIgnoreCase);

            IQueryable<UserModel> users = _context.Users.AsNoTracking();
            if (role is UserRole.Admin or UserRole.Owner)
            {
                if (tickets)
                    users = users.Where(u => u.Role == UserRole.Support || u.Role == UserRole.SupportLead
                        || u.Role == UserRole.Admin || u.Role == UserRole.Owner || u.Role == UserRole.LegacySuperAdmin);
                else if (reports)
                    users = users.Where(u => u.Role == UserRole.Safety || u.Role == UserRole.SafetyLead
                        || u.Role == UserRole.Admin || u.Role == UserRole.Owner
                        || u.Role == UserRole.LegacyModerator || u.Role == UserRole.LegacySuperAdmin);
                else
                    users = users.Where(u => UserRole.StaffRoles.Contains(u.Role));
            }
            else if (role == UserRole.SupportLead && tickets)
            {
                users = users.Where(u => u.Role == UserRole.Support || u.Role == UserRole.SupportLead);
            }
            else if (role == UserRole.SafetyLead && reports)
            {
                users = users.Where(u => u.Role == UserRole.Safety || u.Role == UserRole.SafetyLead
                    || u.Role == UserRole.LegacyModerator);
            }
            else
            {
                return new List<StaffColleagueDto>();
            }

            return await users
                .OrderBy(u => u.Nickname)
                .Select(u => new StaffColleagueDto
                {
                    Id = u.Id,
                    Nickname = u.Nickname,
                    Role = u.Role
                })
                .ToListAsync();
        }

        public Task<List<StaffHistoryTicketDto>?> ListTicketHistoryAsync(
            int userId, int take, long? beforeId, int actorUserId, string actorRole)
        {
            var seeOthers = StaffQueueAccess.CanSeeOthersTickets(actorRole);
            return PageAsync(userId, take, beforeId, (size, cursor) =>
                _context.SupportTickets.AsNoTracking()
                    .Where(t => t.UserId == userId && (cursor == null || t.Id < cursor)
                        && (seeOthers || t.AssigneeUserId == null || t.AssigneeUserId == actorUserId))
                    .OrderByDescending(t => t.Id)
                    .Take(size)
                    .Select(t => new StaffHistoryTicketDto
                    {
                        Id = t.Id,
                        Subject = t.Subject,
                        Status = t.Status,
                        Category = t.Category,
                        AssigneeNickname = t.Assignee != null ? t.Assignee.Nickname : null,
                        FirstMessage = t.Messages
                            .OrderBy(m => m.CreatedAt)
                            .Select(m => m.Body)
                            .FirstOrDefault() ?? string.Empty,
                        CreatedAt = t.CreatedAt,
                        UpdatedAt = t.UpdatedAt
                    })
                    .ToListAsync());
        }

        public Task<List<StaffHistoryReportDto>?> ListReportHistoryAsync(
            int userId, int take, long? beforeId, int actorUserId, string actorRole)
        {
            var seeOthers = StaffQueueAccess.CanSeeOthersSafetyCases(actorRole);
            return PageAsync(userId, take, beforeId, (size, cursor) =>
                _context.PlatformReports.AsNoTracking()
                    .Where(r => r.TargetUserId == userId && (cursor == null || r.Id < cursor)
                        && (seeOthers || r.AssigneeUserId == null || r.AssigneeUserId == actorUserId))
                    .OrderByDescending(r => r.Id)
                    .Take(size)
                    .Select(r => new StaffHistoryReportDto
                    {
                        Id = r.Id,
                        TargetType = r.TargetType,
                        Reason = r.Reason,
                        Status = r.Status,
                        Details = r.Details,
                        StreamTitleAtReport = r.StreamTitleAtReport,
                        ComplaintOffsetSeconds = r.ComplaintOffsetSeconds,
                        ResolutionNote = r.ResolutionNote,
                        AssigneeNickname = r.Assignee != null ? r.Assignee.Nickname : null,
                        CreatedAt = r.CreatedAt
                    })
                    .ToListAsync());
        }

        public Task<List<StaffHistoryLoginDto>?> ListLoginHistoryAsync(int userId, int take, long? beforeId)
        {
            return PageAsync(userId, take, beforeId, (size, cursor) =>
                _context.UserLoginHistories.AsNoTracking()
                    .Where(h => h.UserId == userId && (cursor == null || h.Id < cursor))
                    .OrderByDescending(h => h.Id)
                    .Take(size)
                    .Select(h => new StaffHistoryLoginDto
                    {
                        Id = h.Id,
                        LoggedInAt = h.LoggedInAt,
                        IpAddress = h.IpAddress,
                        DeviceType = h.DeviceType
                    })
                    .ToListAsync());
        }

        public Task<List<StaffHistorySecurityDto>?> ListSecurityHistoryAsync(int userId, int take, long? beforeId, string? action = null)
        {
            return PageAsync(userId, take, beforeId, (size, cursor) =>
                _context.UserSecurityEvents.AsNoTracking()
                    .Where(e => e.UserId == userId
                        && (cursor == null || e.Id < cursor)
                        && (action == null || e.Action == action))
                    .OrderByDescending(e => e.Id)
                    .Take(size)
                    .Select(e => new StaffHistorySecurityDto
                    {
                        Id = e.Id,
                        Action = e.Action,
                        IpAddress = e.IpAddress,
                        DeviceLabel = e.DeviceLabel,
                        Details = e.Details,
                        CreatedAt = e.CreatedAt
                    })
                    .ToListAsync());
        }

        private async Task<List<T>?> PageAsync<T>(int userId, int take, long? beforeId, Func<int, long?, Task<List<T>>> load)
        {
            var exists = await _context.Users.AsNoTracking().AnyAsync(u => u.Id == userId);
            if (!exists) return null;
            var size = Math.Clamp(take, 1, 20);
            var cursor = beforeId is > 0 ? beforeId : null;
            return await load(size, cursor);
        }

        public async Task<(StaffUserDetailDto? user, string? error)> SetRoleAsync(
            int actorUserId,
            string actorRole,
            int targetUserId,
            string newRole)
        {
            // Prefer DB role over JWT claim so a demoted admin cannot keep promoting peers
            // until access-token expiry.
            var actorDbRole = await _context.Users.AsNoTracking()
                .Where(u => u.Id == actorUserId)
                .Select(u => u.Role)
                .FirstOrDefaultAsync();
            actorRole = UserRole.Normalize(actorDbRole ?? actorRole);

            if (!UserRole.CanManageStaffRoles(actorRole))
                return (null, "Недостаточно прав для смены роли");

            newRole = UserRole.Normalize(newRole);
            if (!UserRole.IsKnownRole(newRole))
                return (null, "Неизвестная роль");

            if (actorUserId == targetUserId)
                return (null, "Нельзя менять свою роль");

            var target = await _context.Users.FirstOrDefaultAsync(u => u.Id == targetUserId);
            if (target == null)
                return (null, "Пользователь не найден");

            var oldRole = UserRole.Normalize(target.Role);

            if (oldRole == newRole)
                return (await GetByIdAsync(targetUserId), null);

            // Owner-only: grant/revoke Owner or Admin.
            if (actorRole != UserRole.Owner &&
                (newRole is UserRole.Owner or UserRole.Admin || oldRole is UserRole.Owner or UserRole.Admin))
            {
                return (null, "Только Owner может назначать или снимать Owner и Admin");
            }

            if (!UserRole.CanAssignRole(actorRole, newRole))
                return (null, "Недостаточно прав для назначения этой роли");

            // Admin cannot demote/change another Admin (Owner already gated above).
            if (actorRole == UserRole.Admin && oldRole == UserRole.Admin && newRole != UserRole.Admin)
                return (null, "Admin не может снимать роль другого Admin");

            target.Role = newRole;
            await _context.SaveChangesAsync();

            // Fail-closed: access JWTs stay usable until sid revoke. If revoke fails, roll
            // the role back so a demoted admin cannot keep StaffAdmin until token expiry.
            try
            {
                await _refreshTokens.RevokeAllForUserAsync(targetUserId);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to revoke sessions after role change for user {TargetUserId} — reverting role",
                    targetUserId);
                target.Role = oldRole;
                await _context.SaveChangesAsync();
                return (null, "Не удалось сбросить сессии после смены роли. Роль не изменена.");
            }

            await _audit.WriteAsync(
                actorUserId,
                StaffAuditActions.RoleChanged,
                targetUserId: targetUserId,
                entityType: "User",
                entityId: targetUserId.ToString(),
                details: $"{oldRole} → {newRole}");

            _logger.LogInformation(
                "Staff role changed: actor={Actor} target={Target} {Old}→{New}",
                actorUserId,
                targetUserId,
                oldRole,
                newRole);

            return (await GetByIdAsync(targetUserId), null);
        }
    }
}
