using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.User;
using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class NicknameRulesTests
    {
        [Theory]
        [InlineData("dr.dre")]
        [InlineData("ab")]
        [InlineData("  asdcs ")]
        [InlineData("_pumba")]
        [InlineData("игрок-1")]
        [InlineData("s1mple.cs")]
        public void AcceptsValidNicknames(string nickname)
        {
            Assert.Null(NicknameRules.Validate(nickname));
        }

        [Theory]
        [InlineData("a")]
        [InlineData(" a ")]
        [InlineData("a b")]
        [InlineData("ёжик")]
        [InlineData(".dre")]
        [InlineData("dre.")]
        [InlineData("dr..dre")]
        [InlineData("support")]
        [InlineData("Settings")]
        [InlineData("staff")]
        [InlineData("ivan.png")]
        [InlineData("live.m3u8")]
        [InlineData("user@mail")]
        public void RejectsInvalidNicknames(string nickname)
        {
            Assert.NotNull(NicknameRules.Validate(nickname));
        }

        [Theory]
        [InlineData("a b", "Недопустимый ник")]
        [InlineData(".dre", "Недопустимый ник")]
        [InlineData("ivan.png", "Недопустимый ник")]
        [InlineData("staff", "Данный ник уже используется")]
        public void UsesShortMessages(string nickname, string message)
        {
            Assert.Equal(message, NicknameRules.Validate(nickname));
        }

        [Fact]
        public void RejectsTooLongNickname()
        {
            Assert.NotNull(NicknameRules.Validate(new string('a', 51)));
            Assert.Null(NicknameRules.Validate(new string('a', 50)));
        }

        [Fact]
        public void NginxFileExtensionsMatchNicknameRules()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "deploy", "ubuntu", "frontend-cache.conf")))
                dir = dir.Parent;
            Assert.NotNull(dir);

            var conf = File.ReadAllText(Path.Combine(dir!.FullName, "deploy", "ubuntu", "frontend-cache.conf"));
            var match = Regex.Match(conf, @"\.\*\\\.\(([^)]+)\)\$");
            Assert.True(match.Success);
            var nginx = match.Groups[1].Value.Split('|').ToHashSet();
            Assert.True(nginx.SetEquals(NicknameRules.FileExtensions));
        }

        [Fact]
        public async Task CleanupTrimsFreeNicknamesAndKeepsConflicts()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"db_{Guid.NewGuid():N}")
                .Options;
            await using var db = new AppDbContext(options);
            db.Users.AddRange(
                new UserModel { Id = 1, Email = "a@example.com", Nickname = " asdcs", PasswordHash = "h" },
                new UserModel { Id = 2, Email = "b@example.com", Nickname = "taken", PasswordHash = "h" },
                new UserModel { Id = 3, Email = "c@example.com", Nickname = "taken ", PasswordHash = "h" },
                new UserModel { Id = 4, Email = "d@example.com", Nickname = "ёж и кот", PasswordHash = "h" });
            await db.SaveChangesAsync();

            var result = await NicknameCleanup.TrimStoredAsync(db);

            Assert.Single(result.Fixed);
            Assert.Equal(3, Assert.Single(result.Conflicts).UserId);
            Assert.Equal("asdcs", (await db.Users.SingleAsync(u => u.Id == 1)).Nickname);
            Assert.Equal("taken ", (await db.Users.SingleAsync(u => u.Id == 3)).Nickname);
            Assert.Equal("ёж и кот", (await db.Users.SingleAsync(u => u.Id == 4)).Nickname);
            Assert.Equal("asdcs", (await db.UserNicknameHistories.SingleAsync(h => h.UserId == 1)).Nickname);
        }
    }
}
