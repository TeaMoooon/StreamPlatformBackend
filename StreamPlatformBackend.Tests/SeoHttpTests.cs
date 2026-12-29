using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace StreamPlatformBackend.Tests
{
    public class SeoHttpTests : IClassFixture<WebApplicationFactory<Program>>
    {
        private readonly WebApplicationFactory<Program> _factory;

        public SeoHttpTests(WebApplicationFactory<Program> factory)
        {
            _factory = factory;
        }

        [Fact]
        public async Task ChannelHtml_ContainsNicknameWithoutJavaScript()
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync("/teamoon");
            var html = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("teamoon", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<title>", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<div id=\"root\"></div>", html);
        }

        [Fact]
        public async Task MissingChannel_ReturnsNotFoundHtml()
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync("/no-such-channel-xyz");
            var html = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("Такого канала нет", html);
        }

        [Fact]
        public async Task Home_ReturnsHtml()
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        }

        [Fact]
        public async Task DottedChannel_ReachesRenderer()
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync("/no.such-channel-xyz");
            var html = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("Такого канала нет", html);
        }

        [Theory]
        [InlineData("/api/no-such-route")]
        [InlineData("/api/no-such-route.json")]
        [InlineData("/no-such-file.txt")]
        public async Task NonPagePaths_ReturnPlainNotFound(string path)
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync(path);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task Sitemap_ListsHomeSupportAndChannels()
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync("/sitemap.xml");
            var xml = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("/support", xml);
            Assert.Contains("/teamoon", xml);
        }

        [Fact]
        public async Task Robots_OnDevelopment_DisallowsAll()
        {
            using var client = _factory.CreateClient();
            using var response = await client.GetAsync("/robots.txt");
            var text = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Disallow: /", text);
        }
    }
}
