using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using garge_api.Controllers;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// The marketing tool IDs: the public config garge-app reads before it shows the consent banner, and
/// the admin endpoints that set them.
/// </summary>
public class MarketingControllerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppSettings WithIds() => new()
    {
        MetaPixelId = "1234567890",
        TikTokPixelId = "C4A1B2C3D4E5F6G7H8I9",
        GoogleAnalyticsId = "G-ABC123XYZ",
    };

    [Fact]
    public async Task Config_IsOpen_AndHasExactlyTheThreeIds()
    {
        await using var app = await MarketingApp.StartAsync(WithIds());

        var response = await app.SendAsync(HttpMethod.Get, "/api/marketing/config", roles: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(["metaPixelId", "tikTokPixelId", "googleAnalyticsId"], json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("1234567890", json.GetProperty("metaPixelId").GetString());
        Assert.Equal("C4A1B2C3D4E5F6G7H8I9", json.GetProperty("tikTokPixelId").GetString());
        Assert.Equal("G-ABC123XYZ", json.GetProperty("googleAnalyticsId").GetString());
    }

    [Fact]
    public async Task Config_WithNoToolSet_IsAllNull()
    {
        await using var app = await MarketingApp.StartAsync(new AppSettings());

        var json = JsonDocument.Parse(await (await app.SendAsync(HttpMethod.Get, "/api/marketing/config", roles: null)).Content.ReadAsStringAsync(Ct)).RootElement;

        Assert.All(json.EnumerateObject(), p => Assert.Equal(JsonValueKind.Null, p.Value.ValueKind));
    }

    [Theory]
    [InlineData("GET", null, HttpStatusCode.Unauthorized)]
    [InlineData("PUT", null, HttpStatusCode.Unauthorized)]
    [InlineData("GET", "SensorAdmin", HttpStatusCode.Forbidden)]
    [InlineData("PUT", "Default", HttpStatusCode.Forbidden)]
    public async Task Admin_NeedsTheAdminPolicy(string method, string? roles, HttpStatusCode expected)
    {
        await using var app = await MarketingApp.StartAsync(new AppSettings());

        var response = await app.SendAsync(new HttpMethod(method), "/api/admin/marketing", roles,
            method == "PUT" ? JsonContent.Create(new { metaPixelId = "1234567890" }) : null);

        Assert.Equal(expected, response.StatusCode);
        Assert.Null((await app.RowAsync()).MetaPixelId);
    }

    [Fact]
    public async Task Put_StoresTrimmedIds_AndTheAdminAndPublicReadsShowThem()
    {
        await using var app = await MarketingApp.StartAsync(new AppSettings());

        var response = await app.SendAsync(HttpMethod.Put, "/api/admin/marketing", "Admin", JsonContent.Create(new
        {
            metaPixelId = " 1234567890 ",
            tikTokPixelId = "C4A1B2C3D4E5F6G7H8I9\n",
            googleAnalyticsId = "\tG-ABC123XYZ",
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await app.RowAsync();
        Assert.Equal("1234567890", row.MetaPixelId);
        Assert.Equal("C4A1B2C3D4E5F6G7H8I9", row.TikTokPixelId);
        Assert.Equal("G-ABC123XYZ", row.GoogleAnalyticsId);
        app.Cache.Verify(c => c.Invalidate(), Times.Once);

        foreach (var (path, roles) in new[] { ("/api/admin/marketing", "Admin"), ("/api/marketing/config", (string?)null) })
        {
            var json = JsonDocument.Parse(await (await app.SendAsync(HttpMethod.Get, path, roles)).Content.ReadAsStringAsync(Ct)).RootElement;
            Assert.Equal("1234567890", json.GetProperty("metaPixelId").GetString());
            Assert.Equal("C4A1B2C3D4E5F6G7H8I9", json.GetProperty("tikTokPixelId").GetString());
            Assert.Equal("G-ABC123XYZ", json.GetProperty("googleAnalyticsId").GetString());
        }
    }

    [Fact]
    public async Task Put_EmptyOrMissingIds_TurnTheToolsOff()
    {
        await using var app = await MarketingApp.StartAsync(WithIds());

        var response = await app.SendAsync(HttpMethod.Put, "/api/admin/marketing", "Admin",
            JsonContent.Create(new { metaPixelId = "", tikTokPixelId = "   " }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await app.RowAsync();
        Assert.Null(row.MetaPixelId);
        Assert.Null(row.TikTokPixelId);
        Assert.Null(row.GoogleAnalyticsId);
    }

    [Theory]
    [InlineData("metaPixelId", "12345")]
    [InlineData("metaPixelId", "12345678901234567890")]
    [InlineData("tikTokPixelId", "ABCDEFGHIJ")]
    [InlineData("tikTokPixelId", "ABCDEFGHIJ0123456789ABCDEFGHIJ01")]
    [InlineData("googleAnalyticsId", "G-AB12")]
    [InlineData("googleAnalyticsId", "G-ABCDEFGHIJ0123456789")]
    public async Task Put_AcceptsEachFormatAtItsLimits(string field, string id)
    {
        await using var app = await MarketingApp.StartAsync(new AppSettings());

        var response = await app.SendAsync(HttpMethod.Put, "/api/admin/marketing", "Admin",
            JsonContent.Create(new Dictionary<string, string> { [field] = id }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("metaPixelId", "MetaPixelId", "1234")]
    [InlineData("metaPixelId", "MetaPixelId", "123456789012345678901")]
    [InlineData("metaPixelId", "MetaPixelId", "12345abc")]
    [InlineData("metaPixelId", "MetaPixelId", "fbq('init','123456')")]
    [InlineData("tikTokPixelId", "TikTokPixelId", "ABCDEFGHI")]
    [InlineData("tikTokPixelId", "TikTokPixelId", "abcdefghij0123")]
    [InlineData("tikTokPixelId", "TikTokPixelId", "ABCDEFGHIJ0123456789ABCDEFGHIJ012")]
    [InlineData("tikTokPixelId", "TikTokPixelId", "ABCDE-FGHIJ")]
    [InlineData("googleAnalyticsId", "GoogleAnalyticsId", "UA-12345678-1")]
    [InlineData("googleAnalyticsId", "GoogleAnalyticsId", "G-ABC")]
    [InlineData("googleAnalyticsId", "GoogleAnalyticsId", "g-abc123xyz")]
    [InlineData("googleAnalyticsId", "GoogleAnalyticsId", "G-ABCDEFGHIJ0123456789A")]
    [InlineData("googleAnalyticsId", "GoogleAnalyticsId", "G-ABC123\"><script>")]
    public async Task Put_AnInvalidId_Answers400AndStoresNothing(string field, string errorKey, string id)
    {
        await using var app = await MarketingApp.StartAsync(WithIds());
        var body = new Dictionary<string, string>
        {
            ["metaPixelId"] = "999999",
            ["tikTokPixelId"] = "ZZZZZZZZZZ",
            ["googleAnalyticsId"] = "G-ZZZZ",
            [field] = id,
        };

        var response = await app.SendAsync(HttpMethod.Put, "/api/admin/marketing", "Admin", JsonContent.Create(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal([errorKey], problem.GetProperty("errors").EnumerateObject().Select(p => p.Name).ToArray());
        var row = await app.RowAsync();
        Assert.Equal("1234567890", row.MetaPixelId);
        Assert.Equal("C4A1B2C3D4E5F6G7H8I9", row.TikTokPixelId);
        Assert.Equal("G-ABC123XYZ", row.GoogleAnalyticsId);
        app.Cache.Verify(c => c.Invalidate(), Times.Never);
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

    /// <summary>A test server with garge's controllers, Mapster profile and admin policy, as Program.cs sets them up.</summary>
    private sealed class MarketingApp : IAsyncDisposable
    {
        private readonly string _database = Guid.NewGuid().ToString();
        private IHost _host = default!;
        private HttpClient _client = default!;
        public Mock<IAppSettingsCache> Cache { get; } = new();

        public static async Task<MarketingApp> StartAsync(AppSettings seed)
        {
            var app = new MarketingApp();
            var mapster = new TypeAdapterConfig();
            new MappingProfile().Register(mapster);
            app._host = new HostBuilder()
                .ConfigureWebHost(web => web
                    .UseTestServer()
                    .ConfigureServices(s =>
                    {
                        s.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(app._database));
                        s.AddSingleton(mapster);
                        s.AddScoped<IMapper, ServiceMapper>();
                        s.AddSingleton(app.Cache.Object);
                        s.AddControllers().AddApplicationPart(typeof(MarketingController).Assembly);
                        s.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
                        s.AddAuthorization(o =>
                        {
                            o.AddPolicy("Admin", p => p.RequireRole("Admin"));
                            o.AddPolicy("SensorAdmin", p => p.RequireRole("SensorAdmin"));
                        });
                    })
                    .Configure(web =>
                    {
                        web.UseRouting();
                        web.UseAuthentication();
                        web.UseAuthorization();
                        web.UseEndpoints(e => e.MapControllers());
                    }))
                .Build();
            await app._host.StartAsync(Ct);
            using (var scope = app._host.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.AppSettings.Add(seed);
                await db.SaveChangesAsync(Ct);
            }
            app._client = app._host.GetTestClient();
            return app;
        }

        public async Task<AppSettings> RowAsync()
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AppSettings.AsNoTracking().SingleAsync(Ct);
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
