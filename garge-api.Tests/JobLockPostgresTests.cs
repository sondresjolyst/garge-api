using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Sensor;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the background jobs on Postgres while another instance holds their lock, as the old and the new instance do
/// during a deploy. Set GARGE_TEST_POSTGRES to a connection string to run it. Each test migrates a database of its
/// own and drops it afterwards.
/// </summary>
public class JobLockPostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RunAsync(Func<string, ApplicationDbContext, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connectionString = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_joblock_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options);
        await db.Database.MigrateAsync(Ct);
        try
        {
            await test(connectionString, db);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
            await db.DisposeAsync();
        }
    }

    // Another instance holding a job's lock on a session of its own.
    private static async Task<NpgsqlConnection> HoldAsync(string connectionString, long key)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT pg_advisory_lock({key})", connection);
        await command.ExecuteScalarAsync(Ct);
        return connection;
    }

    private static ServiceProvider Services(string connectionString, Action<ServiceCollection> add)
    {
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(connectionString));
        add(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public Task ChargeScheduler_PostsNoChargeWhileAnotherInstanceSweeps() => RunAsync(async (connectionString, db) =>
    {
        db.Users.Add(new User { Id = "user-1", UserName = "user-1", Email = "user-1@example.com", FirstName = "Test", LastName = "User" });
        db.Products.Add(new Product { Id = 1, Name = "Garge Basic", PriceInOre = 29900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true });
        db.Subscriptions.Add(new Subscription
        {
            UserId = "user-1", ProductId = 1, UnitPriceInOre = 29900, VippsAgreementId = "agr_due",
            Status = SubscriptionStatus.Active, NextChargeDate = DateTime.UtcNow.AddDays(3)
        });
        await db.SaveChangesAsync(Ct);

        var vipps = new Mock<IVippsService>();
        await using var provider = Services(connectionString, s =>
        {
            s.AddSingleton(vipps.Object);
            s.AddSingleton(new Mock<ISecurityNotifier>().Object);
        });
        var scheduler = new SubscriptionChargeSchedulerService(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new VippsSettings
            {
                BaseUrl = "https://api.vipps.no", ClientId = "id", ClientSecret = "s", SubscriptionKey = "k", MerchantSerialNumber = "msn-prod"
            }),
            NullLogger<SubscriptionChargeSchedulerService>.Instance);

        await using (await HoldAsync(connectionString, JobLock.ChargeSchedulerKey))
            Assert.False(await scheduler.ScheduleDueChargesAsync(Ct));
        vipps.Verify(v => v.CreateChargeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTime>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);

        Assert.True(await scheduler.ScheduleDueChargesAsync(Ct));
        vipps.Verify(v => v.CreateChargeAsync("agr_due", 29900, It.IsAny<DateTime>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Once);
    });

    [Fact]
    public Task PriceChangeSweep_SendsNothingWhileAnotherInstanceSweeps() => RunAsync(async (connectionString, _) =>
    {
        var prices = new Mock<IPriceChangeService>();
        await using var provider = Services(connectionString, s => s.AddSingleton(prices.Object));
        using var scope = provider.CreateScope();

        await using (await HoldAsync(connectionString, JobLock.PriceChangeSweepKey))
            Assert.False(await PriceChangeSweepService.SweepOnceAsync(scope.ServiceProvider, NullLogger.Instance, Ct));
        prices.Verify(p => p.SweepAsync(It.IsAny<CancellationToken>()), Times.Never);

        Assert.True(await PriceChangeSweepService.SweepOnceAsync(scope.ServiceProvider, NullLogger.Instance, Ct));
        prices.Verify(p => p.SweepAsync(It.IsAny<CancellationToken>()), Times.Once);
    });

    [Fact]
    public Task SensorChecks_SendNoAlarmWhileAnotherInstanceChecks() => RunAsync(async (connectionString, _) =>
    {
        var alerts = new Mock<ISecurityAlertService>();
        await using var provider = Services(connectionString, s =>
        {
            s.AddSingleton(alerts.Object);
            s.AddSingleton(new Mock<IWebPushService>().Object);
        });
        var service = new SensorOfflineCheckService(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<SensorOfflineCheckService>.Instance);

        await using (await HoldAsync(connectionString, JobLock.SensorChecksKey))
            Assert.False(await service.RunTickAsync(1, Ct));
        alerts.Verify(a => a.RunAsync(It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);

        Assert.True(await service.RunTickAsync(1, Ct));
        alerts.Verify(a => a.RunAsync(It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
    });

    [Fact]
    public Task BatteryHealth_WaitsWhileAnotherInstanceAnalyzesTheSensor() => RunAsync(async (connectionString, db) =>
    {
        db.Sensors.Add(new Sensor
        {
            Id = 1, Name = "gw_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1",
            DefaultName = "Battery", ParentName = "gw", HasBeenClaimed = true,
        });
        await db.SaveChangesAsync(Ct);

        var analyzerName = "battery-" + Guid.NewGuid().ToString("N");
        var analyzerConnection = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = analyzerName }.ConnectionString;
        await using var provider = Services(analyzerConnection, s => s.AddSingleton(TimeProvider.System));
        var analyzer = new BatteryHealthAnalyzerService(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BatteryHealthAnalyzerService>.Instance, TimeProvider.System);

        await using var holder = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options);
        await using var held = await holder.Database.BeginTransactionAsync(Ct);
        await JobLock.LockForTransactionAsync(holder, JobLock.BatteryHealthClass, 1, Ct);

        var run = analyzer.AnalyzeSensorAsync(1, Ct);
        await WaitForLockWaitAsync(db, analyzerName, run);

        await held.CommitAsync(Ct);
        await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    });

    [Fact]
    public Task ElectricityPrices_StartupFetchStoresEachPriceOnceWhenTwoInstancesStart() => RunAsync(async (connectionString, db) =>
    {
        var fetcherName = "prices-" + Guid.NewGuid().ToString("N");
        var fetcherConnection = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = fetcherName }.ConnectionString;
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        // One insert for each instance: today's prices, with tomorrow's not published.
        var handler = new NordPoolHandler { Published = d => d <= DateTime.UtcNow.Date };

        await using var first = Services(fetcherConnection, _ => { });
        await using var second = Services(fetcherConnection, _ => { });
        ElectricityPriceFetchService Instance(ServiceProvider provider) => new(provider.GetRequiredService<IServiceScopeFactory>(),
            handler.Clients(), logger, NullLoggerFactory.Instance);

        // Holds back every insert, so both instances reach the insert before either one stores its rows.
        await using var tableHolder = new NpgsqlConnection(connectionString);
        await tableHolder.OpenAsync(Ct);
        await using var held = await tableHolder.BeginTransactionAsync(Ct);
        await using (var lockTable = new NpgsqlCommand("LOCK TABLE \"StoredElectricityPrices\" IN SHARE MODE", tableHolder, held))
            await lockTable.ExecuteNonQueryAsync(Ct);

        var runs = new[] { Instance(first).FetchHourlyOnStartupAsync(Ct), Instance(second).FetchHourlyOnStartupAsync(Ct) };
        await WaitUntilEachFetchIsDoneOrWaitsAsync(db, fetcherName, runs);

        await held.CommitAsync(Ct);
        var ran = await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(logger.Errors.IsEmpty, string.Join(Environment.NewLine, logger.Errors));
        Assert.Single(ran, r => r);
        Assert.Equal(NordPoolHandler.HoursPerDay * 5, await db.StoredElectricityPrices.CountAsync(Ct));
    });

    [Fact]
    public Task ElectricityPrices_DailyRefreshFetchesNothingWhileAnotherInstanceFetches() => RunAsync(async (connectionString, db) =>
    {
        var handler = new NordPoolHandler();
        await using var provider = Services(connectionString, _ => { });
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(), handler.Clients(),
            NullLogger<ElectricityPriceFetchService>.Instance, NullLoggerFactory.Instance);
        var averages = service.AveragesRefresh();

        await using (await HoldAsync(connectionString, JobLock.ElectricityPriceFetchKey))
        await using (await HoldAsync(connectionString, JobLock.ElectricityAveragesFetchKey))
        {
            Assert.False(await service.FetchHourlyOnStartupAsync(Ct));
            Assert.False(await service.FetchAveragesOnStartupAsync(Ct));
            Assert.False(await service.FetchHourlyRefreshAsync(Ct));
            Assert.False(await averages(Ct));
        }
        Assert.Equal(0, await db.StoredElectricityPrices.CountAsync(Ct));

        Assert.True(await service.FetchHourlyRefreshAsync(Ct));
        Assert.True(await averages(Ct));
        Assert.Equal(NordPoolHandler.HoursPerDay * 5 * 2, await db.StoredElectricityPrices.CountAsync(p => p.Resolution == "HOURLY", Ct));
        Assert.True(await db.StoredElectricityPrices.AnyAsync(p => p.Resolution == "DAILY", Ct));
        Assert.True(await db.StoredElectricityPrices.AnyAsync(p => p.Resolution == "MONTHLY", Ct));
    });

    [Fact]
    public Task ElectricityPrices_HourlyPricesAndAveragesLockApart() => RunAsync(async (connectionString, db) =>
    {
        var handler = new NordPoolHandler();
        await using var provider = Services(connectionString, _ => { });
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(), handler.Clients(),
            NullLogger<ElectricityPriceFetchService>.Instance, NullLoggerFactory.Instance);

        await using (await HoldAsync(connectionString, JobLock.ElectricityPriceFetchKey))
        {
            Assert.True(await service.FetchAveragesOnStartupAsync(Ct));
            Assert.True(await service.AveragesRefresh()(Ct));
        }
        await using (await HoldAsync(connectionString, JobLock.ElectricityAveragesFetchKey))
        {
            Assert.True(await service.FetchHourlyOnStartupAsync(Ct));
            Assert.True(await service.FetchHourlyRefreshAsync(Ct));
        }
    });

    [Fact]
    public Task ElectricityPrices_StartupFetchRunsOnceAnotherInstanceReleasesTheLock() => RunAsync(async (connectionString, db) =>
    {
        var handler = new NordPoolHandler();
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        await using var provider = Services(connectionString, _ => { });
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(), handler.Clients(),
            logger, NullLoggerFactory.Instance) { RetryDelay = TimeSpan.FromMilliseconds(10) };

        var holder = await HoldAsync(connectionString, JobLock.ElectricityPriceFetchKey);
        await service.StartAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!logger.Infos.Any(i => i.Contains("startup hourly fetch skipped")))
        {
            Assert.True(DateTime.UtcNow < deadline, "The startup fetch never tried the lock.");
            await Task.Delay(20, Ct);
        }
        Assert.Equal(0, handler.HourlyRequests);
        await holder.DisposeAsync();

        while (await db.StoredElectricityPrices.CountAsync(p => p.Resolution == "HOURLY", Ct) < NordPoolHandler.HoursPerDay * 5 * 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "The startup fetch never ran after the lock was free.");
            await Task.Delay(20, Ct);
        }
        await service.StopAsync(Ct);
        Assert.True(logger.Errors.IsEmpty, string.Join(Environment.NewLine, logger.Errors));
    });

    private static async Task WaitUntilEachFetchIsDoneOrWaitsAsync(ApplicationDbContext db, string applicationName, Task[] runs)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE application_name = {applicationName} AND wait_event_type = 'Lock'")
                .SingleAsync(Ct);
            if (waiting + runs.Count(r => r.IsCompleted) == runs.Length) return;
            await Task.Delay(20, Ct);
        }
        Assert.Fail("The fetches neither finished nor waited to insert.");
    }

    private static async Task WaitForLockWaitAsync(ApplicationDbContext db, string applicationName, Task run)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(run.IsCompleted, "The analysis finished while another instance held the sensor's lock.");
            var waiting = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE application_name = {applicationName} AND wait_event_type = 'Lock'")
                .SingleAsync(Ct);
            if (waiting == 1) return;
            await Task.Delay(20, Ct);
        }
        Assert.Fail("The analysis never waited on the sensor's lock.");
    }
}
