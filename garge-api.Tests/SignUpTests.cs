using garge_api.Constants;
using garge_api.Models;
using garge_api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.SiteSettings;
using Xunit;

namespace garge_api.Tests;

/// <summary>Garge's parts of the AppKit.Auth sign-up: the options, the profile row and the terms version.</summary>
public class SignUpTests : ControllerTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppKitRegistrationOptions<User> Options()
    {
        var o = new AppKitRegistrationOptions<User>();
        SignUp.Configure(o);
        return o;
    }

    [Fact]
    public void Options_GiveTheDefaultRole_AndKeepGargesRules()
    {
        var o = Options();

        Assert.Equal(RoleNames.Default, o.Role);
        Assert.Equal(16, o.MinimumAge);
        Assert.Equal("terms", o.TermsDocument);
        Assert.True(o.RequireNames);
        Assert.True(o.RequireUserName);
        Assert.Equal(3, o.MinUserNameLength);
        Assert.Equal(64, o.MaxUserNameLength);
        Assert.True(o.RecordTruncatedIp);
        Assert.False(o.RunCleanupInBackground);
        Assert.Equal(TimeSpan.FromDays(30), o.UnverifiedLifetime);
    }

    [Fact]
    public void NewUser_TakesTheEmailAndNames()
    {
        var user = Options().NewUser!(new AppKitRegistration("ada@example.com", "ada", "Ada", "Lovelace", "en"));

        Assert.Equal(("ada@example.com", "Ada", "Lovelace"), (user.Email, user.FirstName, user.LastName));
    }

    [Fact]
    public async Task Profile_IsAddedWithTheDefaults_AndLeftForTheSignUpToSave()
    {
        using var db = CreateDbContext();
        var user = new User { Id = "new-user", FirstName = "Ada", LastName = "Lovelace" };

        await new SignUpProfile(db).OnRegisteringAsync(user, new AppKitRegistration("ada@example.com", "ada", "Ada", "Lovelace", null), Ct);

        var entry = Assert.Single(db.ChangeTracker.Entries<UserProfile>());
        Assert.Equal(EntityState.Added, entry.State);
        var profile = entry.Entity;
        Assert.Equal("new-user", profile.Id);
        Assert.Same(user, profile.User);
        Assert.Equal(("NO2", false, true, 4),
            (profile.PriceZone, profile.PushNotificationsEnabled, profile.EmailNotificationsEnabled, profile.OfflineAlertThresholdHours));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("nb")]
    [InlineData(null)]
    public async Task VersionSource_GivesTheEnglishTermsVersion_ForEveryLocale(string? locale)
    {
        using var db = CreateDbContext();
        var updated = new DateTime(2026, 10, 19, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234560);
        db.LegalPages.Add(new LegalPage { Key = "terms", Locale = "en", Title = "Terms of Service", BodyMarkdown = "x", UpdatedAt = updated });
        db.LegalPages.Add(new LegalPage { Key = "privacy", Locale = "en", Title = "Privacy Policy", BodyMarkdown = "x", UpdatedAt = updated.AddDays(1) });
        await db.SaveChangesAsync(Ct);

        var version = await new LegalVersionSource(db).GetCurrentVersionAsync("terms", locale, Ct);

        Assert.Equal("2026-10-19T12:34:56.123456Z", version);
    }

    [Fact]
    public async Task VersionSource_GivesNull_WithNoTermsPage()
    {
        using var db = CreateDbContext();

        Assert.Null(await new LegalVersionSource(db).GetCurrentVersionAsync("terms", "en", Ct));
    }

    [Fact]
    public void Services_HoldTheProfileHandler_AndTheVersionSource()
    {
        var services = new ServiceCollection().AddGargeSignUp();

        Assert.Contains(services, d => d.ServiceType == typeof(IRegistrationHandler<User>) && d.ImplementationType == typeof(SignUpProfile));
        Assert.Contains(services, d => d.ServiceType == typeof(IConsentVersionSource) && d.ImplementationType == typeof(LegalVersionSource));
    }

    [Fact]
    public void Routes_AreMappedUnderApiAuth()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddGargeSignUp();
        using var app = builder.Build();

        app.MapGargeSignUp();

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(r => r.RoutePattern.RawText).Order();
        Assert.Equal(["/api/auth/accept-terms", "/api/auth/register", "/api/auth/resend-verification", "/api/auth/verify-email"], routes);
    }
}
