using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreamPlatformBackend.Models.Enums;

namespace StreamPlatformBackend.Tests
{
    public class StaffApiHttpTests : IClassFixture<StaffApiFactory>
    {
        private readonly StaffApiFactory _factory;

        public StaffApiHttpTests(StaffApiFactory factory)
        {
            _factory = factory;
        }

        [Theory]
        [InlineData("GET", "/api/staff/me")]
        [InlineData("GET", "/api/staff/audit")]
        [InlineData("GET", "/api/staff/stats")]
        [InlineData("GET", "/api/staff/users?q=ab")]
        [InlineData("GET", "/api/staff/tickets")]
        [InlineData("GET", "/api/staff/reports")]
        [InlineData("GET", "/api/staff/appeals")]
        [InlineData("GET", "/api/staff/sanctions")]
        [InlineData("POST", "/api/staff/sanctions")]
        [InlineData("PUT", "/api/staff/users/1/role")]
        [InlineData("POST", "/api/staff/tickets/1/reset-stream-key")]
        public async Task Guest_ShouldReceiveUnauthorized(string method, string path)
        {
            using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            using var response = await SendAsync(client, method, path, role: null);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Theory]
        [InlineData("GET", "/api/staff/me")]
        [InlineData("GET", "/api/staff/audit")]
        [InlineData("GET", "/api/staff/stats")]
        [InlineData("GET", "/api/staff/users?q=ab")]
        [InlineData("GET", "/api/staff/users/1")]
        [InlineData("GET", "/api/staff/tickets")]
        [InlineData("GET", "/api/staff/reports")]
        [InlineData("GET", "/api/staff/appeals")]
        [InlineData("GET", "/api/staff/sanctions")]
        [InlineData("POST", "/api/staff/sanctions")]
        [InlineData("PUT", "/api/staff/users/1/role")]
        [InlineData("PUT", "/api/staff/tickets/1")]
        [InlineData("POST", "/api/staff/tickets/1/reset-stream-key")]
        [InlineData("PUT", "/api/staff/reports/1")]
        [InlineData("PUT", "/api/staff/appeals/1")]
        public async Task User_ShouldReceiveForbidden(string method, string path)
        {
            using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            using var response = await SendAsync(client, method, path, UserRole.User);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        [Fact]
        public async Task Support_ShouldOpenStaffDesk_AndStayOutOfSafetyRoutes()
        {
            using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            using var me = await SendAsync(client, "GET", "/api/staff/me", UserRole.Support);
            using var tickets = await SendAsync(client, "GET", "/api/staff/tickets", UserRole.Support);
            using var reports = await SendAsync(client, "GET", "/api/staff/reports", UserRole.Support);
            using var sanctions = await SendAsync(client, "POST", "/api/staff/sanctions", UserRole.Support);
            using var role = await SendAsync(client, "PUT", "/api/staff/users/1/role", UserRole.Support);

            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            Assert.Equal(HttpStatusCode.OK, tickets.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, reports.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, sanctions.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, role.StatusCode);
        }

        [Fact]
        public async Task Safety_ShouldOpenSafetyDesk_AndStayOutOfTicketRoutes()
        {
            using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            using var me = await SendAsync(client, "GET", "/api/staff/me", UserRole.Safety);
            using var reports = await SendAsync(client, "GET", "/api/staff/reports", UserRole.Safety);
            using var tickets = await SendAsync(client, "GET", "/api/staff/tickets", UserRole.Safety);
            using var role = await SendAsync(client, "PUT", "/api/staff/users/1/role", UserRole.Safety);

            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            Assert.Equal(HttpStatusCode.OK, reports.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, tickets.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, role.StatusCode);
        }

        private static async Task<HttpResponseMessage> SendAsync(
            HttpClient client,
            string method,
            string path,
            string? role)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (!string.IsNullOrWhiteSpace(role))
                request.Headers.TryAddWithoutValidation(StaffTestAuthHandler.RoleHeader, role);

            if (method is "POST" or "PUT")
            {
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }

            return await client.SendAsync(request);
        }
    }

    public sealed class StaffApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddAuthentication()
                    .AddScheme<AuthenticationSchemeOptions, StaffTestAuthHandler>(
                        StaffTestAuthHandler.Scheme,
                        _ => { });

                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = StaffTestAuthHandler.Scheme;
                    options.DefaultChallengeScheme = StaffTestAuthHandler.Scheme;
                    options.DefaultForbidScheme = StaffTestAuthHandler.Scheme;
                });
            });
        }
    }

    public sealed class StaffTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string Scheme = "StaffTest";
        public const string RoleHeader = "X-Test-Role";

        public StaffTestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(RoleHeader, out var roleValues))
                return Task.FromResult(AuthenticateResult.NoResult());

            var role = UserRole.Normalize(roleValues.ToString());
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "1"),
                new Claim(ClaimTypes.Name, "staff-http-test"),
                new Claim(ClaimTypes.Role, role)
            };
            var identity = new ClaimsIdentity(claims, Scheme);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
