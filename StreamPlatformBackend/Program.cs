using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using StackExchange.Redis;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Hubs;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Services;
using StreamPlatformBackend.Services.NotificationService;
using StreamPlatformBackend.Services.Seo;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
// Local overrides (gitignored). Prefer this over committing secrets to appsettings.json.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
LocalSecretsGuard.EnsureConfigured(builder.Configuration);

// Добавляем поддержку JSON и контроллеров
builder.Services.AddControllers();

var maxImageBytes = Math.Max(
    64 * 1024,
    builder.Configuration.GetValue("Uploads:MaxImageBytes", ImageUploadValidator.DefaultMaxImageBytes));
// Allow small multipart overhead above the validated image limit.
var maxRequestBodyBytes = maxImageBytes + (512 * 1024);

builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = maxRequestBodyBytes;
    options.ValueLengthLimit = int.MaxValue;
});

// ⭐ Swagger с поддержкой XML комментариев ⭐
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Stream Platform API",
        Version = "v1",
        Description = "API for streaming platform"
    });

    // Поддержка JWT
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });

    // Подключаем XML комментарии
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    options.IncludeXmlComments(xmlPath);
});



// Добавляем DbContext
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));


// Регистрация сервисов
builder.Services.AddScoped<IPasswordHasherService, PasswordHasherService>();
builder.Services.AddScoped<IJwtService, JwtService>();
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
builder.Services.AddScoped<ILoginHistoryService, LoginHistoryService>();
builder.Services.AddScoped<IUserSecurityEventService, UserSecurityEventService>();
builder.Services.AddScoped<IAuthCookieService, AuthCookieService>();
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<INotificationSender, NotificationSender>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<IImageUploadValidator, ImageUploadValidator>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IStreamService, StreamService>();
builder.Services.AddScoped<IStreamLiveNotifier, StreamLiveNotifier>();
builder.Services.AddScoped<IChatNicknameNotifier, ChatNicknameNotifier>();
builder.Services.AddHttpClient<IRtmpPublisherControl, RtmpPublisherControl>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(3);
});



builder.Services.AddSingleton<ICatalogCache, RedisCatalogCache>();
builder.Services.AddScoped<IRedisChatService, RedisChatService>();
builder.Services.AddScoped<IStreamChatBanService, StreamChatBanService>();
builder.Services.AddScoped<IStreamChatHistoryService, StreamChatHistoryService>();
builder.Services.AddScoped<IStreamTeamService, StreamTeamService>();
builder.Services.AddScoped<IStreamChatModerationLogService, StreamChatModerationLogService>();
builder.Services.AddScoped<IStreamDashboardService, StreamDashboardService>();
builder.Services.AddScoped<ICategoryBannerSeedService, CategoryBannerSeedService>();
builder.Services.AddScoped<IStaffAuditService, StaffAuditService>();
builder.Services.AddScoped<IStaffUserService, StaffUserService>();
builder.Services.AddScoped<IStaffStatsService, StaffStatsService>();
builder.Services.AddScoped<IPlatformSanctionService, PlatformSanctionService>();
builder.Services.AddScoped<IPlatformReportService, PlatformReportService>();
builder.Services.AddScoped<ISupportTicketService, SupportTicketService>();
builder.Services.AddScoped<ITicketAttachmentService, TicketAttachmentService>();
builder.Services.AddScoped<IPlatformAppealService, PlatformAppealService>();
builder.Services.Configure<SeoOptions>(builder.Configuration.GetSection(SeoOptions.SectionName));
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ISeoDocumentService, SeoDocumentService>();
builder.Services.AddHostedService<CategoryBannerSeedHostedService>();
builder.Services.AddHostedService<SanctionExpireHostedService>();



builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("Redis");
});

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var redis = builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is not configured (set appsettings.Local.json or env)");
    return ConnectionMultiplexer.Connect(redis);
});

// After UseForwardedHeaders, RemoteIpAddress is the client IP only when the immediate
// peer is a known proxy (nginx on loopback). Do not trust X-Forwarded-For from the public.
static string ClientIp(HttpContext httpContext) =>
    httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Trust only local nginx — clearing KnownProxies would let any client spoof XFF.
    options.KnownProxies.Clear();
    options.KnownNetworks.Clear();
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            message = "Слишком много запросов. Подождите минуту и попробуйте снова."
        }, cancellationToken);
    };

    // login / register — anti brute-force
    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // public search / autocomplete (when endpoints exist)
    options.AddPolicy("search", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("seo", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // stream-key GET (owner dashboard) — auth-only, can be polled lightly
    options.AddPolicy("sensitive_read", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // regenerate key, revoke sessions, reports
    options.AddPolicy("sensitive", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientIp(httpContext),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});


// Аутентификация JWT
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var secretKey = builder.Configuration["Jwt:SecretKey"];
        if (string.IsNullOrWhiteSpace(secretKey) || secretKey.Length < 32)
            throw new InvalidOperationException("Jwt:SecretKey must be configured in appsettings.Local.json or env (min 32 chars)");

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "StreamPlatformBackend",
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"] ?? "StreamPlatformUsers",
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
            ClockSkew = TimeSpan.Zero
        };

        // Resolve JWT from (1) Authorization header (default), (2) HttpOnly cookie.
        // No access_token query for SignalR — FE uses withCredentials cookies; query JWTs leak to logs.
        // After signature validation, require the session family (sid) to still be active —
        // otherwise remote logout would leave access JWT usable until expiry.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (!string.IsNullOrEmpty(context.Token))
                    return Task.CompletedTask;

                if (context.Request.Cookies.TryGetValue(AuthCookieNames.Access, out var cookieToken)
                    && !string.IsNullOrWhiteSpace(cookieToken))
                {
                    context.Token = cookieToken;
                }

                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var sidValue = context.Principal?.FindFirst(JwtService.SessionFamilyClaim)?.Value;
                if (string.IsNullOrWhiteSpace(sidValue) || !Guid.TryParseExact(sidValue, "N", out var familyId))
                {
                    // Force re-login so every access JWT carries a revocable session id.
                    context.Fail("Session claim missing — please sign in again");
                    return;
                }

                var refreshTokens = context.HttpContext.RequestServices.GetRequiredService<IRefreshTokenService>();
                if (!await refreshTokens.IsSessionFamilyActiveAsync(familyId))
                {
                    context.Fail("Session has been revoked");
                    return;
                }

                // Staff policies read role claims — refresh from DB so a demote takes effect
                // even if an access JWT was issued before the role change (sid still active).
                var userIdRaw = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                if (int.TryParse(userIdRaw, out var userId) &&
                    context.Principal?.Identity is ClaimsIdentity identity)
                {
                    var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                    var dbRole = await db.Users.AsNoTracking()
                        .Where(u => u.Id == userId)
                        .Select(u => u.Role)
                        .FirstOrDefaultAsync();
                    if (dbRole != null)
                    {
                        var normalized = UserRole.Normalize(dbRole);
                        foreach (var claim in identity.FindAll(ClaimTypes.Role).ToList())
                            identity.RemoveClaim(claim);
                        foreach (var claim in identity.FindAll("Role").ToList())
                            identity.RemoveClaim(claim);
                        identity.AddClaim(new Claim(ClaimTypes.Role, normalized));
                        identity.AddClaim(new Claim("Role", normalized));
                    }
                }
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("StaffOnly", policy =>
        policy.RequireRole(UserRole.StaffRoles));

    options.AddPolicy("StaffTickets", policy =>
        policy.RequireRole(UserRole.TicketStaffRoles));

    options.AddPolicy("StaffModerator", policy =>
        policy.RequireRole(UserRole.PlatformModeratorRoles));

    options.AddPolicy("StaffAdmin", policy =>
        policy.RequireRole(UserRole.AdminRoles));
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(10);
    options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(10);
    options.Limits.MaxRequestBodySize = maxRequestBodyBytes;
});




// CORS — explicit SPA origins + credentials (required for HttpOnly auth cookies).
// Never AllowAnyOrigin.
builder.Services.AddCors(options =>
{
    var allowedOrigins = CorsPolicyConfig.ResolveAllowedOrigins(
        builder.Configuration,
        builder.Environment);

    options.AddPolicy(CorsPolicyConfig.PolicyName, policy =>
        CorsPolicyConfig.ApplyFrontendPolicy(policy, allowedOrigins));
});



// WebSocket / SignalR
builder.Services.AddSignalR()
    .AddStackExchangeRedis(builder.Configuration.GetConnectionString("Redis"));



builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Debug);

var app = builder.Build();

// Swagger только на Development. Страница ошибки разработчика не включается:
// необработанный сбой отвечает короткой фразой, стек остаётся в логе.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Stream Platform API v1");
        options.RoutePrefix = "swagger"; // Swagger доступен по /swagger
    });
}


// Инициализация БД
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var context = services.GetRequiredService<AppDbContext>();
        context.Database.Migrate();
        Console.WriteLine("Database migrated successfully");

        var nicknameLogger = services.GetRequiredService<ILogger<Program>>();
        try
        {
            var nicknames = await NicknameCleanup.TrimStoredAsync(context);
            var catalog = services.GetRequiredService<ICatalogCache>();
            foreach (var (userId, oldName, newName) in nicknames.Fixed)
            {
                nicknameLogger.LogInformation("Trimmed nickname of user {UserId} to {Nickname}", userId, newName);
                await catalog.InvalidateChannelAsync(userId, oldName, newName);
            }
            foreach (var (userId, nickname) in nicknames.Conflicts)
                nicknameLogger.LogWarning("Nickname of user {UserId} \"{Nickname}\" was not trimmed: the trimmed name is taken", userId, nickname);
        }
        catch (Exception ex)
        {
            nicknameLogger.LogError(ex, "Nickname cleanup failed");
        }

        var banService = services.GetRequiredService<IStreamChatBanService>();
        await banService.SyncAllToRedisAsync();
        Console.WriteLine("Chat bans synced to Redis");

        var teamService = services.GetRequiredService<IStreamTeamService>();
        await teamService.SyncAllToRedisAsync();
        Console.WriteLine("Stream team synced to Redis");
    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Ошибка при миграции базы данных");
    }
}

app.UseExceptionHandler(handler =>
{
    handler.Run(async context =>
    {
        var failure = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
        if (failure?.Error != null)
        {
            var log = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("UnhandledException");
            log.LogError(failure.Error, "Unhandled exception {Method} {Path}", context.Request.Method, context.Request.Path.Value);
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { message = "Внутренняя ошибка сервера" });
    });
});

app.UseForwardedHeaders();
app.UseRouting();
app.UseCors(CorsPolicyConfig.PolicyName);
app.UseRateLimiter();

app.UseHttpsRedirection();

var mediaPath = builder.Configuration["Media:Path"];

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(mediaPath),
    RequestPath = "/media"
});

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<StreamHub>("/hubs/streamHub");
app.MapHub<NotificationHub>("/hubs/notificationHub");

// The default fallback skips paths with a dot, which would hide channels such as /dr.dre.
app.MapFallback("{*path}", async (HttpContext context, ISeoDocumentService seo) =>
{
    if (SeoPath.IsNonPage(context.Request.Path))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        return;
    }

    var origin = seo.ResolveOrigin(context.Request);
    var (status, html) = await seo.RenderAsync(context.Request.Path, origin, context.RequestAborted);
    context.Response.StatusCode = status;
    context.Response.ContentType = "text/html; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache";
    if (HttpMethods.IsHead(context.Request.Method))
        return;

    await context.Response.WriteAsync(html);
}).RequireRateLimiting("seo");

app.Run();

public partial class Program { }