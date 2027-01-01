using garge_api.Constants;
using garge_api.Models;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the startup seed on Postgres, where instances that start together meet. Set GARGE_TEST_POSTGRES to a
/// connection string to run it. Each test migrates a database of its own and drops it afterwards.
/// </summary>
public class StartupSeedPostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly int PermissionCount = RoleNames.RolePermissions.Sum(p => p.Value.Distinct().Count());

    private static async Task RunAsync(Func<ApplicationDbContext, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_seed_" + Guid.NewGuid().ToString("N") };
        var db = Context(builder.ConnectionString);
        await db.Database.MigrateAsync(Ct);
        try
        {
            await test(db);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
            await db.DisposeAsync();
        }
    }

    private static ApplicationDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options);

    private static ApplicationDbContext ContextOn(ApplicationDbContext db, string? applicationName = null) =>
        Context(new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { ApplicationName = applicationName }.ConnectionString);

    [Fact]
    public Task Run_WaitsWhileAnotherInstanceHoldsTheSeedLock() => RunAsync(async db =>
    {
        await using var holder = ContextOn(db);
        var seederName = "seed-" + Guid.NewGuid().ToString("N");
        await using var seeder = ContextOn(db, seederName);

        await using var held = await holder.Database.BeginTransactionAsync(Ct);
        await holder.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StartupSeed.LockKey})", Ct);

        var seed = StartupSeed.RunAsync(seeder, Ct);
        await WaitForLockWaitAsync(db, seederName, seed);
        Assert.Equal(0, await db.RolePermissions.CountAsync(Ct));

        await held.CommitAsync(Ct);
        await seed.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(PermissionCount, await db.RolePermissions.CountAsync(Ct));
    });

    [Fact]
    public Task Run_InstancesStartingTogetherOnAnEmptyDatabase_AllSucceedAndSeedOnce() => RunAsync(async db =>
    {
        var instances = Enumerable.Range(0, 8).Select(_ => ContextOn(db)).ToList();
        using var start = new Barrier(instances.Count);
        try
        {
            await Task.WhenAll(instances.Select(instance => Task.Run(async () =>
            {
                start.SignalAndWait(Ct);
                await StartupSeed.RunAsync(instance, Ct);
            }, Ct)));
        }
        finally
        {
            foreach (var instance in instances) await instance.DisposeAsync();
        }

        Assert.Equal(PermissionCount, await db.RolePermissions.CountAsync(Ct));
        var triggers = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_trigger WHERE tgname IN ('switchdata_change_trigger', 'sensordata_change_trigger')")
            .SingleAsync(Ct);
        Assert.Equal(2, triggers);
    });

    private static async Task WaitForLockWaitAsync(ApplicationDbContext db, string applicationName, Task seed)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(seed.IsCompleted, "The seed finished while another connection held the seed lock.");
            var waiting = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE application_name = {applicationName} AND wait_event_type = 'Lock'")
                .SingleAsync(Ct);
            if (waiting == 1) return;
            await Task.Delay(20, Ct);
        }
        Assert.Fail("The seed never waited on the seed lock.");
    }
}
