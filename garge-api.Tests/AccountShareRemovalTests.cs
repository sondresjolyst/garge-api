using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using garge_api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SjolystInnovation.AppKit.Auth;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// The devices of a deleted account. "user-1" is the last owner of sensor 1 on device gw, shared with "v". Sensor 2 on
/// gw2 is owned by "user-1" and "co" and shared with "w". Sensor 3 on gw3 is v's own, shared with "x". Socket 10 is
/// owned directly by "user-1" and shared with "v". Socket 11 is owned directly by "user-1" and "co", socket 12 by
/// "user-1" while "co" owns it through sensor 2, and both are shared with "w". Socket 13 has no direct owner, gw found
/// it, and it is shared with "v".
/// </summary>
internal static class AccountShareSeed
{
    public static readonly DateTime Start = new(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static void Seed(ApplicationDbContext db)
    {
        foreach (var id in new[] { "user-1", "v", "w", "x", "co" })
            db.Users.Add(new User { Id = id, UserName = id, Email = $"{id}@example.com", FirstName = "Test", LastName = "User" });

        AddSensor(db, 1, "gw");
        AddSensor(db, 2, "gw2");
        AddSensor(db, 3, "gw3");
        db.UserSensors.AddRange(
            new UserSensor { UserId = "user-1", SensorId = 1, IsOwner = true },
            new UserSensor { UserId = "v", SensorId = 1, IsOwner = false },
            new UserSensor { UserId = "user-1", SensorId = 2, IsOwner = true },
            new UserSensor { UserId = "co", SensorId = 2, IsOwner = true },
            new UserSensor { UserId = "w", SensorId = 2, IsOwner = false },
            new UserSensor { UserId = "v", SensorId = 3, IsOwner = true },
            new UserSensor { UserId = "x", SensorId = 3, IsOwner = false });
        db.SensorOwnershipPeriods.AddRange(
            new SensorOwnershipPeriod { UserId = "user-1", SensorId = 1, StartedAt = SensorOwnershipPeriod.FirstOwnerStart },
            new SensorOwnershipPeriod { UserId = "v", SensorId = 1, StartedAt = Start, FromShare = true },
            new SensorOwnershipPeriod { UserId = "w", SensorId = 2, StartedAt = Start, FromShare = true },
            new SensorOwnershipPeriod { UserId = "v", SensorId = 3, StartedAt = SensorOwnershipPeriod.FirstOwnerStart },
            new SensorOwnershipPeriod { UserId = "x", SensorId = 3, StartedAt = Start, FromShare = true });
        db.UserSensorCustomNames.Add(new UserSensorCustomName { UserId = "v", SensorId = 1, CustomName = "Boat" });
        db.UserSensorSecurities.Add(new UserSensorSecurity { UserId = "v", SensorId = 1, Enabled = true });
        db.UserSensorVoltageThresholds.Add(new UserSensorVoltageThreshold { UserId = "v", SensorId = 1, WarningVoltage = 12.2, CriticalVoltage = 11.8 });
        db.SensorActivities.Add(new SensorActivity { UserId = "v", SensorId = 1, Title = "Charged", ActivityDate = Start });
        db.UserSensorCustomNames.Add(new UserSensorCustomName { UserId = "x", SensorId = 3, CustomName = "Van" });

        AddSwitch(db, 10, "sock-own");
        AddSwitch(db, 11, "sock-co");
        AddSwitch(db, 12, "sock-ind");
        AddSwitch(db, 13, "sock-gw");
        db.DiscoveredDevices.AddRange(
            new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock-own", Type = "socket", Timestamp = Start },
            new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock-gw", Type = "socket", Timestamp = Start },
            new DiscoveredDevice { DiscoveredBy = "gw2", Target = "sock-ind", Type = "socket", Timestamp = Start });
        db.UserSwitches.AddRange(
            new UserSwitch { UserId = "user-1", SwitchId = 10, IsOwner = true },
            new UserSwitch { UserId = "v", SwitchId = 10, IsOwner = false },
            new UserSwitch { UserId = "user-1", SwitchId = 11, IsOwner = true },
            new UserSwitch { UserId = "co", SwitchId = 11, IsOwner = true },
            new UserSwitch { UserId = "w", SwitchId = 11, IsOwner = false },
            new UserSwitch { UserId = "user-1", SwitchId = 12, IsOwner = true },
            new UserSwitch { UserId = "w", SwitchId = 12, IsOwner = false },
            new UserSwitch { UserId = "v", SwitchId = 13, IsOwner = false });
        db.SwitchOwnershipPeriods.AddRange(
            new SwitchOwnershipPeriod { UserId = "v", SwitchId = 10, StartedAt = Start, FromShare = true },
            new SwitchOwnershipPeriod { UserId = "w", SwitchId = 11, StartedAt = Start, FromShare = true },
            new SwitchOwnershipPeriod { UserId = "w", SwitchId = 12, StartedAt = Start, FromShare = true },
            new SwitchOwnershipPeriod { UserId = "v", SwitchId = 13, StartedAt = Start, FromShare = true });
        db.UserSwitchCustomNames.Add(new UserSwitchCustomName { UserId = "v", SwitchId = 10, CustomName = "Heater" });
    }

    private static void AddSensor(ApplicationDbContext db, int id, string device) =>
        db.Sensors.Add(new Sensor
        {
            Id = id, Name = $"{device}_voltage", Type = "voltage", Role = "sensor", RegistrationCode = $"rc{id}",
            DefaultName = "Battery", ParentName = device, HasBeenClaimed = true,
        });

    private static void AddSwitch(ApplicationDbContext db, int id, string name) =>
        db.Switches.Add(new Switch { Id = id, Name = name, Type = "socket", Role = "switch", RegistrationCode = $"sw{id}" });

    /// <summary>Who has a row on each device, as "device:user".</summary>
    public static async Task<string[]> MembersAsync(ApplicationDbContext db, CancellationToken ct) =>
        (await db.UserSensors.Select(us => "s" + us.SensorId + ":" + us.UserId).ToListAsync(ct))
            .Concat(await db.UserSwitches.Select(us => "w" + us.SwitchId + ":" + us.UserId).ToListAsync(ct))
            .Order(StringComparer.Ordinal).ToArray();

    public static Task<bool> SensorPeriodOpenAsync(ApplicationDbContext db, string userId, int sensorId, CancellationToken ct) =>
        db.SensorOwnershipPeriods.AnyAsync(p => p.UserId == userId && p.SensorId == sensorId && p.EndedAt == null, ct);

    public static Task<bool> SwitchPeriodOpenAsync(ApplicationDbContext db, string userId, int switchId, CancellationToken ct) =>
        db.SwitchOwnershipPeriods.AnyAsync(p => p.UserId == userId && p.SwitchId == switchId && p.EndedAt == null, ct);
}

public class AccountShareRemovalTests : ControllerTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AccountShareRemoval Removal(ApplicationDbContext db, IDeviceOwnershipService? ownership = null, ISecurityModeService? security = null) =>
        new(db, ownership ?? Mock.Of<IDeviceOwnershipService>(), security ?? Mock.Of<ISecurityModeService>(), NullLogger<AccountShareRemoval>.Instance);

    [Fact]
    public async Task Erasing_the_last_owner_removes_the_sharees_and_ends_their_share_periods()
    {
        using var db = CreateDbContext();
        AccountShareSeed.Seed(db);
        await db.SaveChangesAsync(Ct);
        var user = await db.Users.SingleAsync(u => u.Id == "user-1", Ct);

        await Removal(db).EraseAsync(user, Ct);
        await db.SaveChangesAsync(Ct);

        // The erasers after this one remove the user's own rows.
        Assert.Equal(new[]
        {
            "s1:user-1", "s2:co", "s2:user-1", "s2:w", "s3:v", "s3:x",
            "w10:user-1", "w11:co", "w11:user-1", "w11:w", "w12:user-1", "w12:w",
        }, await AccountShareSeed.MembersAsync(db, Ct));
        Assert.False(await AccountShareSeed.SensorPeriodOpenAsync(db, "v", 1, Ct));
        Assert.False(await AccountShareSeed.SwitchPeriodOpenAsync(db, "v", 10, Ct));
        Assert.False(await AccountShareSeed.SwitchPeriodOpenAsync(db, "v", 13, Ct));
        Assert.False(await db.UserSensorCustomNames.AnyAsync(x => x.UserId == "v", Ct));
        Assert.False(await db.UserSensorSecurities.AnyAsync(x => x.UserId == "v", Ct));
        Assert.False(await db.UserSensorVoltageThresholds.AnyAsync(x => x.UserId == "v", Ct));
        Assert.False(await db.SensorActivities.AnyAsync(x => x.UserId == "v", Ct));
        Assert.False(await db.UserSwitchCustomNames.AnyAsync(x => x.UserId == "v", Ct));

        // Devices someone else still owns keep their shares, and so do the sharee's own devices.
        Assert.True(await AccountShareSeed.SensorPeriodOpenAsync(db, "w", 2, Ct));
        Assert.True(await AccountShareSeed.SwitchPeriodOpenAsync(db, "w", 11, Ct));
        Assert.True(await AccountShareSeed.SwitchPeriodOpenAsync(db, "w", 12, Ct));
        Assert.True(await AccountShareSeed.SensorPeriodOpenAsync(db, "v", 3, Ct));
        Assert.True(await AccountShareSeed.SensorPeriodOpenAsync(db, "x", 3, Ct));
        Assert.True(await db.UserSensorCustomNames.AnyAsync(x => x.UserId == "x", Ct));
    }

    [Fact]
    public async Task Deleting_the_account_removes_the_shares_of_devices_left_without_an_owner_and_recomputes_the_owned_devices()
    {
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        services.AddIdentityCore<User>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddAppKitAccounts<User, ApplicationDbContext>();
        services.AddScoped<IAnonymizationService, AnonymizationService>();
        var ownership = new Mock<IDeviceOwnershipService>();
        services.AddSingleton(ownership.Object);
        var security = new Mock<ISecurityModeService>();
        services.AddSingleton(security.Object);
        services.AddScoped<AccountShareRemoval>();
        services.AddScoped<IAccountDataEraser<User>>(sp => sp.GetRequiredService<AccountShareRemoval>());
        services.AddScoped<IAccountDataEraser<User>, AccountDataEraser>();
        services.AddScoped<IAccountDeletedHandler<User>>(sp => sp.GetRequiredService<AccountShareRemoval>());
        using var provider = services.BuildServiceProvider();

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            AccountShareSeed.Seed(db);
            await db.SaveChangesAsync(Ct);
        }

        using (var scope = provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await users.FindByIdAsync("user-1");
            await scope.ServiceProvider.GetRequiredService<IAccountDeleter<User>>().DeleteAsync(user!, Ct);
        }

        using var check = provider.CreateScope();
        var after = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(new[] { "s2:co", "s2:w", "s3:v", "s3:x", "w11:co", "w11:w", "w12:w" }, await AccountShareSeed.MembersAsync(after, Ct));
        Assert.False(await AccountShareSeed.SwitchPeriodOpenAsync(after, "v", 13, Ct));
        security.Verify(s => s.RecomputeDeviceAsync("gw", It.IsAny<CancellationToken>()), Times.Once);
        security.Verify(s => s.RecomputeDeviceAsync("gw2", It.IsAny<CancellationToken>()), Times.Once);
        security.Verify(s => s.RecomputeDeviceAsync("gw3", It.IsAny<CancellationToken>()), Times.Never);
        ownership.Verify(o => o.InvalidateSensor(1), Times.AtLeastOnce);
        ownership.Verify(o => o.InvalidateSwitch(10), Times.AtLeastOnce);
        ownership.Verify(o => o.InvalidateSwitch(13), Times.AtLeastOnce);
    }

    [Fact]
    public async Task The_handler_invalidates_the_cached_access_of_every_device_that_lost_its_shares()
    {
        // A read between an invalidation inside the transaction and the commit would cache the old shares again.
        using var db = CreateDbContext();
        AccountShareSeed.Seed(db);
        await db.SaveChangesAsync(Ct);
        var user = await db.Users.SingleAsync(u => u.Id == "user-1", Ct);
        var ownership = new Mock<IDeviceOwnershipService>();
        var removal = Removal(db, ownership.Object);
        await removal.EraseAsync(user, Ct);
        await db.SaveChangesAsync(Ct);
        ownership.Invocations.Clear();

        await removal.OnDeletedAsync(user, Ct);

        ownership.Verify(o => o.InvalidateSensor(1), Times.Once);
        ownership.Verify(o => o.InvalidateSwitch(10), Times.Once);
        ownership.Verify(o => o.InvalidateSwitch(13), Times.Once);
    }

    [Fact]
    public async Task A_failure_after_the_commit_does_not_reach_the_caller_and_the_other_devices_still_finish()
    {
        using var db = CreateDbContext();
        AccountShareSeed.Seed(db);
        await db.SaveChangesAsync(Ct);
        var user = await db.Users.SingleAsync(u => u.Id == "user-1", Ct);
        var security = new Mock<ISecurityModeService>();
        security.Setup(s => s.RecomputeDeviceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("recompute failed"));
        var removal = Removal(db, security: security.Object);
        await removal.EraseAsync(user, Ct);
        await db.SaveChangesAsync(Ct);

        await removal.OnDeletedAsync(user, Ct);

        security.Verify(s => s.RecomputeDeviceAsync("gw", It.IsAny<CancellationToken>()), Times.Once);
        security.Verify(s => s.RecomputeDeviceAsync("gw2", It.IsAny<CancellationToken>()), Times.Once);
    }
}

public class SensorRemovalTests : ControllerTestBase
{
    [Fact]
    public async Task A_socket_left_without_an_owner_and_without_shares_still_drops_its_cached_owner()
    {
        using var db = CreateDbContext();
        db.Sensors.Add(new Sensor { Id = 1, Name = "gw_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1", DefaultName = "Battery", ParentName = "gw" });
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch", RegistrationCode = "sw10" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = AccountShareSeed.Start });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var ownership = new Mock<IDeviceOwnershipService>();

        var orphaned = await SensorRemoval.FinishRemovalAsync(db, ownership.Object, Mock.Of<ISecurityModeService>(), "gw",
            ownerRemoved: true, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { 10 }, orphaned);
        ownership.Verify(o => o.InvalidateSwitch(10), Times.Once);
    }
}
