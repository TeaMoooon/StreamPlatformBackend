using StreamPlatformBackend.Models.Enums;

namespace StreamPlatformBackend.Services
{
    public static class StaffQueueAccess
    {
        public static bool CanSeeOthersTickets(string? role)
        {
            var normalized = UserRole.Normalize(role);
            return normalized is UserRole.SupportLead or UserRole.Admin or UserRole.Owner;
        }

        public static bool CanSeeOthersSafetyCases(string? role)
        {
            var normalized = UserRole.Normalize(role);
            return normalized is UserRole.SafetyLead or UserRole.Admin or UserRole.Owner;
        }

        public static bool CanViewTicket(string? role, int actorUserId, int? assigneeUserId)
        {
            if (CanSeeOthersTickets(role))
                return true;
            return IsFree(assigneeUserId) || assigneeUserId == actorUserId;
        }

        public static bool CanViewSafetyCase(string? role, int actorUserId, int? assigneeUserId)
        {
            if (CanSeeOthersSafetyCases(role))
                return true;
            return IsFree(assigneeUserId) || assigneeUserId == actorUserId;
        }

        public static bool IsFree(int? assigneeUserId) => assigneeUserId is null or <= 0;

        /// <summary>
        /// Work starts only after a manual take. Leads may continue a colleague's already taken case.
        /// </summary>
        public static bool CanWorkTicket(string? role, int actorUserId, int? assigneeUserId)
        {
            if (assigneeUserId == actorUserId)
                return true;
            return CanSeeOthersTickets(role) && !IsFree(assigneeUserId);
        }

        public static bool CanWorkSafetyCase(string? role, int actorUserId, int? assigneeUserId)
        {
            if (assigneeUserId == actorUserId)
                return true;
            return CanSeeOthersSafetyCases(role) && !IsFree(assigneeUserId);
        }
    }
}
