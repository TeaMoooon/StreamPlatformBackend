using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Models.Enums;

namespace StreamPlatformBackend.Services
{
    /// <summary>
    /// Support can open the staff journal, but sanction reasons stay with Safety and above.
    /// </summary>
    public static class StaffAuditVisibility
    {
        public static string? DetailsFor(string? role, string? action, string? details)
        {
            if (UserRole.CanModeratePlatform(role))
                return details;

            if (IsSanctionAction(action))
                return null;

            return details;
        }

        public static bool IsSanctionAction(string? action) =>
            string.Equals(action, StaffAuditActions.SanctionIssued, StringComparison.Ordinal) ||
            string.Equals(action, StaffAuditActions.SanctionRevoked, StringComparison.Ordinal);
    }
}
