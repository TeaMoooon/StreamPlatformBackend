using System.Net.Http;
using System.Text.Json;

namespace StreamPlatformBackend.Services
{
    /// <summary>
    /// Asks MediaMTX (local Control API) to kick an active RTMP publisher so rotate/ban
    /// does not leave a zombie session under the old stream key.
    /// </summary>
    public interface IRtmpPublisherControl
    {
        Task TryDropPublisherAsync(string streamKey, CancellationToken ct = default);
    }

    public sealed class RtmpPublisherControl : IRtmpPublisherControl
    {
        internal const string DefaultApiUrl = "http://127.0.0.1:9997";

        private readonly HttpClient _http;
        private readonly ILogger<RtmpPublisherControl> _logger;
        private readonly string _apiBase;

        public RtmpPublisherControl(
            HttpClient http,
            IConfiguration configuration,
            ILogger<RtmpPublisherControl> logger)
        {
            _http = http;
            _logger = logger;
            var configured = configuration["Rtmp:MediaMtxApiUrl"];
            _apiBase = string.IsNullOrWhiteSpace(configured)
                ? DefaultApiUrl
                : configured.Trim().TrimEnd('/');
        }

        public async Task TryDropPublisherAsync(string streamKey, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(streamKey))
                return;

            if (!System.Text.RegularExpressions.Regex.IsMatch(streamKey, @"^[A-Za-z0-9_-]+$"))
            {
                _logger.LogWarning("Refusing RTMP kick for unsafe stream key");
                return;
            }

            try
            {
                var conns = await ListPublishersAsync(ct);
                var path = "live/" + streamKey;
                var kicked = 0;
                foreach (var conn in conns)
                {
                    if (!string.Equals(conn.Path, path, StringComparison.Ordinal)
                        && !string.Equals(conn.Path, streamKey, StringComparison.Ordinal))
                        continue;
                    if (!string.IsNullOrEmpty(conn.State)
                        && !string.Equals(conn.State, "publish", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!await KickAsync(conn.Id, ct))
                        continue;
                    kicked++;
                }

                if (kicked == 0)
                {
                    _logger.LogInformation("No RTMP publisher to kick for {StreamKey}", MaskKey(streamKey));
                    return;
                }

                _logger.LogInformation("RTMP publisher kicked for {StreamKey}", MaskKey(streamKey));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
            {
                _logger.LogWarning(ex, "RTMP kick failed for {StreamKey}", MaskKey(streamKey));
            }
        }

        private async Task<List<RtmpConn>> ListPublishersAsync(CancellationToken ct)
        {
            var current = await GetListAsync("/v3/rtmp/conns/list?itemsPerPage=100", ct);
            if (current != null)
                return current;
            var legacy = await GetListAsync("/v3/rtmpconns/list?itemsPerPage=100", ct);
            return legacy ?? new List<RtmpConn>();
        }

        private async Task<List<RtmpConn>?> GetListAsync(string relativeUrl, CancellationToken ct)
        {
            using var response = await _http.GetAsync(_apiBase + relativeUrl, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("MediaMTX connection list returned {Status}", (int)response.StatusCode);
                return new List<RtmpConn>();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return new List<RtmpConn>();

            var list = new List<RtmpConn>();
            foreach (var item in items.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var path = item.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null;
                var state = item.TryGetProperty("state", out var stateEl) ? stateEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(path))
                    continue;
                list.Add(new RtmpConn(id, path, state));
            }

            return list;
        }

        private async Task<bool> KickAsync(string id, CancellationToken ct)
        {
            if (!Guid.TryParse(id, out _))
            {
                _logger.LogWarning("Refusing RTMP kick for a non-guid connection id");
                return false;
            }

            var url = $"{_apiBase}/v3/rtmp/conns/kick/{Uri.EscapeDataString(id)}";
            using var response = await _http.PostAsync(url, content: null, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                var legacy = $"{_apiBase}/v3/rtmpconns/kick/{Uri.EscapeDataString(id)}";
                using var legacyResponse = await _http.PostAsync(legacy, content: null, ct);
                return legacyResponse.IsSuccessStatusCode;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("MediaMTX kick returned {Status}", (int)response.StatusCode);
                return false;
            }

            return true;
        }

        private static string MaskKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length < 10)
                return "***";
            return key[..8] + "…";
        }

        private readonly record struct RtmpConn(string Id, string Path, string? State);
    }

    /// <summary>No-op control used in unit tests / when the API is unused.</summary>
    public sealed class NullRtmpPublisherControl : IRtmpPublisherControl
    {
        public static readonly NullRtmpPublisherControl Instance = new();
        public Task TryDropPublisherAsync(string streamKey, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
