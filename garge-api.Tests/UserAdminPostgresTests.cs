using System.Net.Http.Json;
using garge_api.Constants;
using garge_api.Controllers;
using garge_api.Dtos.User;
using garge_api.Models;
using garge_api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using SjolystInnovation.AppKit.Auth;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Invites a user through the AppKit.Auth user admin endpoints with garge's options, on a migrated Postgres database. Set
/// GARGE_TEST_POSTGRES to a connection string to run it. The test migrates a database of its own and drops it.
/// </summary>
public class UserAdminPostgresTests : ControllerTestBase
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class NoEmails : IAuthEmails<User>
    {
        public Task SendPasswordResetAsync(User user, string code, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendInviteAsync(User user, string code, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static ApplicationDbContext NewDb(string connection) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);

    [Fact]
    public async Task InvitedUser_ReadsTheirProfile()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_admin_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using (var db = NewDb(connection))
        {
            await db.Database.MigrateAsync(Ct);
            db.Roles.Add(new IdentityRole(RoleNames.Default) { NormalizedName = RoleNames.Default.ToUpperInvariant() });
            db.Roles.Add(new IdentityRole(RoleNames.Admin) { NormalizedName = RoleNames.Admin.ToUpperInvariant() });
            await db.SaveChangesAsync(Ct);
        }

        using var host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(s =>
                {
                    s.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(connection));
                    s.AddAppKitIdentity<User, ApplicationDbContext>();
                    s.Configure<AppKitAuthOptions>(o => o.Key = TestJwtKey);
                    s.AddAppKitAccounts<User, ApplicationDbContext>(o => o.AdminRole = RoleNames.Admin);
                    s.AddSingleton(Mock.Of<IAnonymizationService>());
                    s.AddSingleton(Mock.Of<IDeviceOwnershipService>());
                    s.AddScoped<IAccountDataEraser<User>, AccountDataEraser>();
                    s.AddSingleton<IAuthEmails<User>>(new NoEmails());
                    // The admin check is AppKit's. This test is about the user the invite creates.
                    s.AddAuthorization(o => o.AddPolicy("Admin", p => p.RequireAssertion(_ => true)));
                    s.AddRouting();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(e => e.MapAppKitUserAdmin<User, ApplicationDbContext>(configure: UserAdmin.Configure));
                }))
            .Build();
        try
        {
            await host.StartAsync(Ct);

            var response = await host.GetTestClient().PostAsJsonAsync("/api/users/invite",
                new { email = "ada@example.com", firstName = "Ada", lastName = "Lovelace", role = RoleNames.Default }, Ct);
            Assert.True(response.IsSuccessStatusCode, $"Invite answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");

            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var userId = (await db.Users.SingleAsync(u => u.NormalizedEmail == "ADA@EXAMPLE.COM", Ct)).Id;
            var controller = new UserController(db, scope.ServiceProvider.GetRequiredService<UserManager<User>>(), RealMapper,
                NullLogger<UserController>.Instance, new PermissionService(db)) { ControllerContext = MakeControllerContext(userId) };

            var profile = Assert.IsType<UserProfileDto>(Assert.IsType<OkObjectResult>(await controller.GetUserProfile(userId)).Value);

            Assert.Equal((userId, "Ada", "Lovelace", "ada@example.com"), (profile.Id, profile.FirstName, profile.LastName, profile.Email));
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
            await using var db = NewDb(connection);
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
