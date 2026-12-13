using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Models.User;
using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class StaffUserServiceTests
    {
        private static DbContextOptions<AppDbContext> CreateDbOptions() =>
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"db_{Guid.NewGuid():N}")
                .ConfigureWarnings(w => w.Ignore(
                    Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;

        [Fact]
        public async Task SetRoleAsync_ShouldRevokeSessions_OnSuccess()
        {
            await using var db = new AppDbContext(CreateDbOptions());
            db.Users.AddRange(
                new UserModel
                {
                    Id = 1,
                    Email = "owner@example.com",
                    Nickname = "owner",
                    Role = UserRole.Owner,
                    PasswordHash = "x",
                    StreamKey = "live_1_x"
                },
                new UserModel
                {
                    Id = 2,
                    Email = "mod@example.com",
                    Nickname = "mod",
                    Role = UserRole.Safety,
                    PasswordHash = "x",
                    StreamKey = "live_2_x"
                });
            await db.SaveChangesAsync();

            var refresh = new Mock<IRefreshTokenService>(MockBehavior.Strict);
            refresh
                .Setup(r => r.RevokeAllForUserAsync(2, It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var audit = new Mock<IStaffAuditService>(MockBehavior.Loose);
            audit.Setup(a => a.WriteAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>()))
                .Returns(Task.CompletedTask);

            var service = new StaffUserService(
                db,
                audit.Object,
                refresh.Object,
                NullLogger<StaffUserService>.Instance);

            var (user, error) = await service.SetRoleAsync(1, UserRole.Owner, 2, UserRole.User);
            Assert.Null(error);
            Assert.NotNull(user);
            Assert.Equal(UserRole.User, (await db.Users.SingleAsync(u => u.Id == 2)).Role);
            refresh.Verify(r => r.RevokeAllForUserAsync(2, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task SetRoleAsync_ShouldRevertRole_WhenRevokeFails()
        {
            await using var db = new AppDbContext(CreateDbOptions());
            db.Users.AddRange(
                new UserModel
                {
                    Id = 1,
                    Email = "owner@example.com",
                    Nickname = "owner",
                    Role = UserRole.Owner,
                    PasswordHash = "x",
                    StreamKey = "live_1_x"
                },
                new UserModel
                {
                    Id = 2,
                    Email = "mod@example.com",
                    Nickname = "mod",
                    Role = UserRole.Safety,
                    PasswordHash = "x",
                    StreamKey = "live_2_x"
                });
            await db.SaveChangesAsync();

            var refresh = new Mock<IRefreshTokenService>(MockBehavior.Strict);
            refresh
                .Setup(r => r.RevokeAllForUserAsync(2, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("redis down"));

            var audit = new Mock<IStaffAuditService>(MockBehavior.Strict);

            var service = new StaffUserService(
                db,
                audit.Object,
                refresh.Object,
                NullLogger<StaffUserService>.Instance);

            var (user, error) = await service.SetRoleAsync(1, UserRole.Owner, 2, UserRole.User);
            Assert.Null(user);
            Assert.Contains("сессии", error ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(UserRole.Safety, (await db.Users.SingleAsync(u => u.Id == 2)).Role);
            audit.Verify(
                a => a.WriteAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>()),
                Times.Never);
        }

        [Fact]
        public async Task ListSecurityHistoryAsync_ReturnsNewestFullIp_ForKnownUser()
        {
            await using var db = new AppDbContext(CreateDbOptions());
            db.Users.Add(new UserModel
            {
                Id = 4,
                Email = "a@b.c",
                Nickname = "alice",
                Role = UserRole.User,
                PasswordHash = "x",
                StreamKey = "live_4_x"
            });
            db.UserSecurityEvents.AddRange(
                new UserSecurityEvent
                {
                    Id = 1,
                    UserId = 4,
                    Action = UserSecurityActions.LoginFailed,
                    IpAddress = "203.0.113.10",
                    DeviceLabel = "Chrome · Linux",
                    CreatedAt = DateTime.UtcNow.AddMinutes(-2)
                },
                new UserSecurityEvent
                {
                    Id = 2,
                    UserId = 4,
                    Action = UserSecurityActions.PasswordChanged,
                    IpAddress = "203.0.113.11",
                    DeviceLabel = "Firefox · Linux",
                    Details = UserSecurityDetails.OtherSessionsRevoked,
                    CreatedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();

            var service = new StaffUserService(
                db,
                Mock.Of<IStaffAuditService>(),
                Mock.Of<IRefreshTokenService>(),
                NullLogger<StaffUserService>.Instance);

            var page = await service.ListSecurityHistoryAsync(4, 10, null);
            Assert.NotNull(page);
            Assert.Equal(2, page!.Count);
            Assert.Equal(UserSecurityActions.PasswordChanged, page[0].Action);
            Assert.Equal("203.0.113.11", page[0].IpAddress);
            Assert.Equal(UserSecurityDetails.OtherSessionsRevoked, page[0].Details);

            var missing = await service.ListSecurityHistoryAsync(99, 10, null);
            Assert.Null(missing);

            var failedOnly = await service.ListSecurityHistoryAsync(4, 10, null, UserSecurityActions.LoginFailed);
            Assert.NotNull(failedOnly);
            Assert.Single(failedOnly!);
            Assert.Equal(UserSecurityActions.LoginFailed, failedOnly[0].Action);
            Assert.Equal("203.0.113.10", failedOnly[0].IpAddress);
        }

        [Fact]
        public void SecurityActionFilter_AcceptsKnownTypes_AndRejectsAnythingElse()
        {
            Assert.True(UserSecurityActions.TryNormalize(null, out var all));
            Assert.Null(all);
            Assert.True(UserSecurityActions.TryNormalize("  ", out var blank));
            Assert.Null(blank);
            Assert.True(UserSecurityActions.TryNormalize(" stream_key_rotated ", out var key));
            Assert.Equal(UserSecurityActions.StreamKeyRotated, key);
            Assert.False(UserSecurityActions.TryNormalize("login", out var unknown));
            Assert.Null(unknown);
        }
    }
}
