using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamPlatformBackend.Services.Seo
{
    public sealed class SeoPageModel
    {
        public int StatusCode { get; init; } = 200;
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string CanonicalPath { get; init; } = "/";
        public string ImagePath { get; init; } = "/logo192.png";
        public string OgType { get; init; } = "website";
        public bool NoIndex { get; init; }
        public string BodyHtml { get; init; } = string.Empty;
        public string JsonLd { get; init; } = string.Empty;
    }

    public static class SeoHtml
    {
        private static readonly Regex TitleTag = new("<title>.*?</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex DescriptionTag = new("<meta\\s+name=[\"']description[\"']\\s+content=[\"'].*?[\"']\\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex OgTitleTag = new("<meta\\s+property=[\"']og:title[\"']\\s+content=[\"'].*?[\"']\\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex OgDescriptionTag = new("<meta\\s+property=[\"']og:description[\"']\\s+content=[\"'].*?[\"']\\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex RootDiv = new("<div\\s+id=[\"']root[\"']\\s*>\\s*</div>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TitleBrand = new("^(.*?)\\s+[—-]\\s+", RegexOptions.Compiled);

        // Lives inside #root so React removes it on mount; every rule is scoped to .seo-fallback.
        private const string FallbackStyle =
            "<style>.seo-fallback{min-height:100vh;background:#0e0e10;color:#efeff1;font-family:Inter,system-ui,sans-serif}" +
            ".seo-fallback main{max-width:720px;margin:0 auto;padding:24px 16px;line-height:1.5}" +
            ".seo-fallback a{color:#bf94ff}" +
            ".seo-fallback img{max-width:96px;border-radius:12px}</style>";

        public const string FallbackTemplate =
            "<!doctype html><html lang=\"ru\"><head><meta charset=\"utf-8\"/>" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>" +
            "<meta name=\"description\" content=\"\"/>" +
            "<meta property=\"og:title\" content=\"\"/>" +
            "<meta property=\"og:description\" content=\"\"/>" +
            "<title></title></head><body>" +
            "<noscript>Для работы сайта необходим JavaScript.</noscript>" +
            "<div id=\"root\"></div></body></html>";

        public static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

        public static string Truncate(string? value, int max)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length <= max)
                return text;
            return text[..Math.Max(0, max - 1)].TrimEnd() + "…";
        }

        public static string BrandFromIndexHtml(string html, string fallback)
        {
            var match = TitleTag.Match(html);
            if (!match.Success)
                return fallback;

            var inner = Regex.Replace(match.Value, "</?title>", string.Empty, RegexOptions.IgnoreCase).Trim();
            var brand = TitleBrand.Match(inner);
            if (brand.Success && !string.IsNullOrWhiteSpace(brand.Groups[1].Value))
                return WebUtility.HtmlDecode(brand.Groups[1].Value.Trim());

            return string.IsNullOrWhiteSpace(inner) ? fallback : WebUtility.HtmlDecode(inner);
        }

        public static string AbsoluteUrl(string origin, string? path)
        {
            var baseOrigin = origin.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(path))
                return baseOrigin + "/logo192.png";
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return path;
            return path.StartsWith('/') ? baseOrigin + path : baseOrigin + "/" + path;
        }

        public static string Render(string template, SeoPageModel page, string origin)
        {
            var html = string.IsNullOrWhiteSpace(template) ? FallbackTemplate : template;
            var title = Encode(page.Title);
            var description = Encode(page.Description);
            var canonical = Encode(AbsoluteUrl(origin, page.CanonicalPath));
            var image = Encode(AbsoluteUrl(origin, page.ImagePath));
            var robots = page.NoIndex ? "noindex, nofollow" : "index, follow";

            html = TitleTag.Replace(html, $"<title>{title}</title>", 1);
            html = UpsertMeta(html, DescriptionTag, $"<meta name=\"description\" content=\"{description}\"/>");
            html = UpsertMeta(html, OgTitleTag, $"<meta property=\"og:title\" content=\"{title}\"/>");
            html = UpsertMeta(html, OgDescriptionTag, $"<meta property=\"og:description\" content=\"{description}\"/>");

            var extra = new StringBuilder();
            extra.Append($"<link rel=\"canonical\" href=\"{canonical}\"/>");
            extra.Append($"<meta name=\"robots\" content=\"{robots}\"/>");
            extra.Append($"<meta property=\"og:url\" content=\"{canonical}\"/>");
            extra.Append($"<meta property=\"og:image\" content=\"{image}\"/>");
            extra.Append($"<meta property=\"og:type\" content=\"{Encode(page.OgType)}\"/>");
            extra.Append("<meta property=\"og:locale\" content=\"ru_RU\"/>");
            extra.Append("<meta name=\"twitter:card\" content=\"summary\"/>");
            extra.Append($"<meta name=\"twitter:title\" content=\"{title}\"/>");
            extra.Append($"<meta name=\"twitter:description\" content=\"{description}\"/>");
            extra.Append($"<meta name=\"twitter:image\" content=\"{image}\"/>");
            if (!string.IsNullOrWhiteSpace(page.JsonLd))
                extra.Append("<script type=\"application/ld+json\">").Append(page.JsonLd).Append("</script>");

            html = html.Replace("</head>", extra + "</head>", StringComparison.OrdinalIgnoreCase);

            var root = $"<div id=\"root\"><div class=\"seo-fallback\">{FallbackStyle}{page.BodyHtml}</div></div>";
            if (RootDiv.IsMatch(html))
                html = RootDiv.Replace(html, root, 1);
            else
                html = html.Replace("<div id=\"root\"></div>", root, StringComparison.OrdinalIgnoreCase);

            return html;
        }

        public static string JsonLd(object value) =>
            JsonSerializer.Serialize(value);

        private static string UpsertMeta(string html, Regex pattern, string tag)
        {
            if (pattern.IsMatch(html))
                return pattern.Replace(html, tag, 1);
            return html.Replace("</head>", tag + "</head>", StringComparison.OrdinalIgnoreCase);
        }
    }
}
