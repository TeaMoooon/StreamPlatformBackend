using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.Staff;

namespace StreamPlatformBackend.Services
{
    public interface IStaffAuditService
    {
        Task WriteAsync(
            int actorUserId,
            string action,
            int? targetUserId = null,
            string? entityType = null,
            string? entityId = null,
            string? details = null);

        Task<List<StaffAuditLog>> GetRecentAsync(int take = 40, bool includeAccess = false, long? beforeId = null);
    }

    public class StaffAuditService : IStaffAuditService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<StaffAuditService> _logger;

        public StaffAuditService(AppDbContext context, ILogger<StaffAuditService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task WriteAsync(
            int actorUserId,
            string action,
            int? targetUserId = null,
            string? entityType = null,
            string? entityId = null,
            string? details = null)
        {
            var entry = new StaffAuditLog
            {
                ActorUserId = actorUserId,
                TargetUserId = targetUserId,
                Action = action.Trim(),
                EntityType = entityType,
                EntityId = entityId,
                Details = details,
                CreatedAt = DateTime.UtcNow
            };

            _context.StaffAuditLogs.Add(entry);
            await _context.SaveChangesAsync();
            _logger.LogInformation(
                "Staff audit: actor={ActorUserId} action={Action} target={TargetUserId}",
                actorUserId,
                action,
                targetUserId);
        }

        public async Task<List<StaffAuditLog>> GetRecentAsync(int take = 40, bool includeAccess = false, long? beforeId = null)
        {
            take = Math.Clamp(take, 1, 50);
            var query = _context.StaffAuditLogs
                .AsNoTracking()
                .Include(l => l.Actor)
                .Include(l => l.TargetUser)
                .AsQueryable();

            if (!includeAccess)
                query = query.Where(l => l.Action != StaffAuditActions.StaffAccess);

            if (beforeId is > 0)
                query = query.Where(l => l.Id < beforeId.Value);

            return await query
                .OrderByDescending(l => l.Id)
                .Take(take)
                .ToListAsync();
        }
    }
}
