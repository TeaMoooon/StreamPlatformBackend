namespace StreamPlatformBackend.DTO.StaffDTO
{
    public class StaffColleagueDto
    {
        public int Id { get; set; }
        public string Nickname { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
    }

    public class StaffUserSearchDto
    {
        public int Id { get; set; }
        public string Nickname { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string Role { get; set; } = "User";
        public DateTime CreatedAt { get; set; }
        public int ActiveSanctionCount { get; set; }
    }

    public class StaffUserDetailDto : StaffUserSearchDto
    {
        public List<StaffUserSanctionBriefDto> ActiveSanctions { get; set; } = new();
    }

    public class StaffUserSanctionBriefDto
    {
        public long Id { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
    }

    public class SetStaffRoleDto
    {
        public string Role { get; set; } = string.Empty;
    }

    public class StaffHistorySanctionDto
    {
        public long Id { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string? IssuedByNickname { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public string? RevokedByNickname { get; set; }
        public string? RevokeReason { get; set; }
        public DateTime? RevokedAt { get; set; }
    }

    public class StaffHistoryTicketDto
    {
        public long Id { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string? AssigneeNickname { get; set; }
        public string FirstMessage { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class StaffHistoryReportDto
    {
        public long Id { get; set; }
        public string TargetType { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Details { get; set; }
        public string? StreamTitleAtReport { get; set; }
        public int? ComplaintOffsetSeconds { get; set; }
        public string? ResolutionNote { get; set; }
        public string? AssigneeNickname { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class StaffHistoryLoginDto
    {
        public long Id { get; set; }
        public DateTime LoggedInAt { get; set; }
        public string IpAddress { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
    }

    public class StaffHistorySecurityDto
    {
        public long Id { get; set; }
        public string Action { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public string DeviceLabel { get; set; } = string.Empty;
        public string? Details { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
