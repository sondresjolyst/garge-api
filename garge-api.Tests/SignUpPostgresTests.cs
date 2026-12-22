using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using garge_api.Constants;
using garge_api.Models;
using garge_api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Npgsql;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.SiteSettings;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Signs up and deletes through the AppKit.Auth endpoints with garge's wiring, on a migrated Postgres database. Set
/// GARGE_TEST_POSTGRES to a connection string to run it. Each test migrates a database of its own and drops it.
/// </summary>
public class SignUpPostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTime TermsSavedAt = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    private const string TermsVersion = "2026-11-01T08:00:00.000000Z";

    private sealed class NoEmails : IRegistrationEmails<User>
    {
        public int Reminders;
        public Task SendVerificationAsync(User user, string code, string? locale, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendAlreadyRegisteredAsync(User user, string? locale, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendRemovalReminderAsync(User user, string code, DateTime removalAt, string? locale, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Reminders);
            return Task.CompletedTask;
        }
    }

    private sealed class App(IHost host, string connection) : IAsyncDisposable
    {
        public HttpClient Client { get; } = host.GetTestClient();
        public NoEmails Emails => (NoEmails)host.Services.GetRequiredService<IRegistrationEmails<User>>();
        public IServiceProvider Services => host.Services;

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
            await using var db = NewDb(connection);
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static ApplicationDbContext NewDb(string connection) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);

    private static async Task<App> StartAsync(Func<ApplicationDbContext, Task>? seed = null)
    {
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_signup_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using (var db = NewDb(connection))
        {
            await db.Database.MigrateAsync(Ct);
            db.Roles.Add(new IdentityRole(RoleNames.Default) { NormalizedName = RoleNames.Default.ToUpperInvariant() });
            db.LegalPages.Add(new LegalPage { Key = "terms", Locale = "en", Title = "Terms of Service", BodyMarkdown = "x", UpdatedAt = TermsSavedAt });
            await db.SaveChangesAsync(Ct);
            if (seed is not null)
                await seed(db);
        }

        var host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(s =>
                {
                    s.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(connection));
                    s.AddAppKitIdentity<User, ApplicationDbContext>();
                    s.Configure<AppKitAuthOptions>(o => o.Key = "test-secret-key-that-is-long-enough-for-hmacsha256-algorithm!");
                    s.AddAppKitAccounts<User, ApplicationDbContext>(o => o.AdminRole = RoleNames.Admin);
                    s.AddSingleton(Mock.Of<IAnonymizationService>());
                    s.AddSingleton(Mock.Of<IDeviceOwnershipService>());
                    s.AddScoped<IAccountDataEraser<User>, AccountDataEraser>();
                    s.AddAuthorization();
                    s.AddRouting();
                    s.AddGargeSignUp();
                    s.AddSingleton<IRegistrationEmails<User>>(new NoEmails());
                })
                .Configure(app =>
                {
                    app.Use((http, next) =>
                    {
                        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.77");
                        return next(http);
                    });
                    app.UseRouting();
                    app.UseEndpoints(e => e.MapGargeSignUp());
                }))
            .Build();
        await host.StartAsync(Ct);
        return new App(host, connection);
    }

    private static object Body(string email, string termsVersion = TermsVersion) => new
    {
        email,
        password = "Password1!",
        userName = "ada_" + Guid.NewGuid().ToString("N")[..8],
        firstName = "Ada",
        lastName = "Lovelace",
        ageConfirmed = true,
        termsAccepted = true,
        termsVersion,
        locale = "en",
    };

    private static async Task<T> InDbAsync<T>(App app, Func<ApplicationDbContext, Task<T>> read)
    {
        using var scope = app.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    [Fact]
    public async Task Register_GivesTheDefaultRole_AProfile_AndConsentsWithTheShortenedAddress()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        await using var app = await StartAsync();

        var response = await app.Client.PostAsJsonAsync("/api/auth/register", Body("ada@example.com"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var user = await InDbAsync(app, db => db.Users.SingleAsync(u => u.NormalizedEmail == "ADA@EXAMPLE.COM", Ct));
        Assert.Equal(("Ada", "Lovelace", false), (user.FirstName, user.LastName, user.EmailConfirmed));
        using (var scope = app.Services.CreateScope())
            Assert.Equal([RoleNames.Default], await scope.ServiceProvider.GetRequiredService<UserManager<User>>().GetRolesAsync(user));
        var profile = await InDbAsync(app, db => db.UserProfiles.SingleAsync(p => p.Id == user.Id, Ct));
        Assert.Equal(("NO2", false, true, 4),
            (profile.PriceZone, profile.PushNotificationsEnabled, profile.EmailNotificationsEnabled, profile.OfflineAlertThresholdHours));
        var consents = await InDbAsync(app, db => db.AccountConsents.Where(c => c.UserId == user.Id).OrderBy(c => c.Document).ToListAsync(Ct));
        Assert.Equal(new[] { ("age", "16"), ("terms", TermsVersion) }, consents.Select(c => (c.Document, c.Version)));
        Assert.All(consents, c => Assert.Equal(("register", "en", "203.0.113.0"), (c.Source, c.Locale, c.Ip)));
    }

    [Fact]
    public async Task Register_WithAnOlderTermsVersion_IsRefused_AndMakesNoAccount()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        await using var app = await StartAsync();

        var response = await app.Client.PostAsJsonAsync("/api/auth/register", Body("ada@example.com", "2026-10-01T08:00:00.000000Z"), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("termsChanged", body.GetProperty("code").GetString());
        Assert.False(await InDbAsync(app, db => db.Users.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Deleting_ClearsTheConsentAddressAndLocale_AndKeepsTheRows()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        await using var app = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await app.Client.PostAsJsonAsync("/api/auth/register", Body("ada@example.com"), Ct)).StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await users.FindByEmailAsync("ada@example.com");
            await scope.ServiceProvider.GetRequiredService<IAccountDeleter<User>>().DeleteAsync(user!, Ct);
        }

        var consents = await InDbAsync(app, db => db.AccountConsents.ToListAsync(Ct));
        Assert.Equal(2, consents.Count);
        Assert.All(consents, c => Assert.Equal(((string?)null, (string?)null), (c.Ip, c.Locale)));
    }

    [Fact]
    public async Task Startup_RemovesNoUnverifiedAccount_AndSendsNoReminder()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var now = DateTime.UtcNow;
        await using var app = await StartAsync(async db =>
        {
            // Unverified sign-ups past the 30 days, one with an order, and one inside the reminder window.
            foreach (var (id, age) in new[] { ("old-with-order", 40), ("old", 40), ("reminder-due", 20) })
            {
                db.Users.Add(new User
                {
                    Id = id, UserName = id, NormalizedUserName = id.ToUpperInvariant(), Email = $"{id}@example.com",
                    NormalizedEmail = $"{id}@EXAMPLE.COM", FirstName = "F", LastName = "L", SecurityStamp = id, CreatedAt = now.AddDays(-age),
                });
                db.AccountConsents.Add(new AccountConsent { UserId = id, Document = "terms", Version = TermsVersion, AcceptedAt = now.AddDays(-age), Source = "register" });
            }
            db.Orders.Add(new garge_api.Models.Shop.Order { UserId = "old-with-order", VippsOrderId = "garge-order-1", TotalInOre = 9900 });
            await db.SaveChangesAsync(Ct);
        });

        // The cleanup would run its first pass at startup. Give it time to finish if it ran.
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);

        var users = await InDbAsync(app, db => db.Users.Select(u => new { u.Id, u.IsDeleted, u.RemovalReminderSentAt }).OrderBy(u => u.Id).ToListAsync(Ct));
        Assert.Equal(["old", "old-with-order", "reminder-due"], users.Select(u => u.Id));
        Assert.All(users, u => Assert.Equal((false, (DateTime?)null), (u.IsDeleted, u.RemovalReminderSentAt)));
        Assert.Equal(1, await InDbAsync(app, db => db.Orders.CountAsync(Ct)));
        Assert.Equal(0, app.Emails.Reminders);
    }
}
