namespace StreamPlatformBackend.Services.Seo
{
    public sealed class SeoOptions
    {
        public const string SectionName = "Seo";

        /// <summary>Canonical origin, for example https://strimeno.ru. Empty uses the request host.</summary>
        public string PublicOrigin { get; set; } = string.Empty;

        public string IndexHtmlPath { get; set; } = "/var/www/SystemStream/build/index.html";

        public string BrandName { get; set; } = "Strimeno";

        /// <summary>Null means index only in Production.</summary>
        public bool? AllowIndexing { get; set; }

        public int HtmlCacheSeconds { get; set; } = 20;
    }
}
