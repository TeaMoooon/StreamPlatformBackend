using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class PasswordRulesTests
    {
        [Theory]
        [InlineData("short1")]
        [InlineData("password")]
        [InlineData("password123")]
        [InlineData("12345678")]
        [InlineData("abcdefgh")]
        public void RejectsWeakPasswords(string password)
        {
            Assert.NotNull(PasswordRules.ValidateNewPassword(password));
        }

        [Fact]
        public void AcceptsLetterAndDigitPassword()
        {
            Assert.Null(PasswordRules.ValidateNewPassword("stream42ok"));
        }
    }
}
