namespace StreamPlatformBackend.DTO.UserDTO
{
    /// <summary>
    /// Public follower card. Nickname, avatar, live flag, league, preview, and title only.
    /// </summary>
    public class PublicSubscriberDto
    {
        public string Nickname { get; set; } = string.Empty;
        public string ProfileImage { get; set; } = string.Empty;
        public bool IsOnline { get; set; }
        public string StreamersLeague { get; set; } = string.Empty;
        public string? PreviewUrl { get; set; }
        public string? StreamName { get; set; }
    }
}
