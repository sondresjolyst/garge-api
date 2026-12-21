using garge_api.Models;
using garge_api.Models.Sensor;
using garge_api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using SjolystInnovation.AppKit.Auth;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Deletes an account on Postgres, inside the serializable deletion transaction with the device row locks taken for
/// real. Set GARGE_TEST_POSTGRES to a connection string to run it. The test migrates a database of its own and drops it.
/// </summary>
public class AccountShareRemovalPostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Erasing_locks_the_account_devices_until_the_transaction_ends()
    {
        // A claim on one of these devices locks the same rows, so it waits for the deletion.
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_shares_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync(Ct);
        try
        {
            AccountShareSeed.Seed(db);
            // Sensors without a gateway have an empty ParentName, and user-1 only has a share of v's sensor 3.
            db.Sensors.AddRange(
                new Sensor { Id = 4, Name = "loose_4", Type = "voltage", Role = "sensor", RegistrationCode = "rc4", DefaultName = "Battery", ParentName = "" },
                new Sensor { Id = 5, Name = "loose_5", Type = "voltage", Role = "sensor", RegistrationCode = "rc5", DefaultName = "Battery", ParentName = "" });
            db.UserSensors.AddRange(
                new UserSensor { UserId = "user-1", SensorId = 4, IsOwner = true },
                new UserSensor { UserId = "x", SensorId = 5, IsOwner = true },
                new UserSensor { UserId = "user-1", SensorId = 3, IsOwner = false });
            db.SensorOwnershipPeriods.Add(new SensorOwnershipPeriod { UserId = "user-1", SensorId = 3, StartedAt = AccountShareSeed.Start, FromShare = true });
            await db.SaveChangesAsync(Ct);
            var user = await db.Users.SingleAsync(u => u.Id == "user-1", Ct);

            await using (var tx = await db.Database.BeginTransactionAsync(Ct))
            {
                await new AccountShareRemoval(db, Mock.Of<IDeviceOwnershipService>(), Mock.Of<ISecurityModeService>(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<AccountShareRemoval>.Instance).EraseAsync(user, Ct);

                await using var other = new NpgsqlConnection(connection);
                await other.OpenAsync(Ct);
                Assert.True(await IsLockedAsync(other, "Sensors", 1));
                Assert.True(await IsLockedAsync(other, "Sensors", 2));
                Assert.True(await IsLockedAsync(other, "Switches", 11));
                Assert.True(await IsLockedAsync(other, "Switches", 13));
                // user-1's share period of sensor 3 is anonymized later in the deletion, which locks its device too.
                Assert.True(await IsLockedAsync(other, "Sensors", 3));
                Assert.False(await IsLockedAsync(other, "Sensors", 5));
            }
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
        }
    }

    private static async Task<bool> IsLockedAsync(NpgsqlConnection connection, string table, int id)
    {
        await using var command = new NpgsqlCommand($"SELECT 1 FROM \"{table}\" WHERE \"Id\" = @id FOR NO KEY UPDATE NOWAIT", connection);
        command.Parameters.AddWithValue("id", id);
        try
        {
            await command.ExecuteScalarAsync(Ct);
            return false;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return true;
        }
    }

    [Fact]
    public async Task Deleting_the_last_owner_removes_the_shares_it_gave_and_keeps_devices_others_own()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_shares_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(connection));
        services.AddIdentityCore<User>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddAppKitAccounts<User, ApplicationDbContext>();
        services.AddScoped<IAnonymizationService, AnonymizationService>();
        var ownership = new Mock<IDeviceOwnershipService>();
        services.AddSingleton(ownership.Object);
        var security = new Mock<ISecurityModeService>();
        services.AddSingleton(security.Object);
        // The registrations Program.cs makes, in its order.
        services.AddScoped<IAutomationRuleReconciler, AutomationRuleReconciler>();
        services.AddScoped<AccountRuleReconcile>();
        services.AddScoped<AccountShareRemoval>();
        services.AddScoped<IAccountDataEraser<User>>(sp => sp.GetRequiredService<AccountRuleReconcile>());
        services.AddScoped<IAccountDataEraser<User>>(sp => sp.GetRequiredService<AccountShareRemoval>());
        services.AddScoped<IAccountDataEraser<User>, AccountDataEraser>();
        services.AddScoped<IAccountDeletedHandler<User>>(sp => sp.GetRequiredService<AccountShareRemoval>());
        services.AddScoped<IAccountDeletedHandler<User>>(sp => sp.GetRequiredService<AccountRuleReconcile>());
        using var provider = services.BuildServiceProvider();

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync(Ct);
            AccountShareSeed.Seed(db);
            await db.SaveChangesAsync(Ct);
        }

        try
        {
            using (var scope = provider.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                var user = await users.FindByIdAsync("user-1");
                await scope.ServiceProvider.GetRequiredService<IAccountDeleter<User>>().DeleteAsync(user!, Ct);
            }

            using var check = provider.CreateScope();
            var db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.True((await db.Users.SingleAsync(u => u.Id == "user-1", Ct)).IsDeleted);
            Assert.Equal(new[] { "s2:co", "s2:w", "s3:v", "s3:x", "w11:co", "w11:w", "w12:w" }, await AccountShareSeed.MembersAsync(db, Ct));

            // The sharee of the last owner's sensor and sockets loses its share periods and personal rows.
            Assert.False(await AccountShareSeed.SensorPeriodOpenAsync(db, "v", 1, Ct));
            Assert.False(await AccountShareSeed.SwitchPeriodOpenAsync(db, "v", 10, Ct));
            Assert.False(await AccountShareSeed.SwitchPeriodOpenAsync(db, "v", 13, Ct));
            Assert.False(await db.UserSensorCustomNames.AnyAsync(x => x.UserId == "v", Ct));
            Assert.False(await db.UserSensorSecurities.AnyAsync(x => x.UserId == "v", Ct));
            Assert.False(await db.UserSensorVoltageThresholds.AnyAsync(x => x.UserId == "v", Ct));
            Assert.False(await db.SensorActivities.AnyAsync(x => x.UserId == "v", Ct));
            Assert.False(await db.UserSwitchCustomNames.AnyAsync(x => x.UserId == "v", Ct));

            // Shares of devices someone else owns stay, and so do the sharee's own device and its share.
            Assert.True(await AccountShareSeed.SensorPeriodOpenAsync(db, "w", 2, Ct));
            Assert.True(await AccountShareSeed.SwitchPeriodOpenAsync(db, "w", 11, Ct));
            Assert.True(await AccountShareSeed.SwitchPeriodOpenAsync(db, "w", 12, Ct));
            Assert.True(await AccountShareSeed.SensorPeriodOpenAsync(db, "v", 3, Ct));
            Assert.True(await AccountShareSeed.SensorPeriodOpenAsync(db, "x", 3, Ct));

            security.Verify(s => s.RecomputeDeviceAsync("gw", It.IsAny<CancellationToken>()), Times.Once);
            security.Verify(s => s.RecomputeDeviceAsync("gw2", It.IsAny<CancellationToken>()), Times.Once);
            security.Verify(s => s.RecomputeDeviceAsync("gw3", It.IsAny<CancellationToken>()), Times.Never);
            ownership.Verify(o => o.InvalidateSwitch(13), Times.AtLeastOnce);
        }
        finally
        {
            using var cleanup = provider.CreateScope();
            await cleanup.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureDeletedAsync(Ct);
        }
    }
}
