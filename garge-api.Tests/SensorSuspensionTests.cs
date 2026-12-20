using garge_api.Controllers;
using garge_api.Hubs;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Sensor;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Verifies suspension enforcement: suspended sensors block data reads (403 locked) and drop out of
/// multi-reads, the suspend/activate toggle works, and activating is rejected when over plan capacity.
/// </summary>
public class SensorSuspensionTests : ControllerTestBase
{
    private SensorController CreateController(ApplicationDbContext db, string userId, bool isAdmin = false, IAutomationRuleReconciler? rules = null)
    {
        var ownership = new Mock<IDeviceOwnershipService>();
        ownership.Setup(o => o.CanUserAccessSensorAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var proxy = new Mock<IClientProxy>();
        proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Group(It.IsAny<string>())).Returns(proxy.Object);
        var hub = new Mock<IHubContext<DeviceHub>>();
        hub.SetupGet(h => h.Clients).Returns(clients.Object);

        var capacity = new SubscriptionCapacityService(db, new MemoryCache(new MemoryCacheOptions()));
        var controller = new SensorController(db, MockMapper.Object, NullLogger<SensorController>.Instance, ownership.Object, hub.Object, capacity,
            new PermissionService(db), Mock.Of<ISecurityModeService>(), rules ?? Mock.Of<IAutomationRuleReconciler>());
        controller.ControllerContext = MakeControllerContext(userId, isAdmin);
        return controller;
    }

    private static Sensor MakeSensor(int id) => new()
    {
        Id = id, Name = $"garge_volt_{id}", Type = "voltage", Role = "sensor",
        RegistrationCode = $"rc{id}", DefaultName = "Battery", ParentName = "gw"
    };

    private static readonly DateTime Epoch = SensorOwnershipPeriod.FirstOwnerStart;

    private static int TotalCount(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        return (int)ok.Value!.GetType().GetProperty("TotalCount")!.GetValue(ok.Value)!;
    }

    [Fact]
    public async Task GetSensorData_SuspendedSensor_Returns403Locked()
    {
        using var db = CreateDbContext();
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateController(db, "u").GetSensorData(1, null, null, null, groupBy: "", ct: TestContext.Current.CancellationToken);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, obj.StatusCode);
    }

    [Fact]
    public async Task GetMultipleSensorsData_ExcludesSuspendedSensors()
    {
        using var db = CreateDbContext();
        db.Sensors.AddRange(MakeSensor(1), MakeSensor(2));
        db.UserSensors.AddRange(
            new UserSensor { UserId = "u", SensorId = 1, IsOwner = true },
            new UserSensor { UserId = "u", SensorId = 2, IsOwner = true, SuspendedAt = DateTime.UtcNow });
        db.SensorOwnershipPeriods.AddRange(
            new SensorOwnershipPeriod { UserId = "u", SensorId = 1, StartedAt = Epoch, EndedAt = null },
            new SensorOwnershipPeriod { UserId = "u", SensorId = 2, StartedAt = Epoch, EndedAt = null });
        db.SensorData.AddRange(
            new SensorData { SensorId = 1, Value = "1", Timestamp = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new SensorData { SensorId = 1, Value = "2", Timestamp = new DateTime(2021, 1, 2, 0, 0, 0, DateTimeKind.Utc) },
            new SensorData { SensorId = 2, Value = "9", Timestamp = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateController(db, "u").GetMultipleSensorsData(new List<int> { 1, 2 }, null, null, null, groupBy: "", ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, TotalCount(result)); // only sensor 1's rows; suspended sensor 2 excluded
    }

    [Fact]
    public async Task SuspendSensor_SetsSuspendedAt()
    {
        using var db = CreateDbContext();
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var rules = new Mock<IAutomationRuleReconciler>();
        var controller = CreateController(db, "u", rules: rules.Object);
        // The client hangs up. The suspend is saved, so the reconcile must still run, bounded by its own timeout.
        controller.ControllerContext.HttpContext.RequestAborted = new CancellationToken(canceled: true);

        var result = await controller.SuspendSensor(1);

        Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(db.UserSensors.Single().SuspendedAt);
        // Its rules and Garge Security stop while it is off.
        rules.Verify(r => r.ReconcileRulesTouchingAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 1 })),
            It.Is<CancellationToken>(t => !t.IsCancellationRequested && t.CanBeCanceled)), Times.Once);
    }

    [Fact]
    public async Task SuspendSensor_NotOwner_Returns404()
    {
        using var db = CreateDbContext();
        var result = await CreateController(db, "u").SuspendSensor(99);
        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task ActivateSensor_WithinCapacity_ClearsSuspendedAt()
    {
        using var db = CreateDbContext();
        SeedPrimary(db, "u");
        db.Sensors.Add(MakeSensor(1));
        db.UserSensors.Add(new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var rules = new Mock<IAutomationRuleReconciler>();
        var controller = CreateController(db, "u", rules: rules.Object);
        controller.ControllerContext.HttpContext.RequestAborted = new CancellationToken(canceled: true);

        var result = await controller.ActivateSensor(1);

        Assert.IsType<OkObjectResult>(result);
        Assert.Null(db.UserSensors.Single().SuspendedAt);
        rules.Verify(r => r.ReconcileRulesTouchingAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 1 })),
            It.Is<CancellationToken>(t => !t.IsCancellationRequested && t.CanBeCanceled)), Times.Once);
    }

    [Fact]
    public async Task ActivateSensor_OverCapacity_Returns400_AndStaysSuspended()
    {
        using var db = CreateDbContext();
        SeedPrimary(db, "u"); // capacity = 1
        db.Sensors.AddRange(MakeSensor(1), MakeSensor(2));
        db.UserSensors.AddRange(
            new UserSensor { UserId = "u", SensorId = 2, IsOwner = true },                              // active -> uses the 1 slot
            new UserSensor { UserId = "u", SensorId = 1, IsOwner = true, SuspendedAt = DateTime.UtcNow }); // wants to come back on
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateController(db, "u").ActivateSensor(1);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.NotNull(db.UserSensors.Single(x => x.SensorId == 1).SuspendedAt); // still off
    }

    private static void SeedPrimary(ApplicationDbContext db, string userId)
    {
        db.AppSettings.Add(new AppSettings { Id = 1 });
        db.Products.Add(new Product { Id = 1, Name = "Primary", PriceInOre = 0, Interval = BillingInterval.Monthly, Type = ProductType.Primary });
        db.Subscriptions.Add(new Subscription { UserId = userId, ProductId = 1, VippsAgreementId = "a", Status = SubscriptionStatus.Active, Quantity = 1 });
    }

    // Sensor 1 is shared with "viewer" for reading. Its owners are given as (user, turned off).
    private ApplicationDbContext SeedSharedSensor(params (string UserId, bool Off)[] owners)
    {
        var db = CreateDbContext();
        db.Sensors.Add(MakeSensor(1));
        foreach (var (userId, off) in owners)
            db.UserSensors.Add(new UserSensor { UserId = userId, SensorId = 1, IsOwner = true, SuspendedAt = off ? DateTime.UtcNow : null });
        db.UserSensors.Add(new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false, Permission = SharePermission.Read });
        db.SensorOwnershipPeriods.Add(new SensorOwnershipPeriod { UserId = "viewer", SensorId = 1, StartedAt = Epoch, EndedAt = null });
        db.SensorData.Add(new SensorData { SensorId = 1, Value = "12.6", Timestamp = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
        db.SaveChanges();
        return db;
    }

    private static string Body(IActionResult result)
    {
        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, obj.StatusCode);
        return System.Text.Json.JsonSerializer.Serialize(obj.Value);
    }

    [Fact]
    public async Task SharedSensor_OwnerTurnsItOff_ShareeGetsTheSameLockedAnswerAsTheOwner()
    {
        var db = SeedSharedSensor(("owner", true));
        var ct = TestContext.Current.CancellationToken;
        var ownerAnswer = Body(await CreateController(db, "owner").GetSensorData(1, null, null, null, groupBy: "", ct: ct));

        var viewer = CreateController(db, "viewer");

        Assert.Equal(ownerAnswer, Body(await viewer.GetSensorData(1, null, null, null, groupBy: "", ct: ct)));
        Assert.Equal(ownerAnswer, Body(await viewer.GetLatestSensorData(1, ct)));
        Assert.Equal(0, TotalCount(await viewer.GetMultipleSensorsData(new List<int> { 1 }, null, null, null, groupBy: "", ct: ct)));
    }

    [Fact]
    public async Task SharedSensor_OwnerTurnsItBackOn_ShareeSeesTheReadingsAgain()
    {
        var db = SeedSharedSensor(("owner", true));
        db.UserSensors.Single(us => us.UserId == "owner").SuspendedAt = null;
        db.SaveChanges();

        var result = await CreateController(db, "viewer").GetMultipleSensorsData(new List<int> { 1 }, null, null, null, groupBy: "", ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, TotalCount(result));
    }

    [Fact]
    public async Task SharedSensor_OneOfTwoOwnersHasItOn_ShareeStillSeesTheReadings()
    {
        var db = SeedSharedSensor(("owner", true), ("co-owner", false));

        var result = await CreateController(db, "viewer").GetMultipleSensorsData(new List<int> { 1 }, null, null, null, groupBy: "", ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, TotalCount(result));
    }
}
