using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Sensor;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Verifies the 6-month suspension cap. By default a claimed sensor's history is kept for the lifetime
/// of the claim (legitimate interest), so the purge leaves it alone. Only when the owner has opted out
/// of retention (Art. 21) AND has no subscription coverage is a sensor suspended past the window
/// anonymized (telemetry moved to the ML store) and force-unclaimed.
/// </summary>
public class SuspendedSensorPurgeServiceTests : ControllerTestBase
{
    private static IAnonymizationService Anonymizer(ApplicationDbContext db) =>
        new AnonymizationService(db, NullLogger<AnonymizationService>.Instance);

    private static IDeviceOwnershipService Ownership() => new Mock<IDeviceOwnershipService>().Object;

    private static ISubscriptionCapacityService Capacity(ApplicationDbContext db) =>
        new SubscriptionCapacityService(db, new MemoryCache(new MemoryCacheOptions()));

    private static readonly TimeSpan SixMonths = TimeSpan.FromDays(180);

    private static IAutomationRuleReconciler Rules() => new Mock<IAutomationRuleReconciler>().Object;

    private static Sensor MakeSensor(int id) => new()
    {
        Id = id, Name = $"garge_volt_{id}", Type = "voltage", Role = "sensor",
        RegistrationCode = $"rc{id}", DefaultName = "Battery", ParentName = "gw"
    };

    private static void AddUser(ApplicationDbContext db, string id, bool optedOut) =>
        db.Users.Add(new User
        {
            Id = id, UserName = id, Email = $"{id}@test.com", FirstName = "A", LastName = "B",
            DataRetentionOptOutAt = optedOut ? DateTime.UtcNow : null
        });

    private static void AddActivePrimary(ApplicationDbContext db, string userId)
    {
        db.AppSettings.Add(new AppSettings { Id = 1 });
        db.Products.Add(new Product { Id = 1, Name = "Primary", PriceInOre = 0, Interval = BillingInterval.Monthly, Type = ProductType.Primary });
        db.Subscriptions.Add(new Subscription { UserId = userId, ProductId = 1, VippsAgreementId = "a", Status = SubscriptionStatus.Active, Quantity = 1 });
    }

    [Fact]
    public async Task Purge_OptedOutNoCoverage_PastCap_AnonymizesAndUnclaims()
    {
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        db.SensorOwnershipPeriods.Add(new SensorOwnershipPeriod { UserId = "u", SensorId = 1, StartedAt = SensorOwnershipPeriod.FirstOwnerStart, EndedAt = null });
        db.SensorData.AddRange(
            new SensorData { SensorId = 1, Value = "12.5", Timestamp = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new SensorData { SensorId = 1, Value = "12.6", Timestamp = new DateTime(2021, 1, 2, 0, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var purged = await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(1, purged);
        Assert.Empty(db.UserSensors);                 // force-unclaimed
        Assert.Empty(db.SensorOwnershipPeriods);       // period consumed by anonymization
        Assert.Empty(db.SensorData);                   // moved out of the personal store
        Assert.Equal(2, db.AnonymizedReadings.Count()); // ...into the ML store
    }

    [Fact]
    public async Task Purge_ForceUnclaim_RemovesGargeSecuritySettings()
    {
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        db.UserSensorSecurities.Add(new UserSensorSecurity { UserId = "u", SensorId = 1, Enabled = true });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Empty(db.UserSensorSecurities);
    }

    [Fact]
    public async Task Purge_NotOptedOut_PastCap_LeftAlone()
    {
        // Default user keeps history for the lifetime of the claim — never purged, even past the cap.
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: false);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var purged = await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(0, purged);
        Assert.Single(db.UserSensors);
    }

    [Fact]
    public async Task Purge_OptedOutButStillHasSubscription_PastCap_LeftAlone()
    {
        // A paying user is never purged here, even if opted out — the opt-out only bites after lapse.
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: true);
        AddActivePrimary(db, "u");
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var purged = await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(0, purged);
        Assert.Single(db.UserSensors);
    }

    [Fact]
    public async Task Purge_OptedOut_SuspendedWithinCap_LeftAlone()
    {
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-10) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var purged = await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(0, purged);
        Assert.Single(db.UserSensors);
    }

    [Fact]
    public async Task Purge_OptedOut_ActiveSensor_LeftAlone()
    {
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = null });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var purged = await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(0, purged);
        Assert.Single(db.UserSensors);
    }

    [Fact]
    public async Task Purge_OptedOutBypassRole_PastCap_LeftAlone()
    {
        // A ComplimentaryUser (or service account / admin) has coverage by role — never purged,
        // even opted out, with no subscription, past the cap.
        using var db = CreateDbContext();
        AddUser(db, "u", optedOut: true);
        GrantRole(db, "u", "ComplimentaryUser");
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var purged = await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(0, purged);
        Assert.Single(db.UserSensors);
    }

    private static void GrantRole(ApplicationDbContext db, string userId, string roleName)
    {
        var roleId = $"role-{roleName}";
        db.Roles.Add(new IdentityRole { Id = roleId, Name = roleName, NormalizedName = roleName.ToUpperInvariant() });
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = userId, RoleId = roleId });
    }

    [Fact]
    public async Task PurgeExpired_ReconcilesRulesTouchingThePurgedSensor()
    {
        var db = CreateDbContext();
        AddUser(db, "u1", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u1", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var rules = new Mock<IAutomationRuleReconciler>();

        await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), rules.Object, Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        rules.Verify(r => r.ReconcileRulesTouchingAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 1 })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurgeExpired_RemovesTheSharesOfThePurgedSensor_KeepsAnotherOwner()
    {
        var db = CreateDbContext();
        AddUser(db, "u1", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.AddRange(
            new UserSensor { UserId = "u1", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) },
            new UserSensor { UserId = "co-owner", SensorId = 1, IsOwner = true },
            new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false, Permission = SharePermission.Read });
        db.UserSensorCustomNames.Add(new UserSensorCustomName { UserId = "viewer", SensorId = 1, CustomName = "Boat" });
        db.SensorOwnershipPeriods.Add(new SensorOwnershipPeriod { UserId = "viewer", SensorId = 1, StartedAt = DateTime.UtcNow.AddDays(-300) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "co-owner" }, db.UserSensors.Select(us => us.UserId));
        Assert.Empty(db.UserSensorCustomNames);
        Assert.DoesNotContain(db.SensorOwnershipPeriods, p => p.UserId == "viewer");
    }

    [Fact]
    public async Task PurgeExpired_LastOwner_RemovesTheViewersRowsAndTheSocketShareLeftWithNoOwner()
    {
        // Sensor 1 is the only owned sensor on device "gw", which found socket 10. The owner shared both.
        var ct = TestContext.Current.CancellationToken;
        var db = CreateDbContext();
        AddUser(db, "u1", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.Switches.Add(new garge_api.Models.Switch.Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new garge_api.Models.Mqtt.DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = DateTime.UtcNow });
        db.UserSensors.AddRange(
            new UserSensor { UserId = "u1", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) },
            new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false, Permission = SharePermission.Read });
        db.UserSwitches.Add(new garge_api.Models.Switch.UserSwitch { UserId = "viewer", SwitchId = 10, IsOwner = false, Permission = SharePermission.Edit });
        db.UserSensorVoltageThresholds.Add(new UserSensorVoltageThreshold { UserId = "viewer", SensorId = 1, WarningVoltage = 12.2, CriticalVoltage = 11.9 });
        db.UserSensorSecurities.Add(new UserSensorSecurity { UserId = "viewer", SensorId = 1 });
        db.SensorActivities.Add(new SensorActivity { UserId = "viewer", SensorId = 1, Title = "Winter storage" });
        db.SensorPhotos.Add(new SensorPhoto { UserId = "viewer", SensorId = 1, Data = "x", ContentType = "image/png" });
        db.SensorOfflineNotifications.Add(new garge_api.Models.Push.SensorOfflineNotification { UserId = "viewer", SensorId = 1, NotifiedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        var security = new Mock<ISecurityModeService>();

        await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), security.Object, SixMonths, ct);

        Assert.Empty(db.UserSensors);
        Assert.Empty(db.UserSwitches);
        Assert.Empty(db.UserSensorVoltageThresholds);
        Assert.Empty(db.UserSensorSecurities);
        Assert.Empty(db.SensorActivities);
        Assert.Empty(db.SensorPhotos);
        Assert.Empty(db.SensorOfflineNotifications);
        security.Verify(s => s.RecomputeDeviceAsync("gw", It.IsAny<CancellationToken>()), Times.Once);
    }

    // The owner has owned sensor 1 since day 0. Readings on day 1 and day 3. The other user's period covers day 2 to 4.
    // The other user also owns sensor 2.
    private ApplicationDbContext SeedOwnerWithAnotherPeriod(bool otherIsOwner)
    {
        var db = CreateDbContext();
        var day0 = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        AddUser(db, "u1", optedOut: true);
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.AddRange(
            new UserSensor { UserId = "u1", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow.AddDays(-200) },
            new UserSensor { UserId = "other", SensorId = 1, IsOwner = otherIsOwner, Permission = SharePermission.Read });
        db.SensorOwnershipPeriods.AddRange(
            new SensorOwnershipPeriod { UserId = "u1", SensorId = 1, StartedAt = day0 },
            new SensorOwnershipPeriod { UserId = "other", SensorId = 1, StartedAt = day0.AddDays(2), EndedAt = day0.AddDays(4) },
            new SensorOwnershipPeriod { UserId = "other", SensorId = 2, StartedAt = day0 });
        db.SensorData.AddRange(
            new SensorData { SensorId = 1, Value = "12.5", Timestamp = day0.AddDays(1) },
            new SensorData { SensorId = 1, Value = "12.6", Timestamp = day0.AddDays(3) });
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task PurgeExpired_ReadingsSharedWithSomeone_AreAnonymizedAndTheSharePeriodGoes()
    {
        var db = SeedOwnerWithAnotherPeriod(otherIsOwner: false);

        await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Empty(db.SensorData);
        Assert.Equal(2, db.AnonymizedReadings.Count());
        Assert.Equal(("other", 2), db.SensorOwnershipPeriods.Select(p => new { p.UserId, p.SensorId }).AsEnumerable().Select(p => (p.UserId, p.SensorId)).Single());
    }

    [Fact]
    public async Task PurgeExpired_ReadingsACoOwnerAlsoOwned_StayForTheCoOwner()
    {
        var db = SeedOwnerWithAnotherPeriod(otherIsOwner: true);

        await SuspendedSensorPurgeService.PurgeExpiredAsync(db, Anonymizer(db), Ownership(), Capacity(db), Rules(), Mock.Of<ISecurityModeService>(), SixMonths, TestContext.Current.CancellationToken);

        Assert.Equal("12.6", db.SensorData.Single().Value);
        Assert.Equal(1, db.AnonymizedReadings.Count());
        Assert.Equal(new[] { 1, 2 }, db.SensorOwnershipPeriods.Where(p => p.UserId == "other").Select(p => p.SensorId).OrderBy(x => x));
        Assert.DoesNotContain(db.SensorOwnershipPeriods, p => p.UserId == "u1");
    }
}
