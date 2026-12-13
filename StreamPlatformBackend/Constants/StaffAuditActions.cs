namespace StreamPlatformBackend.Constants
{
    public static class StaffAuditActions
    {
        public const string StaffAccess = "staff_access";
        public const string RoleChanged = "role_changed";
        public const string SanctionIssued = "sanction_issued";
        public const string SanctionRevoked = "sanction_revoked";
        public const string TicketReplied = "ticket_replied";
        public const string TicketAssigned = "ticket_assigned";
        public const string TicketStatusChanged = "ticket_status_changed";
        public const string TicketEscalated = "ticket_escalated";
        public const string TicketFileOpened = "ticket_file_opened";
        public const string StreamKeyReset = "stream_key_reset";
        public const string ReportResolved = "report_resolved";
        public const string AppealCreated = "appeal_created";
        public const string AppealReviewed = "appeal_reviewed";
    }
}
