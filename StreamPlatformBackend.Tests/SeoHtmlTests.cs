using StreamPlatformBackend.Services.Seo;

namespace StreamPlatformBackend.Tests
{
    public class SeoHtmlTests
    {
        [Fact]
        public void Encode_EscapesUserHtml()
        {
            Assert.Equal("&lt;script&gt;x&lt;/script&gt;", SeoHtml.Encode("<script>x</script>"));
        }

        [Fact]
        public void BrandFromIndexHtml_ReadsTitlePrefix()
        {
            const string html = "<html><head><title>Strimeno — прямые эфиры</title></head></html>";
            Assert.Equal("Strimeno", SeoHtml.BrandFromIndexHtml(html, "fallback"));
        }

        [Fact]
        public void Render_PutsChannelTextIntoRootAndHead()
        {
            var page = new SeoPageModel
            {
                Title = "teamoon — Strimeno",
                Description = "Канал teamoon на Strimeno.",
                CanonicalPath = "/teamoon",
                ImagePath = "/media/users/15/avatar.jpg",
                BodyHtml = "<main><h1>teamoon</h1></main>"
            };

            var html = SeoHtml.Render(SeoHtml.FallbackTemplate, page, "https://192.168.1.167");

            Assert.Contains("<title>teamoon — Strimeno</title>", html);
            Assert.Contains("<h1>teamoon</h1>", html);
            Assert.Contains("rel=\"canonical\" href=\"https://192.168.1.167/teamoon\"", html);
            Assert.Contains("property=\"og:image\" content=\"https://192.168.1.167/media/users/15/avatar.jpg\"", html);
            Assert.DoesNotContain("<div id=\"root\"></div>", html);
        }

        [Fact]
        public void Render_ScopesFallbackStylesInsideRoot()
        {
            var page = new SeoPageModel
            {
                Title = "teamoon — Strimeno",
                BodyHtml = "<main><h1>teamoon</h1></main>"
            };

            var html = SeoHtml.Render(SeoHtml.FallbackTemplate, page, "https://192.168.1.167");

            var rootStart = html.IndexOf("<div id=\"root\">", StringComparison.Ordinal);
            Assert.True(rootStart > 0);
            Assert.DoesNotContain("<style", html[..rootStart]);
            Assert.Contains("<div id=\"root\"><div class=\"seo-fallback\"><style>", html);
            Assert.Contains("<main><h1>teamoon</h1></main></div></div>", html);

            var styleStart = html.IndexOf("<style>", rootStart, StringComparison.Ordinal) + "<style>".Length;
            var style = html[styleStart..html.IndexOf("</style>", styleStart, StringComparison.Ordinal)];
            var rules = style.Split('}', StringSplitOptions.RemoveEmptyEntries);
            Assert.NotEmpty(rules);
            Assert.All(rules, rule => Assert.StartsWith(".seo-fallback", rule));
        }

        [Theory]
        [InlineData("/", SeoPageKind.Home)]
        [InlineData("/support", SeoPageKind.Support)]
        [InlineData("/teamoon", SeoPageKind.Channel)]
        [InlineData("/dr.dre", SeoPageKind.Channel)]
        [InlineData("/dashboard", SeoPageKind.Private)]
        [InlineData("/teamoon/manage", SeoPageKind.Private)]
        [InlineData("/no/such", SeoPageKind.NotFound)]
        public void Classify_MapsPublicAndPrivatePaths(string path, SeoPageKind kind)
        {
            Assert.Equal(kind, SeoPath.Classify(path).Kind);
        }
    }
}
