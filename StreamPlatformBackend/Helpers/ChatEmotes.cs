using System.Text.RegularExpressions;

namespace StreamPlatformBackend.Helpers
{
    /// <summary>
    /// Global platform emotes. Wire format in chat text: :name:
    /// Keep in sync with SystemStream chat.constants.ts CHAT_EMOTES.
    /// </summary>
    public static class ChatEmotes
    {
        public static readonly Regex TokenRegex = new(
            @":([a-z0-9_]+):",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
        {
            "joy",
            "fire",
            "heart",
            "thumbsup",
            "clap",
            "sob",
            "pog",
            "kappa",
            "gg",
            "skull",
            "eyes",
            "tada",
            "100",
            "pray",
            "rofl",
            "thumbsdown",
            "pepe_mad",
            "copium",
            "gigachad",
            "based",
        };

        public static bool IsKnownEmote(string name) =>
            !string.IsNullOrWhiteSpace(name) && Names.Contains(name);

        public static bool TryMatchKnownToken(string text, int index, out int length)
        {
            length = 0;
            if (index < 0 || index >= text.Length || text[index] != ':')
                return false;

            var match = TokenRegex.Match(text, index);
            if (!match.Success || match.Index != index)
                return false;

            if (!IsKnownEmote(match.Groups[1].Value))
                return false;

            length = match.Length;
            return true;
        }
    }
}
