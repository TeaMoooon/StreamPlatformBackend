using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Models.User;
using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class UserSecurityEventServiceTests
    {
        private static AppDbContext CreateDb()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            return new AppDbContext(options);
        }

        [Fact]
        public async Task RecordAsync_RequiresUserId()
        {
            await using var db = CreateDb();
            var service = new UserSecurityEventService(db, NullLogger<UserSecurityEventService>.Instance);

            await service.RecordAsync(0, UserSecurityActions.LoginFailed, "203.0.113.8", "Chrome · Linux");

            Assert.Empty(db.UserSecurityEvents);
        }

        [Fact]
        public async Task RecordAsync_StoresActionIpAndDeviceWithoutSecrets()
        {
            await using var db = CreateDb();
            db.Users.Add(new UserModel
            {
                Id = 3,
                Email = "a@b.c",
                Nickname = "alice",
                PasswordHash = "hash",
                Role = UserRole.User
            });
            await db.SaveChangesAsync();

            var service = new UserSecurityEventService(db, NullLogger<UserSecurityEventService>.Instance);
            await service.RecordAsync(
                3,
                UserSecurityActions.PasswordChanged,
                " 203.0.113.9 ",
                "Firefox · Linux",
                UserSecurityDetails.OtherSessionsRevoked);

            var row = Assert.Single(db.UserSecurityEvents);
            Assert.Equal(3, row.UserId);
            Assert.Equal(UserSecurityActions.PasswordChanged, row.Action);
            Assert.Equal("203.0.113.9", row.IpAddress);
            Assert.Equal("Firefox · Linux", row.DeviceLabel);
            Assert.Equal(UserSecurityDetails.OtherSessionsRevoked, row.Details);
            Assert.DoesNotContain("hash", row.Details ?? string.Empty);
        }

        [Fact]
        public async Task RecordAsync_TruncatesDetailsAndDefaultsBlankClient()
        {
            await using var db = CreateDb();
            var service = new UserSecurityEventService(db, NullLogger<UserSecurityEventService>.Instance);

            await service.RecordAsync(9, UserSecurityActions.Logout, " ", null, new string('x', 600));

            var row = Assert.Single(db.UserSecurityEvents);
            Assert.Equal("unknown", row.IpAddress);
            Assert.Equal("Неизвестно", row.DeviceLabel);
            Assert.Equal(500, row.Details!.Length);
        }
    }
}
