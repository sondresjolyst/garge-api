using garge_api.Models;
using garge_api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.Consent;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Deleting an account through AppKit's account deleter, on a migrated Postgres database, keeps the account's cookie
/// choices in the consent log without the link to the account. Set GARGE_TEST_POSTGRES to a connection string to run it.
/// </summary>
public class ConsentErasurePostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static User MakeUser(string id) => new()
    {
        Id = id, UserName = id, NormalizedUserName = id.ToUpperInvariant(), Email = $"{id}@test.com",
        NormalizedEmail = $"{id}@TEST.COM", FirstName = "Test", LastName = "User", SecurityStamp = Guid.NewGuid().ToString(),
    };

    private static ConsentRecord Choice(string? userId, bool marketing) => new()
    {
        ConsentId = Guid.NewGuid(),
        Marketing = marketing,
        NoticeVersion = "2026-12-31",
        SchemaVersion = 1,
        DecidedAt = DateTime.UtcNow,
        UserId = userId,
        Source = ConsentSources.Banner,
    };

    [Fact]
    public async Task DeletingAnAccount_KeepsItsChoicesWithoutTheUserId_AndLeavesOtherAccountsLinked()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_consent_" + Guid.NewGuid().ToString("N") }.ConnectionString;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(connection));
        services.AddIdentityCore<User>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddAppKitAccounts<User, ApplicationDbContext>();
        services.AddSingleton(Mock.Of<IAnonymizationService>());
        services.AddSingleton(Mock.Of<IDeviceOwnershipService>());
        services.AddScoped<IAccountDataEraser<User>, AccountDataEraser>();
        await using var provider = services.BuildServiceProvider();

        try
        {
            using (var seed = provider.CreateScope())
            {
                var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Database.MigrateAsync(Ct);
                db.Users.AddRange(MakeUser("leaving"), MakeUser("staying"));
                db.Set<ConsentRecord>().AddRange(Choice("leaving", true), Choice("leaving", false), Choice("staying", true), Choice(null, true));
                await db.SaveChangesAsync(Ct);
            }

            using (var scope = provider.CreateScope())
            {
                var user = await scope.ServiceProvider.GetRequiredService<UserManager<User>>().FindByIdAsync("leaving");
                await scope.ServiceProvider.GetRequiredService<IAccountDeleter<User>>().DeleteAsync(user!, Ct);
            }

            using var check = provider.CreateScope();
            var after = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.True((await after.Users.SingleAsync(u => u.Id == "leaving", Ct)).IsDeleted);
            var rows = await after.Set<ConsentRecord>().AsNoTracking().OrderBy(r => r.Id).ToListAsync(Ct);
            Assert.Equal([null, null, "staying", null], rows.Select(r => r.UserId));
            Assert.Equal([true, false, true, true], rows.Select(r => r.Marketing));
        }
        finally
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
