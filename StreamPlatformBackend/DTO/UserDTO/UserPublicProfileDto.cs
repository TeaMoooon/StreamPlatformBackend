namespace StreamPlatformBackend.DTO.UserDTO
{
    /// <summary>
    /// Viewer-facing stream on a public channel. No publisher IP and no file path.
    /// </summary>
    public class PublicStreamCardDto
    {
        public int Id { get; set; }
        public string StreamName { get; set; } = string.Empty;
        public string? PreviewUrl { get; set; }
        public int TotalViews { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public bool IsLive { get; set; }
        public int? CategoryId { get; set; }
        public string PublicId { get; set; } = string.Empty;
    }

    public class UserPublicProfileDto
    {
        public int Id { get; set; }

        public string Nickname { get; set; } = string.Empty;

        public string ProfileDescription { get; set; } = string.Empty;

        public string BackgroundImage { get; set; } = string.Empty;

        public string ProfileImage { get; set; } = string.Empty;

        public DateTime RegistrationDate { get; set; }

        public bool IsOnline { get; set; }

        public PublicStreamCardDto? CurrentStream { get; set; }

        public ICollection<UserSocialLinkDto> SocialLinks { get; set; } = new List<UserSocialLinkDto>();


    }
}
