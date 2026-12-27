using StreamPlatformBackend.Models.Enums;

namespace StreamPlatformBackend.Services
{
    /// <summary>
    /// Support may read an author's active sanction reasons only through a ticket they can open.
    /// The people card and the journal stay without those reasons.
    /// </summary>
    public static class StaffTicketSanctionVisibility
    {
        public static bool CanSeeAuthorReasons(
            string? viewerRole,
            int viewerUserId,
            int requestedUserId,
            long? ticketId,
            int? ticketAuthorId,
            int? ticketAssigneeUserId,
            bool ticketExists)
        {
            if (UserRole.CanModeratePlatform(viewerRole))
                return true;

            if (ticketId is null or <= 0 || !ticketExists)
                return false;

            if (ticketAuthorId != requestedUserId)
                return false;

            return StaffQueueAccess.CanViewTicket(viewerRole, viewerUserId, ticketAssigneeUserId);
        }
    }
}
