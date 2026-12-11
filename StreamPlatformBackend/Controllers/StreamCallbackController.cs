using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Services;
using System.Text.Json;

[ApiController]
[Route("api/[controller]")]
public class StreamCallbackController : ControllerBase
{
    private readonly IStreamService _streamService;
    private readonly ILogger<StreamCallbackController> _logger;
    private readonly AppDbContext _context;
    private readonly string _rtmpSecret;
    private readonly bool _isRtmpSecretConfigured;

    public StreamCallbackController(
        IStreamService streamService,
        ILogger<StreamCallbackController> logger,
        AppDbContext context,
        IConfiguration configuration)
    {
        _streamService = streamService;
        _logger = logger;
        _context = context;
        _rtmpSecret = configuration["Rtmp:Secret"]?.Trim() ?? string.Empty;
        _isRtmpSecretConfigured = RtmpCallbackAuth.IsConfigured(_rtmpSecret);
    }

    [HttpPost("start")]
    public async Task<IActionResult> OnStreamStart()
    {
        try
        {
            var authFailure = ValidateRtmpSecret();
            if (authFailure != null)
                return authFailure;

            var callback = await ReadPublishCallbackAsync();
            return await AcceptPublishAsync(callback.StreamKey, callback.PublisherIp);
        }
        catch (UnauthorizedAccessException ex)
        {
            // nginx-rtmp / OBS не показывают этот текст пользователю — только отклоняют publish.
            // Текст остаётся в логах и теле ответа для отладки.
            _logger.LogWarning("Stream start denied: {Message}", ex.Message);
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Stream start bad request");
            return BadRequest(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "=== STREAM START ERROR ===");
            return StatusCode(500);
        }
    }

    /// <summary>
    /// MediaMTX external auth. One path is one stream, however many video tracks arrived.
    /// Identity is the stream key in the path. Empty user/password are normal.
    /// </summary>
    [HttpPost("auth")]
    public async Task<IActionResult> OnMediaMtxAuth()
    {
        try
        {
            var authFailure = ValidateRtmpSecret();
            if (authFailure != null)
                return authFailure;

            var callback = await ReadPublishCallbackAsync();
            if (string.IsNullOrEmpty(callback.Action))
                return BadRequest("action is required");

            if (!string.Equals(callback.Action, "publish", StringComparison.OrdinalIgnoreCase))
                return Ok();

            return await AcceptPublishAsync(callback.StreamKey, callback.PublisherIp);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning("Stream start denied: {Message}", ex.Message);
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Stream start bad request");
            return BadRequest(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "=== STREAM AUTH ERROR ===");
            return StatusCode(500);
        }
    }

    [HttpPost("end")]
    public async Task<IActionResult> OnStreamEnd()
    {
        try
        {
            var authFailure = ValidateRtmpSecret();
            if (authFailure != null)
                return authFailure;

            var callback = await ReadPublishCallbackAsync();

            _logger.LogInformation("=== STREAM END CALLBACK === streamKey={Key}", callback.StreamKey);
            if (string.IsNullOrEmpty(callback.StreamKey))
                return BadRequest(new { message = "Stream key is required" });

            if (!TryParseUserIdFromStreamKey(callback.StreamKey, out int userId))
                return BadRequest(new { message = "Invalid stream key format" });

            await _streamService.EndStreamAsync(userId, callback.StreamKey);
            return Ok();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "=== STREAM END ERROR ===");
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Internal error" });
        }
    }

    [HttpPost("ping")]
    public async Task<IActionResult> OnPing([FromQuery(Name = "stream_key")] string streamKey)
    {
        try
        {
            if (string.IsNullOrEmpty(streamKey)) return BadRequest();

            var authFailure = ValidateRtmpSecret();
            if (authFailure != null)
                return authFailure;

            if (!TryParseUserIdFromStreamKey(streamKey, out int userId)) return BadRequest();
            var userStreamKey = await _context.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.StreamKey)
                .FirstOrDefaultAsync();
            if (string.IsNullOrEmpty(userStreamKey) || !string.Equals(userStreamKey, streamKey, StringComparison.Ordinal))
                return Unauthorized();

            await _streamService.UpdateHeartbeatAsync(userId, streamKey);
            return Ok();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ping error for {Key}", streamKey);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Internal error" });
        }
    }

    private async Task<IActionResult> AcceptPublishAsync(string? streamKey, string? publisherIp)
    {
        if (string.IsNullOrEmpty(streamKey))
            return BadRequest("Stream key is required");

        _logger.LogInformation(
            "=== STREAM START CALLBACK === streamKey={Key} addr={Addr}",
            streamKey, publisherIp ?? "-");

        if (!TryParseUserIdFromStreamKey(streamKey, out int userId))
            return BadRequest("Invalid stream key format");

        var userStreamKey = await _context.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.StreamKey)
            .FirstOrDefaultAsync();
        if (string.IsNullOrEmpty(userStreamKey) || !string.Equals(userStreamKey, streamKey, StringComparison.Ordinal))
            return Unauthorized("Invalid stream key");

        await _streamService.StartStreamAsync(userId, streamKey, publisherIp);
        return Ok();
    }

    private IActionResult? ValidateRtmpSecret()
    {
        if (!_isRtmpSecretConfigured)
            return Unauthorized("RTMP secret is not configured");

        var provided = RtmpCallbackAuth.ReadProvidedSecret(Request);

        // Header only (X-Rtmp-Secret). The :5155 proxy injects it —
        // query-string ?secret= is no longer accepted (even from loopback).
        if (!RtmpCallbackAuth.SecretsMatch(_rtmpSecret, provided))
            return Unauthorized("Invalid secret");

        return null;
    }

    private bool TryParseUserIdFromStreamKey(string streamKey, out int userId)
    {
        userId = 0;
        if (string.IsNullOrEmpty(streamKey) || !streamKey.StartsWith("live_")) return false;

        var parts = streamKey.Split('_', 3); // split максимум на 3 части, Guid после userId
        return parts.Length >= 2 && int.TryParse(parts[1], out userId);
    }

    /// <summary>
    /// nginx-rtmp: form <c>name</c> + <c>addr</c>.
    /// SRS: JSON <c>stream</c> (+ optional <c>ip</c>).
    /// MediaMTX: JSON <c>action</c>, <c>path</c> (<c>live/{streamKey}</c>), <c>ip</c>.
    /// </summary>
    private async Task<PublishCallback> ReadPublishCallbackAsync()
    {
        if (Request.HasFormContentType)
        {
            try
            {
                var form = await Request.ReadFormAsync();
                var name = form["name"].ToString();
                var addr = form["addr"].ToString();
                if (!string.IsNullOrEmpty(name))
                    return new PublishCallback(null, NormalizeStreamKey(name), string.IsNullOrWhiteSpace(addr) ? null : addr.Trim());
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return default;
            }
        }

        if (Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                using var doc = await JsonDocument.ParseAsync(Request.Body);
                string? action = null;
                string? rawKey = null;
                string? ip = null;

                if (doc.RootElement.TryGetProperty("action", out var actionEl) &&
                    actionEl.ValueKind == JsonValueKind.String)
                {
                    action = actionEl.GetString()?.Trim();
                }

                if (doc.RootElement.TryGetProperty("path", out var pathEl) &&
                    pathEl.ValueKind == JsonValueKind.String)
                {
                    rawKey = pathEl.GetString();
                }
                else if (doc.RootElement.TryGetProperty("stream", out var streamEl) &&
                         streamEl.ValueKind == JsonValueKind.String)
                {
                    rawKey = streamEl.GetString();
                }

                if (doc.RootElement.TryGetProperty("ip", out var ipEl) &&
                    ipEl.ValueKind == JsonValueKind.String)
                {
                    ip = ipEl.GetString()?.Trim();
                }
                else if (doc.RootElement.TryGetProperty("addr", out var addrEl) &&
                         addrEl.ValueKind == JsonValueKind.String)
                {
                    ip = addrEl.GetString()?.Trim();
                }

                return new PublishCallback(
                    string.IsNullOrWhiteSpace(action) ? null : action,
                    NormalizeStreamKey(rawKey),
                    string.IsNullOrWhiteSpace(ip) ? null : ip);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // Адверсиальные/битые payload'ы должны давать корректный 400,
                // а не приводить к 500 из-за необработанного исключения.
                return default;
            }
        }

        return default;
    }

    private static string? NormalizeStreamKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        // MediaMTX path is "live/{streamKey}". SRS sometimes appends a suffix (.live).
        var key = raw.Split('?')[0].Trim().Trim('/');
        var slash = key.LastIndexOf('/');
        if (slash >= 0)
            key = key[(slash + 1)..];

        var dot = key.IndexOf('.');
        if (dot > 0 && key.StartsWith("live_", StringComparison.Ordinal))
            key = key[..dot];

        return key;
    }

    private readonly record struct PublishCallback(string? Action, string? StreamKey, string? PublisherIp);
}
