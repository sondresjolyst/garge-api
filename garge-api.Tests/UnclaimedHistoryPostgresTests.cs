using garge_api.Models;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the job that anonymizes the history of removed devices on Postgres, where the anonymizer's nested EXISTS
/// queries run for real. Set GARGE_TEST_POSTGRES to a connection string to run it. Each test migrates a database
/// of its own and drops it afterwards.
/// </summary>
public class UnclaimedHistoryPostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static readonly DateTime Day0 = new(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LongAgo = DateTime.UtcNow.AddDays(-200);
    private static readonly DateTime Recently = DateTime.UtcNow.AddDays(-100);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RunAsync(Func<ApplicationDbContext, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_unclaimed_" + Guid.NewGuid().ToString("N") };
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options);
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

    private static Task<int> RunJobAsync(ApplicationDbContext db, IAnonymizationService? anonymizer = null) =>
        UnclaimedHistoryAnonymizationService.AnonymizeExpiredAsync(db,
            anonymizer ?? new AnonymizationService(db, NullLogger<AnonymizationService>.Instance),
            NullLogger.Instance, SuspendedSensorPurgeService.Retention, Ct);

    private static void AddUser(ApplicationDbContext db, string id) =>
        db.Users.Add(new User { Id = id, UserName = id, Email = $"{id}@example.com", FirstName = "Test", LastName = "User" });

    // Sensor 1 with readings on day 1 and day 7, and the users named.
    private static void SeedSensor(ApplicationDbContext db, params string[] users)
    {
        foreach (var user in users) AddUser(db, user);
        db.Sensors.Add(new Sensor
        {
            Id = 1, Name = "gw_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1",
            DefaultName = "Battery", ParentName = "gw", HasBeenClaimed = true,
        });
        db.SensorData.AddRange(
            new SensorData { SensorId = 1, Value = "12.5", Timestamp = Day0.AddDays(1) },
            new SensorData { SensorId = 1, Value = "12.6", Timestamp = Day0.AddDays(7) });
    }

    private static SensorOwnershipPeriod Period(string userId, DateTime start, DateTime? end = null, bool fromShare = false) =>
        new() { UserId = userId, SensorId = 1, StartedAt = start, EndedAt = end, FromShare = fromShare };

    private static async Task<List<(string UserId, bool FromShare)>> PeriodsLeftAsync(ApplicationDbContext db) =>
        (await db.SensorOwnershipPeriods.OrderBy(p => p.UserId).ThenBy(p => p.StartedAt).ToListAsync(Ct))
            .Select(p => (p.UserId, p.FromShare)).ToList();

    [Fact]
    public Task SensorRemovedMoreThanSixMonthsAgo_ItsReadingsAreAnonymized() => RunAsync(async db =>
    {
        SeedSensor(db, "u1");
        db.SensorOwnershipPeriods.Add(Period("u1", SensorOwnershipPeriod.FirstOwnerStart, LongAgo));
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await RunJobAsync(db));

        Assert.Empty(await db.SensorData.ToListAsync(Ct));
        Assert.Equal(2, await db.AnonymizedReadings.CountAsync(Ct));
        Assert.Empty(await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task SensorRemovedLessThanSixMonthsAgo_KeepsItsPeriodAndReadings() => RunAsync(async db =>
    {
        SeedSensor(db, "u1");
        db.SensorOwnershipPeriods.Add(Period("u1", SensorOwnershipPeriod.FirstOwnerStart, Recently));
        await db.SaveChangesAsync(Ct);

        Assert.Equal(0, await RunJobAsync(db));

        Assert.Equal(2, await db.SensorData.CountAsync(Ct));
        Assert.Equal(new[] { ("u1", false) }, await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task SensorClaimedAgain_KeepsTheOldPeriodAndItsReadings() => RunAsync(async db =>
    {
        // u1 removed the sensor on day 5 and claimed it again on day 6.
        SeedSensor(db, "u1");
        db.SensorOwnershipPeriods.AddRange(
            Period("u1", SensorOwnershipPeriod.FirstOwnerStart, Day0.AddDays(5)),
            Period("u1", Day0.AddDays(6)));
        await db.SaveChangesAsync(Ct);

        Assert.Equal(0, await RunJobAsync(db));

        Assert.Equal(2, await db.SensorData.CountAsync(Ct));
        Assert.Equal(new[] { ("u1", false), ("u1", false) }, await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task SensorClaimedAgainAndRemovedRecently_KeepsBothPeriods() => RunAsync(async db =>
    {
        SeedSensor(db, "u1");
        db.SensorOwnershipPeriods.AddRange(
            Period("u1", SensorOwnershipPeriod.FirstOwnerStart, Day0.AddDays(5)),
            Period("u1", Day0.AddDays(6), Recently));
        await db.SaveChangesAsync(Ct);

        Assert.Equal(0, await RunJobAsync(db));

        Assert.Equal(2, await db.SensorData.CountAsync(Ct));
        Assert.Equal(2, (await PeriodsLeftAsync(db)).Count);
    });

    [Fact]
    public Task FormerOwnerWhoNowHasAShare_TheirOldOwnerPeriodIsAnonymized() => RunAsync(async db =>
    {
        // u1 sold the sensor to "buyer" on day 5. The buyer shares it with u1.
        SeedSensor(db, "u1", "buyer");
        db.SensorOwnershipPeriods.AddRange(
            Period("u1", SensorOwnershipPeriod.FirstOwnerStart, Day0.AddDays(5)),
            Period("buyer", Day0.AddDays(5)),
            Period("u1", Day0.AddDays(6), fromShare: true));
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await RunJobAsync(db));

        Assert.Equal("12.6", (await db.SensorData.SingleAsync(Ct)).Value);
        Assert.Equal(new[] { ("buyer", false), ("u1", true) }, await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task ReadingsACoOwnerStillCovers_StayRaw() => RunAsync(async db =>
    {
        // "co" has owned the sensor since day 5, so the day 7 reading is theirs too.
        SeedSensor(db, "u1", "co");
        db.SensorOwnershipPeriods.AddRange(
            Period("u1", SensorOwnershipPeriod.FirstOwnerStart, LongAgo),
            Period("co", Day0.AddDays(5)));
        await db.SaveChangesAsync(Ct);

        await RunJobAsync(db);

        Assert.Equal("12.6", (await db.SensorData.SingleAsync(Ct)).Value);
        Assert.Equal(1, await db.AnonymizedReadings.CountAsync(Ct));
        Assert.Equal(new[] { ("co", false) }, await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task SharePeriodClosedMoreThanSixMonthsAgo_IsDeleted_ARecentOneStays() => RunAsync(async db =>
    {
        SeedSensor(db, "owner", "old-viewer", "new-viewer");
        db.SensorOwnershipPeriods.AddRange(
            Period("owner", SensorOwnershipPeriod.FirstOwnerStart),
            Period("old-viewer", Day0, LongAgo, fromShare: true),
            Period("new-viewer", Day0, Recently, fromShare: true));
        db.BatteryChargeEvents.Add(new BatteryChargeEvent
        {
            SensorId = 1, StartedAt = Day0.AddDays(3), EndedAt = Day0.AddDays(4), PeakVoltage = 14.4f, RestingAtTime = 12.6f, DurationMinutes = 60,
        });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await RunJobAsync(db));

        Assert.Equal(2, await db.SensorData.CountAsync(Ct));
        Assert.Equal(12.6f, (await db.BatteryChargeEvents.SingleAsync(Ct)).RestingAtTime);
        Assert.Equal(new[] { ("new-viewer", true), ("owner", false) }, await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task SwitchRemovedMoreThanSixMonthsAgo_IsAnonymized_AndOldSharePeriodsGo() => RunAsync(async db =>
    {
        AddUser(db, "u1");
        AddUser(db, "viewer");
        AddUser(db, "recent");
        db.Switches.AddRange(
            new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", HasBeenClaimed = true },
            new Switch { Id = 11, Name = "sock2", Type = "socket", Role = "switch", HasBeenClaimed = true });
        db.SwitchOwnershipPeriods.AddRange(
            new SwitchOwnershipPeriod { UserId = "u1", SwitchId = 10, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart, EndedAt = LongAgo },
            new SwitchOwnershipPeriod { UserId = "viewer", SwitchId = 10, StartedAt = Day0, EndedAt = LongAgo, FromShare = true },
            new SwitchOwnershipPeriod { UserId = "recent", SwitchId = 11, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart, EndedAt = Recently });
        db.SwitchData.AddRange(
            new SwitchData { SwitchId = 10, Value = "on", Timestamp = Day0.AddDays(1) },
            new SwitchData { SwitchId = 10, Value = "off", Timestamp = Day0.AddDays(2) },
            new SwitchData { SwitchId = 11, Value = "on", Timestamp = Day0.AddDays(1) });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(2, await RunJobAsync(db));

        Assert.Equal(11, (await db.SwitchData.SingleAsync(Ct)).SwitchId);
        Assert.Equal(2, await db.AnonymizedReadings.CountAsync(Ct));
        Assert.Equal("recent", (await db.SwitchOwnershipPeriods.SingleAsync(Ct)).UserId);
    });

    [Fact]
    public Task SocketShareEndedLongAgo_ReadingsTheGatewayOwnerSeesStayRaw() => RunAsync(async db =>
    {
        // "owner" reaches socket 10 through their sensor on the device that found it, and shared the socket until long ago.
        SeedSensor(db, "owner", "viewer");
        db.SensorOwnershipPeriods.Add(Period("owner", SensorOwnershipPeriod.FirstOwnerStart));
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", HasBeenClaimed = true });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = Day0 });
        db.SwitchOwnershipPeriods.Add(new SwitchOwnershipPeriod { UserId = "viewer", SwitchId = 10, StartedAt = Day0, EndedAt = LongAgo, FromShare = true });
        db.SwitchData.Add(new SwitchData { SwitchId = 10, Value = "on", Timestamp = Day0.AddDays(1) });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await RunJobAsync(db));

        Assert.Single(await db.SwitchData.ToListAsync(Ct));
        Assert.Empty(await db.SwitchOwnershipPeriods.ToListAsync(Ct));
    });

    [Fact]
    public Task SocketRemovedLongAgo_ReadingsTheGatewayOwnerStillSeesStayRaw() => RunAsync(async db =>
    {
        // u1 removed socket 10 long ago but still owns the sensor on the device that found it.
        SeedSensor(db, "u1");
        db.SensorOwnershipPeriods.Add(Period("u1", SensorOwnershipPeriod.FirstOwnerStart));
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", HasBeenClaimed = true });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = Day0 });
        db.SwitchOwnershipPeriods.Add(new SwitchOwnershipPeriod { UserId = "u1", SwitchId = 10, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart, EndedAt = LongAgo });
        db.SwitchData.Add(new SwitchData { SwitchId = 10, Value = "on", Timestamp = Day0.AddDays(1) });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await RunJobAsync(db));

        Assert.Single(await db.SwitchData.ToListAsync(Ct));
        Assert.Empty(await db.SwitchOwnershipPeriods.ToListAsync(Ct));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SwitchClaimedAgain_KeepsTheOldPeriod(bool removedAgainRecently) => RunAsync(async db =>
    {
        AddUser(db, "u1");
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", HasBeenClaimed = true });
        db.SwitchOwnershipPeriods.AddRange(
            new SwitchOwnershipPeriod { UserId = "u1", SwitchId = 10, StartedAt = SwitchOwnershipPeriod.FirstOwnerStart, EndedAt = Day0.AddDays(5) },
            new SwitchOwnershipPeriod { UserId = "u1", SwitchId = 10, StartedAt = Day0.AddDays(6), EndedAt = removedAgainRecently ? Recently : null });
        db.SwitchData.Add(new SwitchData { SwitchId = 10, Value = "on", Timestamp = Day0.AddDays(1) });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(0, await RunJobAsync(db));

        Assert.Single(await db.SwitchData.ToListAsync(Ct));
        Assert.Equal(2, await db.SwitchOwnershipPeriods.CountAsync(Ct));
    });

    [Fact]
    public Task OnePeriodFailing_DoesNotStopTheOthers() => RunAsync(async db =>
    {
        SeedSensor(db, "u1", "u2");
        db.SensorOwnershipPeriods.AddRange(
            Period("u1", SensorOwnershipPeriod.FirstOwnerStart, Day0.AddDays(5)),
            Period("u2", Day0.AddDays(5), LongAgo));
        await db.SaveChangesAsync(Ct);
        var failing = await db.SensorOwnershipPeriods.Where(p => p.UserId == "u1").Select(p => p.Id).SingleAsync(Ct);

        var real = new AnonymizationService(db, NullLogger<AnonymizationService>.Instance);
        var anonymizer = new Mock<IAnonymizationService>();
        anonymizer.Setup(a => a.AnonymizeSensorPeriodAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken ct) => id == failing
                ? Task.FromException<int>(new DbUpdateException("failed"))
                : real.AnonymizeSensorPeriodAsync(id, ct));

        Assert.Equal(1, await RunJobAsync(db, anonymizer.Object));

        Assert.Equal("12.5", (await db.SensorData.SingleAsync(Ct)).Value);
        Assert.Equal(new[] { ("u1", false) }, await PeriodsLeftAsync(db));
    });

    [Fact]
    public Task SensorWithMoreReadingsThanOneChunk_AllLandInOneSeries() => RunAsync(async db =>
    {
        SeedSensor(db, "u1");
        db.SensorData.AddRange(Enumerable.Range(0, AnonymizationService.ReadingsPerChunk - 1)
            .Select(i => new SensorData { SensorId = 1, Value = "12.7", Timestamp = Day0.AddDays(10).AddMinutes(i) }));
        db.SensorOwnershipPeriods.Add(Period("u1", SensorOwnershipPeriod.FirstOwnerStart, LongAgo));
        await db.SaveChangesAsync(Ct);

        await RunJobAsync(db);

        Assert.Empty(await db.SensorData.ToListAsync(Ct));
        Assert.Equal(AnonymizationService.ReadingsPerChunk + 1, await db.AnonymizedReadings.CountAsync(Ct));
        Assert.Equal(1, await db.AnonymizedSeries.CountAsync(Ct));
    });
}
