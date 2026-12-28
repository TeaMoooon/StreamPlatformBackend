using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.DTO.UserDTO;
using StreamPlatformBackend.Models.User;

namespace StreamPlatformBackend.Services.Seo
{
    public interface ISeoDocumentService
    {
        Task<(int StatusCode, string Html)> RenderAsync(PathString path, string origin, CancellationToken cancellationToken);
        Task<string> BuildSitemapAsync(string origin, CancellationToken cancellationToken);
        string BuildRobots(string origin, bool allowIndexing);
        string ResolveOrigin(HttpRequest request);
        bool AllowIndexing { get; }
    }

    public sealed class SeoDocumentService : ISeoDocumentService
    {
        private readonly AppDbContext _db;
        private readonly IUserService _users;
        private readonly IPlatformSanctionService _sanctions;
        private readonly IMemoryCache _cache;
        private readonly IWebHostEnvironment _environment;
        private readonly SeoOptions _options;
        private readonly ILogger<SeoDocumentService> _logger;

        public SeoDocumentService(
            AppDbContext db,
            IUserService users,
            IPlatformSanctionService sanctions,
            IMemoryCache cache,
            IWebHostEnvironment environment,
            IOptions<SeoOptions> options,
            ILogger<SeoDocumentService> logger)
        {
            _db = db;
            _users = users;
            _sanctions = sanctions;
            _cache = cache;
            _environment = environment;
            _options = options.Value;
            _logger = logger;
        }

        public bool AllowIndexing => _options.AllowIndexing ?? _environment.IsProduction();

        public string ResolveOrigin(HttpRequest request)
        {
            if (!string.IsNullOrWhiteSpace(_options.PublicOrigin))
                return _options.PublicOrigin.TrimEnd('/');

            var scheme = request.Scheme;
            var host = request.Host.Value;
            return $"{scheme}://{host}".TrimEnd('/');
        }

        public async Task<(int StatusCode, string Html)> RenderAsync(
            PathString path,
            string origin,
            CancellationToken cancellationToken)
        {
            var cacheKey = $"seo:html:{origin}:{path.Value}";
            if (_cache.TryGetValue(cacheKey, out (int StatusCode, string Html) cached))
                return cached;

            var template = await ReadIndexHtmlAsync(cancellationToken);
            var brand = SeoHtml.BrandFromIndexHtml(template, _options.BrandName);
            var route = SeoPath.Classify(path);
            var page = route.Kind switch
            {
                SeoPageKind.Home => await BuildHomeAsync(brand, cancellationToken),
                SeoPageKind.Support => BuildSupport(brand),
                SeoPageKind.Channel => await BuildChannelAsync(route.Nickname, brand, cancellationToken),
                SeoPageKind.Private => BuildPrivate(brand),
                _ => BuildNotFound(brand)
            };

            var html = SeoHtml.Render(template, page, origin);
            var result = (page.StatusCode, html);
            var ttl = TimeSpan.FromSeconds(Math.Clamp(_options.HtmlCacheSeconds, 1, 120));
            _cache.Set(cacheKey, result, ttl);
            return result;
        }

        public async Task<string> BuildSitemapAsync(string origin, CancellationToken cancellationToken)
        {
            var cacheKey = $"seo:sitemap:{origin}";
            if (_cache.TryGetValue(cacheKey, out string? cached) && cached != null)
                return cached;

            var bannedIds = await ActiveFullBanUserIdsAsync(cancellationToken);
            var nicknames = await _db.Users.AsNoTracking()
                .Where(u => !bannedIds.Contains(u.Id))
                .OrderBy(u => u.Nickname)
                .Select(u => u.Nickname)
                .ToListAsync(cancellationToken);

            var xml = new System.Text.StringBuilder();
            xml.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            xml.AppendLine("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");
            AppendUrl(xml, origin, "/");
            AppendUrl(xml, origin, "/support");
            foreach (var nickname in nicknames)
            {
                if (string.IsNullOrWhiteSpace(nickname))
                    continue;
                AppendUrl(xml, origin, "/" + Uri.EscapeDataString(nickname.Trim().ToLowerInvariant()));
            }
            xml.AppendLine("</urlset>");

            var result = xml.ToString();
            _cache.Set(cacheKey, result, TimeSpan.FromSeconds(Math.Clamp(_options.HtmlCacheSeconds, 1, 120)));
            return result;
        }

        public string BuildRobots(string origin, bool allowIndexing)
        {
            if (!allowIndexing)
            {
                return "User-agent: *\nDisallow: /\n";
            }

            return
                "User-agent: *\n" +
                "Disallow: /dashboard\n" +
                "Disallow: /settings\n" +
                "Disallow: /staff\n" +
                "Disallow: /*/manage\n" +
                $"Sitemap: {origin.TrimEnd('/')}/sitemap.xml\n";
        }

        private async Task<SeoPageModel> BuildHomeAsync(string brand, CancellationToken cancellationToken)
        {
            var (streams, _) = await _users.GetOnlineStreamersAsync(1, 25);
            var description = $"Смотрите прямые эфиры, общайтесь в чате и следите за каналами на {brand}.";
            var body = new System.Text.StringBuilder();
            body.Append("<main>");
            body.Append($"<h1>{SeoHtml.Encode(brand)} — прямые эфиры</h1>");
            body.Append($"<p>{SeoHtml.Encode(description)}</p>");
            if (streams.Count == 0)
            {
                body.Append("<p>Сейчас нет активных эфиров.</p>");
            }
            else
            {
                body.Append("<h2>Сейчас в эфире</h2><ul>");
                foreach (var stream in streams)
                {
                    var nick = SeoHtml.Encode(stream.Nickname);
                    var title = SeoHtml.Encode(string.IsNullOrWhiteSpace(stream.StreamName) ? stream.Nickname : stream.StreamName);
                    body.Append($"<li><a href=\"/{nick}\">{title}</a> — {nick}</li>");
                }
                body.Append("</ul>");
            }
            body.Append("<p><a href=\"/support\">Поддержка</a></p>");
            body.Append("</main>");

            return new SeoPageModel
            {
                Title = $"{brand} — прямые эфиры",
                Description = description,
                CanonicalPath = "/",
                ImagePath = "/logo192.png",
                BodyHtml = body.ToString(),
                JsonLd = SeoHtml.JsonLd(new Dictionary<string, object?>
                {
                    ["@context"] = "https://schema.org",
                    ["@type"] = "WebSite",
                    ["name"] = brand,
                    ["url"] = "/"
                })
            };
        }

        private static SeoPageModel BuildSupport(string brand) => new()
        {
            Title = $"Поддержка — {brand}",
            Description = $"Вопросы по аккаунту, эфиру и работе {brand}.",
            CanonicalPath = "/support",
            BodyHtml =
                $"<main><h1>Поддержка</h1><p>Вопросы по аккаунту, эфиру и работе {SeoHtml.Encode(brand)}.</p>" +
                "<p><a href=\"/\">На главную</a></p></main>"
        };

        private async Task<SeoPageModel> BuildChannelAsync(string nickname, string brand, CancellationToken cancellationToken)
        {
            var normalized = CatalogCacheKeys.NormalizeNickname(nickname);
            UserModel? user = null;
            if (!string.IsNullOrEmpty(normalized) && normalized != "_")
                user = await _users.GetUserByNameAsync(normalized);

            if (user == null)
            {
                return new SeoPageModel
                {
                    StatusCode = 404,
                    Title = $"Такого канала нет — {brand}",
                    Description = "Канал с таким адресом не найден.",
                    CanonicalPath = "/" + Uri.EscapeDataString(nickname.Trim().ToLowerInvariant()),
                    NoIndex = true,
                    BodyHtml =
                        "<main><h1>Такого канала нет</h1><p>Канал с таким адресом не найден.</p>" +
                        "<p><a href=\"/\">На главную</a></p></main>"
                };
            }

            var fullBan = await _sanctions.GetActiveBlockAsync(user.Id, PlatformSanctionTypes.FullBan);
            var live = user.CurrentStream is { IsLive: true } ? user.CurrentStream : null;
            var streamName = live?.StreamName?.Trim();
            var profile = user.ProfileDescription?.Trim() ?? string.Empty;
            var title = !string.IsNullOrWhiteSpace(streamName)
                ? $"{streamName} — {user.Nickname} — {brand}"
                : $"{user.Nickname} — {brand}";
            var description = !string.IsNullOrWhiteSpace(profile)
                ? SeoHtml.Truncate(profile, 300)
                : !string.IsNullOrWhiteSpace(streamName)
                    ? $"{user.Nickname} в эфире: {streamName}"
                    : $"Канал {user.Nickname} на {brand}.";

            var image = ResolveImage(user, live);
            var body = new System.Text.StringBuilder();
            body.Append("<main>");
            if (!string.IsNullOrWhiteSpace(image) && image != "/logo192.png")
                body.Append($"<p><img src=\"{SeoHtml.Encode(image)}\" alt=\"{SeoHtml.Encode(user.Nickname)}\"/></p>");
            body.Append($"<h1>{SeoHtml.Encode(user.Nickname)}</h1>");
            if (!string.IsNullOrWhiteSpace(streamName))
                body.Append($"<p>В эфире: {SeoHtml.Encode(streamName)}</p>");
            body.Append($"<p>{SeoHtml.Encode(string.IsNullOrWhiteSpace(profile) ? description : profile)}</p>");
            body.Append("<p><a href=\"/\">На главную</a></p>");
            body.Append("</main>");

            var json = new Dictionary<string, object?>
            {
                ["@context"] = "https://schema.org",
                ["@type"] = "ProfilePage",
                ["name"] = title,
                ["url"] = "/" + user.Nickname,
                ["mainEntity"] = new Dictionary<string, object?>
                {
                    ["@type"] = "Person",
                    ["name"] = user.Nickname,
                    ["description"] = description
                }
            };
            if (live != null)
            {
                json["@type"] = "ProfilePage";
                json["about"] = new Dictionary<string, object?>
                {
                    ["@type"] = "BroadcastEvent",
                    ["name"] = streamName,
                    ["isLiveBroadcast"] = true,
                    ["startDate"] = live.StartedAt
                };
            }

            return new SeoPageModel
            {
                Title = title,
                Description = description,
                CanonicalPath = "/" + user.Nickname,
                ImagePath = image,
                OgType = "profile",
                NoIndex = fullBan != null,
                BodyHtml = body.ToString(),
                JsonLd = SeoHtml.JsonLd(json)
            };
        }

        private static SeoPageModel BuildPrivate(string brand) => new()
        {
            Title = $"Вход — {brand}",
            Description = "Войдите, чтобы открыть эту страницу.",
            CanonicalPath = "/",
            NoIndex = true,
            BodyHtml = "<main><h1>Нужно войти</h1><p>Эта страница доступна после входа.</p></main>"
        };

        private static SeoPageModel BuildNotFound(string brand) => new()
        {
            StatusCode = 404,
            Title = $"Страница не найдена — {brand}",
            Description = $"Такой страницы на {brand} нет.",
            CanonicalPath = "/",
            NoIndex = true,
            BodyHtml = "<main><h1>Страница не найдена</h1><p><a href=\"/\">На главную</a></p></main>"
        };

        private async Task<HashSet<int>> ActiveFullBanUserIdsAsync(CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var ids = await _db.PlatformSanctions.AsNoTracking()
                .Where(s =>
                    s.Type == PlatformSanctionTypes.FullBan &&
                    s.Status == PlatformSanctionStatuses.Active &&
                    (s.ExpiresAt == null || s.ExpiresAt > now))
                .Select(s => s.TargetUserId)
                .Distinct()
                .ToListAsync(cancellationToken);
            return ids.ToHashSet();
        }

        private async Task<string> ReadIndexHtmlAsync(CancellationToken cancellationToken)
        {
            var path = _options.IndexHtmlPath;
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    return await File.ReadAllTextAsync(path, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Не удалось прочитать {IndexHtmlPath}", path);
            }

            return SeoHtml.FallbackTemplate;
        }

        private static string ResolveImage(UserModel user, Models.Stream.StreamModel? live)
        {
            if (live != null && !string.IsNullOrWhiteSpace(live.PreviewUrl))
            {
                var preview = live.PreviewUrl.Trim();
                if (preview.StartsWith('/'))
                    return preview;
                return $"/media/users/{user.Id}/streams/{live.Id}/{preview}";
            }

            var avatar = user.ProfileImage?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(avatar) ||
                avatar.Contains("default.png", StringComparison.OrdinalIgnoreCase))
                return "/logo192.png";
            return avatar.StartsWith('/') ? avatar : $"/media/{avatar}";
        }

        private static void AppendUrl(System.Text.StringBuilder xml, string origin, string path)
        {
            xml.Append("  <url><loc>");
            xml.Append(SeoHtml.Encode(origin.TrimEnd('/') + path));
            xml.AppendLine("</loc></url>");
        }
    }
}
