using StreamPlatformBackend.Helpers;
using Xunit;

namespace StreamPlatformBackend.Tests
{
    public class ChatMessageValidatorTests
    {
        [Theory]
        [InlineData("😀")]
        [InlineData("🔥💯")]
        [InlineData("👍 👏")]
        [InlineData("😀🔥 ❤️")]
        [InlineData("🫡")]
        [InlineData("❤️")]
        [InlineData(":fire:")]
        [InlineData(":joy: :kappa:")]
        [InlineData(":fire: 😂")]
        [InlineData("  :pog:  ")]
        public void IsEmoteOnlyMessage_AllowsEmojiAndKnownTokens(string text)
        {
            Assert.True(ChatMessageValidator.IsEmoteOnlyMessage(text));
        }

        [Theory]
        [InlineData("hello")]
        [InlineData("привет")]
        [InlineData("😀 ok")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(":not_an_emote:")]
        [InlineData(":fire: hello")]
        [InlineData(":grinning:")] // removed from trimmed global pool
        public void IsEmoteOnlyMessage_RejectsText(string text)
        {
            Assert.False(ChatMessageValidator.IsEmoteOnlyMessage(text));
        }

        [Fact]
        public void IsKnownEmote_MatchesCatalog()
        {
            Assert.True(ChatEmotes.IsKnownEmote("fire"));
            Assert.True(ChatEmotes.IsKnownEmote("Kappa"));
            Assert.True(ChatEmotes.IsKnownEmote("pepe_mad"));
            Assert.False(ChatEmotes.IsKnownEmote("not_an_emote"));
            Assert.False(ChatEmotes.IsKnownEmote("grinning"));
        }
    }
}
