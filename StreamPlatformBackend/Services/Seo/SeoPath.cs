namespace StreamPlatformBackend.Services.Seo
{
    public enum SeoPageKind
    {
        Home,
        Support,
        Channel,
        Private,
        NotFound
    }

    public readonly record struct SeoRoute(SeoPageKind Kind, string Nickname);

    public static class SeoPath
    {
        private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        {
            "api", "hubs", "media", "hls", "static", "staff", "staff-assets",
            "swagger", "dashboard", "settings", "support"
        };

        private static readonly HashSet<string> NonPage = new(StringComparer.OrdinalIgnoreCase)
        {
            "api", "hubs", "media", "hls", "static", "staff-assets", "swagger"
        };

        /// <summary>Paths that must keep a plain 404 instead of an HTML page.</summary>
        public static bool IsNonPage(PathString path)
        {
            var segments = (path.Value ?? "/").Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return false;
            return NonPage.Contains(segments[0]) || NicknameRules.HasFileExtension(segments[^1]);
        }

        public static SeoRoute Classify(PathString path)
        {
            var value = (path.Value ?? "/").Trim();
            if (value.Length == 0)
                value = "/";
            if (value.Length > 1)
                value = value.TrimEnd('/');

            if (value == "/")
                return new SeoRoute(SeoPageKind.Home, string.Empty);
            if (value.Equals("/support", StringComparison.OrdinalIgnoreCase))
                return new SeoRoute(SeoPageKind.Support, string.Empty);
            if (IsPrivate(value))
                return new SeoRoute(SeoPageKind.Private, string.Empty);

            var segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 1 && !Reserved.Contains(segments[0]) && IsNickname(segments[0]))
                return new SeoRoute(SeoPageKind.Channel, segments[0]);

            return new SeoRoute(SeoPageKind.NotFound, string.Empty);
        }

        public static bool IsPrivate(string path)
        {
            if (path.Equals("/dashboard", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/dashboard/", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/settings", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/settings/", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/staff", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/staff/", StringComparison.OrdinalIgnoreCase))
                return true;

            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length >= 2 && segments[1].Equals("manage", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsNickname(string value) =>
            value.Length is >= 1 and <= 50 &&
            value.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.');
    }
}
