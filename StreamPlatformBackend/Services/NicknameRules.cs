using System.Text.RegularExpressions;

namespace StreamPlatformBackend.Services
{
    /// <summary>
    /// Rules for a new nickname. Keep in sync with SystemStream/src/validation/nicknameRules.ts
    /// and the file-extension location in deploy/ubuntu/frontend-cache.conf.
    /// </summary>
    public static class NicknameRules
    {
        public const int MinLength = 2;
        public const int MaxLength = 50;
        public const string InvalidMessage = "Недопустимый ник";
        public const string TakenMessage = "Данный ник уже используется";

        private static readonly Regex Allowed = new("^[a-zа-я0-9_.-]+$", RegexOptions.Compiled);

        public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "api", "hubs", "media", "hls", "static", "img", "video", "emotes",
            "staff", "staff-assets", "staff-preview", "swagger", "dashboard", "settings", "support",
            "rtmp", "mediamtx", "privacy-policy",
            "auth", "login", "register", "logout", "studio", "browse", "directory", "following",
            "subscriptions", "wallet", "search", "chat", "embed", "player", "health", "metrics",
            "admin", "moderator", "help", "about", "terms", "privacy",
            "assets", "css", "js", "images", "avatars", "chunks"
        };

        public static readonly IReadOnlySet<string> FileExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "css", "html", "ico", "jpg", "js", "json", "map", "mp4", "png", "svg", "ttf", "txt", "woff2", "xml",
            "htm", "mjs", "jpeg", "gif", "webp", "avif", "bmp", "woff", "otf", "eot", "webm", "mp3", "pdf",
            "zip", "gz", "tar", "rar", "7z", "webmanifest", "wasm", "csv",
            "php", "asp", "aspx", "jsp", "cgi", "env", "ini", "conf", "cfg", "yml", "yaml", "bak", "sql", "log", "sh",
            "m3u8", "ts", "aac", "exe", "apk"
        };

        public static string Normalize(string? nickname) =>
            (nickname ?? string.Empty).Trim().ToLowerInvariant();

        public static bool HasFileExtension(string value)
        {
            var dot = value.LastIndexOf('.');
            return dot >= 0 && dot < value.Length - 1 && FileExtensions.Contains(value[(dot + 1)..]);
        }

        public static string? Validate(string? nickname)
        {
            var value = Normalize(nickname);

            if (value.Length < MinLength)
                return $"Минимум {MinLength} символа";
            if (value.Length > MaxLength)
                return $"Максимум {MaxLength} символов";
            if (!Allowed.IsMatch(value))
                return InvalidMessage;
            if (value.StartsWith('.') || value.EndsWith('.') || value.Contains(".."))
                return InvalidMessage;
            if (Reserved.Contains(value))
                return TakenMessage;
            if (HasFileExtension(value))
                return InvalidMessage;

            return null;
        }

        public static string RequireValid(string? nickname)
        {
            var error = Validate(nickname);
            if (error != null)
                throw new ArgumentException(error);
            return Normalize(nickname);
        }
    }
}
