using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using garge_api.Models;
using garge_api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SjolystInnovation.AppKit.Consent;
using SjolystInnovation.AppKit.Hosting;
using Xunit;

namespace garge_api.Tests;

/// <summary>The cookie consent log from AppKit.Consent, on the routes and policy garge-app uses.</summary>
public class ConsentEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid ConsentId = Guid.Parse("3f2a6c1e-0b7d-4e8a-9c55-1d2e3f4a5b6c");

    private static object Choice(bool marketing) => new
    {
        consentId = ConsentId.ToString(),
        marketing,
        noticeVersion = "2026-12-31",
        schemaVersion = 1,
        source = "banner",
    };

    [Fact]
    public async Task Post_WithoutSignIn_Answers204AndStoresTheChoice()
    {
        await using var app = await ConsentApp.StartAsync();
        var before = DateTime.UtcNow;

        var response = await app.SendAsync(HttpMethod.Post, "/api/consent", null, JsonContent.Create(Choice(marketing: true)));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = Assert.Single(await app.RowsAsync());
        Assert.Equal(ConsentId, row.ConsentId);
        Assert.True(row.Marketing);
        Assert.Equal("2026-12-31", row.NoticeVersion);
        Assert.Equal("banner", row.Source);
        Assert.Null(row.UserId);
        Assert.InRange(row.DecidedAt, before, DateTime.UtcNow);
    }

    [Fact]
    public async Task History_ShowsAnAdminEveryChoiceNewestFirst()
    {
        await using var app = await ConsentApp.StartAsync();
        await app.SendAsync(HttpMethod.Post, "/api/consent", null, JsonContent.Create(Choice(marketing: true)));
        await app.SendAsync(HttpMethod.Post, "/api/consent", null, JsonContent.Create(Choice(marketing: false)));

        var response = await app.SendAsync(HttpMethod.Get, $"/api/consent/{ConsentId}", "Admin");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.EnumerateArray().ToList();
        Assert.Equal([false, true], rows.Select(r => r.GetProperty("marketing").GetBoolean()));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("SensorAdmin", HttpStatusCode.Forbidden)]
    [InlineData("Default", HttpStatusCode.Forbidden)]
    public async Task History_IsForAdminsOnly(string? roles, HttpStatusCode expected)
    {
        await using var app = await ConsentApp.StartAsync();

        var response = await app.SendAsync(HttpMethod.Get, $"/api/consent/{ConsentId}", roles);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Post_IsLimitedByTheRuleInAppsettings()
    {
        await using var app = await ConsentApp.StartAsync(withAppsettingsRateLimiting: true);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
            statuses.Add((await app.SendAsync(HttpMethod.Post, "/api/consent", null, JsonContent.Create(Choice(marketing: true)))).StatusCode);

        Assert.Equal([.. Enumerable.Repeat(HttpStatusCode.NoContent, 10), HttpStatusCode.TooManyRequests], statuses);
    }

    /// <summary>Signs a request in with the roles in <c>X-Test-Roles</c>.</summary>
    private sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Roles", out var roles))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "u1") };
            claims.AddRange(roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r)));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test")));
        }
    }

    /// <summary>A test server with the endpoints mapped the way Program.cs maps them.</summary>
    private sealed class ConsentApp : IAsyncDisposable
    {
        private readonly string _database = Guid.NewGuid().ToString();
        private IHost _host = default!;
        private HttpClient _client = default!;

        public static async Task<ConsentApp> StartAsync(bool withAppsettingsRateLimiting = false)
        {
            var app = new ConsentApp();
            var appsettings = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false)
                .Build();
            app._host = new HostBuilder()
                .ConfigureWebHost(web => web
                    .UseTestServer()
                    .ConfigureServices(s =>
                    {
                        s.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(app._database));
                        s.AddAppKitConsent<ApplicationDbContext>();
                        s.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
                        s.AddAuthorization(o =>
                        {
                            o.AddPolicy("Admin", p => p.RequireRole("Admin"));
                            o.AddPolicy("SensorAdmin", p => p.RequireRole("SensorAdmin"));
                        });
                        s.AddRouting();
                        s.AddProblemDetails();
                        if (withAppsettingsRateLimiting)
                            s.AddAppKitRateLimiting(appsettings.GetSection("RateLimiting"));
                    })
                    .Configure(web =>
                    {
                        web.Use((http, next) =>
                        {
                            http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");
                            return next(http);
                        });
                        web.UseRouting();
                        web.UseAuthentication();
                        web.UseAuthorization();
                        if (withAppsettingsRateLimiting)
                            web.UseAppKitRateLimiting();
                        web.UseEndpoints(e => e.MapAppKitConsent<ApplicationDbContext>(ConsentEndpoint.Prefix, ConsentEndpoint.Configure));
                    }))
                .Build();
            await app._host.StartAsync(Ct);
            app._client = app._host.GetTestClient();
            return app;
        }

        public async Task<List<ConsentRecord>> RowsAsync()
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<ConsentRecord>().AsNoTracking().ToListAsync(Ct);
        }

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? roles, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            if (roles != null) request.Headers.Add("X-Test-Roles", roles);
            return _client.SendAsync(request, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }
}
