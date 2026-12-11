using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class RtmpPublisherControlTests
    {
        [Fact]
        public async Task TryDropPublisher_KicksOnlyTheMatchingPublishConnection()
        {
            var handler = new RecordingHandler("""
                {"itemCount":3,"pageCount":1,"items":[
                  {"id":"11111111-1111-1111-1111-111111111111","state":"publish","path":"live/live_9_key"},
                  {"id":"22222222-2222-2222-2222-222222222222","state":"publish","path":"live/live_other"},
                  {"id":"33333333-3333-3333-3333-333333333333","state":"read","path":"live/live_9_key"}
                ]}
                """);
            var control = NewControl(handler);

            await control.TryDropPublisherAsync("live_9_key");

            var posts = handler.Calls.Where(c => c.Method == HttpMethod.Post).Select(c => c.Url).ToList();
            Assert.Single(posts);
            Assert.Contains("/v3/rtmp/conns/kick/11111111-1111-1111-1111-111111111111", posts[0]);
        }

        [Fact]
        public async Task TryDropPublisher_DoesNotCallApi_ForUnsafeKey()
        {
            var handler = new RecordingHandler("""{"items":[]}""");
            var control = NewControl(handler);

            await control.TryDropPublisherAsync("live/../x");

            Assert.Empty(handler.Calls);
        }

        private static RtmpPublisherControl NewControl(RecordingHandler handler)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["Rtmp:MediaMtxApiUrl"] = "http://127.0.0.1:9997"
                })
                .Build();
            return new RtmpPublisherControl(
                new HttpClient(handler),
                configuration,
                NullLogger<RtmpPublisherControl>.Instance);
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly string _json;
            public List<(HttpMethod Method, string Url)> Calls { get; } = new();

            public RecordingHandler(string json) => _json = json;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls.Add((request.Method, request.RequestUri!.ToString()));
                if (request.Method == HttpMethod.Get)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(_json, Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
        }
    }
}
