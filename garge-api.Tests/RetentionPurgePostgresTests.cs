using garge_api.Controllers;
using garge_api.Dtos.Sensor;
using garge_api.Helpers;
using garge_api.Hubs;
using garge_api.Models;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using garge_api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the retention purge and the share-period backfill on Postgres, where the anonymizer's nested EXISTS
/// queries and the backfill SQL run for real. Set GARGE_TEST_POSTGRES to a connection string to run it. Each test
/// migrates a database of its own and drops it afterwards.
/// </summary>
public class RetentionPurgePostgresTests : ControllerTestBase
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static readonly DateTime Day0 = new(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ApplicationDbContext Db, DbContextOptions<ApplicationDbContext> Options)> NewDatabaseAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_purge_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options;
        var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync(Ct);
        return (db, options);
    }

    private static void AddUser(ApplicationDbContext db, string id, bool optedOut = false) =>
        db.Users.Add(new User
        {
            Id = id, UserName = id, Email = $"{id}@example.com", FirstName = "Test", LastName = "User",
            DataRetentionOptOutAt = optedOut ? DateTime.UtcNow.AddDays(-300) : null,
        });

    private static Sensor AddSensor(ApplicationDbContext db, int id, string device) =>
        db.Sensors.Add(new Sensor
        {
            Id = id, Name = $"{device}_voltage", Type = "voltage", Role = "sensor", RegistrationCode = $"rc{id}",
            DefaultName = "Battery", ParentName = device, HasBeenClaimed = true,
        }).Entity;

    private static SensorOwnershipPeriod Period(string userId, int sensorId, DateTime start, DateTime? end = null, bool fromShare = false) =>
        new() { UserId = userId, SensorId = sensorId, StartedAt = start, EndedAt = end, FromShare = fromShare };

    private static Task<int> PurgeAsync(ApplicationDbContext db) =>
        SuspendedSensorPurgeService.PurgeExpiredAsync(db, new AnonymizationService(db, NullLogger<AnonymizationService>.Instance),
            Mock.Of<IDeviceOwnershipService>(), new SubscriptionCapacityService(db, new MemoryCache(new MemoryCacheOptions())),
            Mock.Of<IAutomationRuleReconciler>(), Mock.Of<ISecurityModeService>(), NullLogger.Instance,
            SuspendedSensorPurgeService.Retention, Ct);

    private static async Task RunAsync(Func<ApplicationDbContext, DbContextOptions<ApplicationDbContext>, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var (db, options) = await NewDatabaseAsync();
        try
        {
            await test(db, options);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
            await db.DisposeAsync();
        }
    }

    // Owner "u1" has owned sensor 1 since day 0 and opted out. Readings on day 1 and day 3. Then the scenario adds
    // the other user's rows.
    private static async Task SeedOwnerAsync(ApplicationDbContext db, Action<ApplicationDbContext> more)
    {
        AddUser(db, "u1", optedOut: true);
        AddSensor(db, 1, "gw");
        db.UserSensors.Add(new UserSensor { UserId = "u1", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        db.SensorOwnershipPeriods.Add(Period("u1", 1, SensorOwnershipPeriod.FirstOwnerStart));
        db.SensorData.AddRange(
            new SensorData { SensorId = 1, Value = "12.5", Timestamp = Day0.AddDays(1) },
            new SensorData { SensorId = 1, Value = "12.6", Timestamp = Day0.AddDays(3) });
        more(db);
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public Task Purge_ReadingsSeenThroughAShare_AreAnonymized_AndTheSharePeriodGoes() => RunAsync(async (db, _) =>
    {
        await SeedOwnerAsync(db, db =>
        {
            AddUser(db, "viewer");
            AddSensor(db, 2, "gw2");
            db.UserSensors.Add(new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false });
            db.SensorOwnershipPeriods.AddRange(
                Period("viewer", 1, Day0.AddDays(2), fromShare: true),
                Period("viewer", 2, Day0));
        });

        Assert.Equal(1, await PurgeAsync(db));

        Assert.Empty(await db.SensorData.ToListAsync(Ct));
        Assert.Equal(2, await db.AnonymizedReadings.CountAsync(Ct));
        var left = await db.SensorOwnershipPeriods.Select(p => new { p.UserId, p.SensorId }).ToListAsync(Ct);
        Assert.Equal(new[] { ("viewer", 2) }, left.Select(p => (p.UserId, p.SensorId)));
    });

    [Fact]
    public Task Purge_SomeoneWhoOnceOwnedTheSensorAndNowHasAShare_KeepsTheirOwnersPeriodAndItsReadings() => RunAsync(async (db, _) =>
    {
        // "former" owned the sensor from day 0 to day 2, before u1 bought it back, and now has a share.
        await SeedOwnerAsync(db, db =>
        {
            AddUser(db, "former");
            db.UserSensors.Add(new UserSensor { UserId = "former", SensorId = 1, IsOwner = false });
            db.SensorOwnershipPeriods.AddRange(
                Period("former", 1, Day0, Day0.AddDays(2)),
                Period("former", 1, Day0.AddDays(2), fromShare: true));
        });

        await PurgeAsync(db);

        Assert.Equal("12.5", (await db.SensorData.SingleAsync(Ct)).Value);
        var left = await db.SensorOwnershipPeriods.SingleAsync(Ct);
        Assert.Equal(("former", false, Day0.AddDays(2)), (left.UserId, left.FromShare, left.EndedAt!.Value));
    });

    [Fact]
    public Task Purge_ReadingsACoOwnerAlsoOwned_StayForTheCoOwner_AndALaterShareDoesNotReopenThem() => RunAsync(async (db, _) =>
    {
        // "co" owns the sensor too, from day 2. "viewer" had a share from day 2.
        await SeedOwnerAsync(db, db =>
        {
            AddUser(db, "co");
            AddUser(db, "viewer");
            db.UserSensors.AddRange(
                new UserSensor { UserId = "co", SensorId = 1, IsOwner = true },
                new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false });
            db.SensorOwnershipPeriods.AddRange(
                Period("co", 1, Day0.AddDays(2)),
                Period("viewer", 1, Day0.AddDays(2), fromShare: true));
        });

        await PurgeAsync(db);

        Assert.Equal("12.6", (await db.SensorData.SingleAsync(Ct)).Value);
        Assert.Equal(1, await db.AnonymizedReadings.CountAsync(Ct));

        // The co-owner shares the sensor with the same person again. They see only what comes after.
        db.UserSensors.Add(new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false });
        db.SensorOwnershipPeriods.Add(Period("viewer", 1, DateTime.UtcNow, fromShare: true));
        await db.SaveChangesAsync(Ct);
        Assert.Empty(await db.SensorData.WithinSensorOwnership(db, "viewer").ToListAsync(Ct));
    });

    [Fact]
    public Task Purge_LastOwner_TheNextClaimStartsNow() => RunAsync(async (db, _) =>
    {
        await SeedOwnerAsync(db, db => AddUser(db, "buyer"));
        await PurgeAsync(db);
        Assert.Empty(await db.SensorOwnershipPeriods.ToListAsync(Ct));
        db.SensorData.Add(new SensorData { SensorId = 1, Value = "12.7", Timestamp = DateTime.UtcNow.AddMinutes(-5) });
        await db.SaveChangesAsync(Ct);

        var controller = new SensorController(db, MockMapper.Object, NullLogger<SensorController>.Instance, Mock.Of<IDeviceOwnershipService>(),
            HubThatAcceptsAll(), new SubscriptionCapacityService(db, new MemoryCache(new MemoryCacheOptions())), new PermissionService(db),
            Mock.Of<ISecurityModeService>(), Mock.Of<IAutomationRuleReconciler>());
        controller.ControllerContext = MakeControllerContext("buyer");
        Assert.IsType<OkObjectResult>(await controller.ClaimSensor(new ClaimSensorDto { RegistrationCode = "rc1" }));

        var period = await db.SensorOwnershipPeriods.SingleAsync(Ct);
        Assert.NotEqual(SensorOwnershipPeriod.FirstOwnerStart, period.StartedAt);
        Assert.Empty(await db.SensorData.WithinSensorOwnership(db, "buyer").ToListAsync(Ct));
    });

    [Fact]
    public Task Purge_SocketLeftWithNoOwner_ItsSharePeriodGoesAndItsReadingsAreAnonymized() => RunAsync(async (db, _) =>
    {
        // Device "gw" found socket 10, which no one owns directly any more. "seller" owned it directly until day 2.
        // "viewer" had it through a socket share.
        await SeedOwnerAsync(db, db =>
        {
            AddUser(db, "viewer");
            AddUser(db, "seller");
            db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", HasBeenClaimed = true });
            db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = Day0 });
            db.UserSwitches.Add(new UserSwitch { UserId = "viewer", SwitchId = 10, IsOwner = false });
            db.SwitchOwnershipPeriods.AddRange(
                new SwitchOwnershipPeriod { UserId = "viewer", SwitchId = 10, StartedAt = Day0.AddDays(2), FromShare = true },
                new SwitchOwnershipPeriod { UserId = "seller", SwitchId = 10, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart, EndedAt = Day0.AddDays(2) });
            db.SwitchData.AddRange(
                new SwitchData { SwitchId = 10, Value = "on", Timestamp = Day0.AddDays(1) },
                new SwitchData { SwitchId = 10, Value = "off", Timestamp = Day0.AddDays(3) });
        });

        await PurgeAsync(db);

        Assert.Empty(await db.UserSwitches.ToListAsync(Ct));
        Assert.Equal("seller", (await db.SwitchOwnershipPeriods.SingleAsync(Ct)).UserId);
        Assert.Equal("on", (await db.SwitchData.SingleAsync(Ct)).Value);
        Assert.Equal(3, await db.AnonymizedReadings.CountAsync(Ct));
    });

    [Fact]
    public Task Purge_SocketSomeoneOwnsDirectly_KeepsItsReadings() => RunAsync(async (db, _) =>
    {
        await SeedOwnerAsync(db, db =>
        {
            AddUser(db, "socket-owner");
            db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", HasBeenClaimed = true });
            db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = Day0 });
            db.UserSwitches.Add(new UserSwitch { UserId = "socket-owner", SwitchId = 10, IsOwner = true });
            db.SwitchOwnershipPeriods.Add(new SwitchOwnershipPeriod { UserId = "socket-owner", SwitchId = 10, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart });
            db.SwitchData.Add(new SwitchData { SwitchId = 10, Value = "on", Timestamp = Day0.AddDays(1) });
        });

        await PurgeAsync(db);

        Assert.Single(await db.SwitchData.ToListAsync(Ct));
    });

    [Fact]
    public Task Backfill_MarksClaimedDevicesAndOpenSharePeriods_LeavesClosedPeriodsAsOwners() => RunAsync(async (db, _) =>
    {
        AddUser(db, "owner");
        AddUser(db, "viewer");
        AddSensor(db, 1, "gw");
        AddSensor(db, 2, "gw2");
        AddSensor(db, 3, "gw3");
        // Sensor 3 has readings but no period or member, so nothing says whether someone claimed it.
        db.SensorData.Add(new SensorData { SensorId = 3, Value = "12.5", Timestamp = Day0 });
        db.UserSensors.AddRange(
            new UserSensor { UserId = "owner", SensorId = 1, IsOwner = true },
            new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false });
        db.SensorOwnershipPeriods.AddRange(
            Period("owner", 1, SensorOwnershipPeriod.FirstOwnerStart),
            Period("viewer", 1, Day0.AddDays(2)),
            Period("viewer", 1, Day0, Day0.AddDays(1)));
        await db.SaveChangesAsync(Ct);
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Sensors" SET "HasBeenClaimed" = FALSE; UPDATE "SensorOwnershipPeriods" SET "FromShare" = FALSE;""", Ct);

        await db.Database.ExecuteSqlRawAsync(garge_api.Migrations.SharePeriodsAndFirstClaim.BackfillSql, Ct);

        db.ChangeTracker.Clear();
        Assert.Equal(new[] { (1, true), (2, false), (3, true) },
            (await db.Sensors.OrderBy(s => s.Id).Select(s => new { s.Id, s.HasBeenClaimed }).ToListAsync(Ct)).Select(s => (s.Id, s.HasBeenClaimed)));
        var periods = await db.SensorOwnershipPeriods.OrderBy(p => p.UserId).ThenBy(p => p.StartedAt).ToListAsync(Ct);
        Assert.Equal(new[] { ("owner", false), ("viewer", false), ("viewer", true) }, periods.Select(p => (p.UserId, p.FromShare)));
    });

    private static IHubContext<DeviceHub> HubThatAcceptsAll()
    {
        var proxy = new Mock<IClientProxy>();
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Group(It.IsAny<string>())).Returns(proxy.Object);
        var hub = new Mock<IHubContext<DeviceHub>>();
        hub.SetupGet(h => h.Clients).Returns(clients.Object);
        return hub.Object;
    }

    [Fact]
    public Task Backfill_Switches_MarksClaimedOnesAndOpenSharePeriods() => RunAsync(async (db, _) =>
    {
        // Switch 10 has an owner and a viewer, switch 20 has only readings, switch 30 has nothing.
        AddUser(db, "owner");
        AddUser(db, "viewer");
        foreach (var id in new[] { 10, 20, 30 })
            db.Switches.Add(new Switch { Id = id, Name = $"sock{id}", Type = "socket", Role = "switch" });
        db.UserSwitches.AddRange(
            new UserSwitch { UserId = "owner", SwitchId = 10, IsOwner = true },
            new UserSwitch { UserId = "viewer", SwitchId = 10, IsOwner = false });
        db.SwitchOwnershipPeriods.AddRange(
            new SwitchOwnershipPeriod { UserId = "owner", SwitchId = 10, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart },
            new SwitchOwnershipPeriod { UserId = "viewer", SwitchId = 10, StartedAt = Day0.AddDays(2) },
            new SwitchOwnershipPeriod { UserId = "viewer", SwitchId = 10, StartedAt = Day0, EndedAt = Day0.AddDays(1) });
        db.SwitchData.Add(new SwitchData { SwitchId = 20, Value = "on", Timestamp = Day0 });
        await db.SaveChangesAsync(Ct);
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Switches" SET "HasBeenClaimed" = FALSE; UPDATE "SwitchOwnershipPeriods" SET "FromShare" = FALSE;""", Ct);

        await db.Database.ExecuteSqlRawAsync(garge_api.Migrations.SharePeriodsAndFirstClaim.BackfillSql, Ct);

        db.ChangeTracker.Clear();
        Assert.Equal(new[] { (10, true), (20, true), (30, false) },
            (await db.Switches.OrderBy(s => s.Id).Select(s => new { s.Id, s.HasBeenClaimed }).ToListAsync(Ct)).Select(s => (s.Id, s.HasBeenClaimed)));
        var periods = await db.SwitchOwnershipPeriods.OrderBy(p => p.UserId).ThenBy(p => p.StartedAt).ToListAsync(Ct);
        Assert.Equal(new[] { ("owner", false), ("viewer", false), ("viewer", true) }, periods.Select(p => (p.UserId, p.FromShare)));
    });

    [Fact]
    public Task FirstClaim_TwoClaimsAtOnce_OnlyOneIsTheFirst() => RunAsync(async (db, options) =>
    {
        db.Sensors.Add(new Sensor { Id = 1, Name = "gw_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1", DefaultName = "Battery", ParentName = "gw" });
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        await db.SaveChangesAsync(Ct);

        for (var round = 0; round < 5; round++)
        {
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Sensors" SET "HasBeenClaimed" = FALSE; UPDATE "Switches" SET "HasBeenClaimed" = FALSE;""", Ct);
            // Both claimers load the device as not yet claimed, then mark it at the same moment.
            var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var loaded = new[] { new TaskCompletionSource(), new TaskCompletionSource() };

            async Task<(bool Sensor, bool Switch)> ClaimAsync(TaskCompletionSource ready)
            {
                await using var claimer = new ApplicationDbContext(options);
                var sensor = await claimer.Sensors.SingleAsync(Ct);
                var socket = await claimer.Switches.SingleAsync(Ct);
                ready.SetResult();
                await go.Task;
                return (await FirstClaim.MarkSensorAsync(claimer, sensor, Ct), await FirstClaim.MarkSwitchAsync(claimer, socket, Ct));
            }

            var claims = new[] { ClaimAsync(loaded[0]), ClaimAsync(loaded[1]) };
            await Task.WhenAll(loaded.Select(l => l.Task));
            go.SetResult();
            var results = await Task.WhenAll(claims);

            Assert.Single(results, r => r.Sensor);
            Assert.Single(results, r => r.Switch);
        }
    });

    // Fails the save that would write the new owner's period, as a lost connection or a constraint would.
    private sealed class FailingSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("save failed");
    }

    private static ApplicationDbContext FailingContext(DbContextOptions<ApplicationDbContext> options) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>(options).AddInterceptors(new FailingSave()).Options);

    [Fact]
    public Task ClaimSensor_SaveFails_TheClaimedFlagIsRolledBack() => RunAsync(async (db, options) =>
    {
        AddUser(db, "buyer");
        db.Sensors.Add(new Sensor { Id = 1, Name = "gw_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1", DefaultName = "Battery", ParentName = "gw" });
        await db.SaveChangesAsync(Ct);
        await using var failing = FailingContext(options);
        var controller = new SensorController(failing, MockMapper.Object, NullLogger<SensorController>.Instance, Mock.Of<IDeviceOwnershipService>(),
            HubThatAcceptsAll(), new SubscriptionCapacityService(failing, new MemoryCache(new MemoryCacheOptions())), new PermissionService(failing),
            Mock.Of<ISecurityModeService>(), Mock.Of<IAutomationRuleReconciler>());
        controller.ControllerContext = MakeControllerContext("buyer");

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ClaimSensor(new ClaimSensorDto { RegistrationCode = "rc1" }));

        db.ChangeTracker.Clear();
        Assert.False((await db.Sensors.SingleAsync(Ct)).HasBeenClaimed);
    });

    [Fact]
    public Task ClaimSwitch_SaveFails_TheClaimedFlagIsRolledBack() => RunAsync(async (db, options) =>
    {
        AddUser(db, "buyer");
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", RegistrationCode = "sw1" });
        await db.SaveChangesAsync(Ct);
        await using var failing = FailingContext(options);
        var controller = new SwitchesController(failing, MockMapper.Object, NullLogger<SwitchesController>.Instance, Mock.Of<IDeviceOwnershipService>(), HubThatAcceptsAll());
        controller.ControllerContext = MakeControllerContext("buyer");

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ClaimSwitch(new garge_api.Dtos.Switch.ClaimSwitchDto { RegistrationCode = "sw1" }));

        db.ChangeTracker.Clear();
        Assert.False((await db.Switches.SingleAsync(Ct)).HasBeenClaimed);
    });

    [Fact]
    public Task ClaimPairing_SaveFails_TheClaimedFlagsAreRolledBack() => RunAsync(async (db, options) =>
    {
        AddUser(db, "buyer");
        db.Sensors.Add(new Sensor { Id = 1, Name = "gw_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1", DefaultName = "Battery", ParentName = "gw" });
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = Day0 });
        db.PairingTokens.Add(new garge_api.Models.Pairing.PairingToken { Token = "ABC234", UserId = "buyer", ExpiresAt = DateTime.UtcNow.AddMinutes(15) });
        await db.SaveChangesAsync(Ct);
        await using var failing = FailingContext(options);
        var controller = new PairingController(failing, NullLogger<PairingController>.Instance, Mock.Of<IDeviceOwnershipService>(), HubThatAcceptsAll(),
            new MqttAclService(failing, NullLogger<MqttAclService>.Instance), new DeviceLeaseService(failing, NullLogger<DeviceLeaseService>.Instance));
        controller.ControllerContext = MakeControllerContext("op");

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ClaimPairing(new garge_api.Dtos.Pairing.ClaimPairingTokenDto { Token = "ABC234", ParentName = "gw" }));

        db.ChangeTracker.Clear();
        Assert.False((await db.Sensors.SingleAsync(Ct)).HasBeenClaimed);
        Assert.False((await db.Switches.SingleAsync(Ct)).HasBeenClaimed);
    });

    [Fact]
    public Task AnonymizeSwitchPeriod_MoreReadingsThanOneChunk_MovesThemAllIntoOneSeries() => RunAsync(async (db, _) =>
    {
        AddUser(db, "owner");
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        var period = new SwitchOwnershipPeriod { UserId = "owner", SwitchId = 10, StartedAt = Day0 };
        db.SwitchOwnershipPeriods.Add(period);
        var count = AnonymizationService.SwitchReadingsPerChunk + 1;
        db.SwitchData.AddRange(Enumerable.Range(0, count)
            .Select(i => new SwitchData { SwitchId = 10, Value = i % 2 == 0 ? "on" : "off", Timestamp = Day0.AddMinutes(i) }));
        await db.SaveChangesAsync(Ct);

        var moved = await new AnonymizationService(db, NullLogger<AnonymizationService>.Instance).AnonymizeSwitchPeriodAsync(period.Id, Ct);

        Assert.Equal(count, moved);
        Assert.Empty(await db.SwitchData.ToListAsync(Ct));
        Assert.Equal(count, await db.AnonymizedReadings.CountAsync(Ct));
        Assert.Equal(1, await db.AnonymizedSeries.CountAsync(Ct));
    });

    [Fact]
    public Task AnonymizeSwitchPeriod_EqualTimestampsAcrossAChunk_MovesEveryReadingOnce() => RunAsync(async (db, _) =>
    {
        AddUser(db, "owner");
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        var period = new SwitchOwnershipPeriod { UserId = "owner", SwitchId = 10, StartedAt = Day0 };
        db.SwitchOwnershipPeriods.Add(period);
        // The rows around the chunk boundary share one timestamp, so only the Id orders them.
        var count = AnonymizationService.SwitchReadingsPerChunk + 10;
        db.SwitchData.AddRange(Enumerable.Range(0, count)
            .Select(i => new SwitchData { SwitchId = 10, Value = "on", Timestamp = i < AnonymizationService.SwitchReadingsPerChunk - 5 ? Day0.AddMinutes(i) : Day0.AddDays(10) }));
        await db.SaveChangesAsync(Ct);

        var moved = await new AnonymizationService(db, NullLogger<AnonymizationService>.Instance).AnonymizeSwitchPeriodAsync(period.Id, Ct);

        Assert.Equal(count, moved);
        Assert.Empty(await db.SwitchData.ToListAsync(Ct));
        Assert.Equal(count, await db.AnonymizedReadings.CountAsync(Ct));
        Assert.Equal(1, await db.AnonymizedSeries.CountAsync(Ct));
    });

    [Fact]
    public Task AnonymizeSwitchWindow_MoreReadingsThanOneChunk_MovesThemAllIntoOneSeries() => RunAsync(async (db, _) =>
    {
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        var count = AnonymizationService.SwitchReadingsPerChunk + 1;
        db.SwitchData.AddRange(Enumerable.Range(0, count)
            .Select(i => new SwitchData { SwitchId = 10, Value = "off", Timestamp = Day0.AddMinutes(i) }));
        await db.SaveChangesAsync(Ct);

        var moved = await new AnonymizationService(db, NullLogger<AnonymizationService>.Instance)
            .AnonymizeSwitchWindowAsync(10, Day0, Day0.AddYears(1), Ct);

        Assert.Equal(count, moved);
        Assert.Empty(await db.SwitchData.ToListAsync(Ct));
        Assert.Equal(1, await db.AnonymizedSeries.CountAsync(Ct));
    });
}
