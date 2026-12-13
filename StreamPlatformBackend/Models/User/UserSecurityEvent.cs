using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StreamPlatformBackend.Models.User
{
    /// <summary>Событие безопасности известного аккаунта. UserId обязателен.</summary>
    public class UserSecurityEvent
    {
        [Key]
        public long Id { get; set; }

        public int UserId { get; set; }

        [ForeignKey(nameof(UserId))]
        public virtual UserModel? User { get; set; }

        [Required, MaxLength(64)]
        public string Action { get; set; } = string.Empty;

        [Required, MaxLength(64)]
        public string IpAddress { get; set; } = string.Empty;

        [Required, MaxLength(96)]
        public string DeviceLabel { get; set; } = "Неизвестно";

        [MaxLength(500)]
        public string? Details { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
