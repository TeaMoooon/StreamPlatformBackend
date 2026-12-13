using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.User;

namespace StreamPlatformBackend.Services
{
    public interface IUserSecurityEventService
    {
        /// <summary>
        /// Пишет событие известного аккаунта. userId &lt;= 0 пропускается.
        /// Ошибка записи не пробрасывается: само действие уже совершено.
        /// </summary>
        Task RecordAsync(
            int userId,
            string action,
            string? ipAddress,
            string? deviceLabel,
            string? details = null,
            CancellationToken ct = default);
    }

    public class UserSecurityEventService : IUserSecurityEventService
    {
        private readonly AppDbContext _db;
        private readonly ILogger<UserSecurityEventService> _logger;

        public UserSecurityEventService(AppDbContext db, ILogger<UserSecurityEventService> logger)
        {
            _db = db;
            _logger = logger;
        }

        public async Task RecordAsync(
            int userId,
            string action,
            string? ipAddress,
            string? deviceLabel,
            string? details = null,
            CancellationToken ct = default)
        {
            if (userId <= 0 || string.IsNullOrWhiteSpace(action))
                return;

            try
            {
                var entry = new UserSecurityEvent
                {
                    UserId = userId,
                    Action = Trim(action, 64),
                    IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? "unknown" : Trim(ipAddress, 64),
                    DeviceLabel = string.IsNullOrWhiteSpace(deviceLabel) ? "Неизвестно" : Trim(deviceLabel, 96),
                    Details = string.IsNullOrWhiteSpace(details) ? null : Trim(details, 500),
                    CreatedAt = DateTime.UtcNow
                };

                _db.UserSecurityEvents.Add(entry);
                await _db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to write security event {Action} for user {UserId}", action, userId);
            }
        }

        private static string Trim(string value, int max)
        {
            var trimmed = value.Trim();
            return trimmed.Length <= max ? trimmed : trimmed[..max];
        }
    }
}
