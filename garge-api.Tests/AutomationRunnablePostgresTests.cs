using garge_api.Constants;
using garge_api.Controllers;
using garge_api.Dtos.Automation;
using garge_api.Hubs;
using garge_api.Models;
using garge_api.Models.Automation;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Subscription;
using garge_api.Models.Switch;
using garge_api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the runnable rule filter on Postgres, because it is nested EXISTS subqueries that the in-memory
/// provider does not translate. Set GARGE_TEST_POSTGRES to a connection string to run it. Each run
/// migrates a database of its own and drops it afterwards.
/// </summary>
public class AutomationRunnablePostgresTests : ControllerTestBase
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");

    [Fact]
    public async Task OperatorFeedAndChargingRule_KeepOnlyRulesOneUserCanEditBothEndsOf()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var ct = TestContext.Current.CancellationToken;
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_rules_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync(ct);
        try
        {
            // The owner's device carries battery sensor 1 and found socket 10. The stranger's device carries
            // battery sensor 2 and found socket 20. Only the rule inside the owner's garage can run.
            foreach (var id in new[] { "owner", "stranger" })
                db.Users.Add(new User { Id = id, UserName = id, Email = $"{id}@example.com", FirstName = "Test", LastName = "User" });
            db.Sensors.AddRange(
                new Sensor { Id = 1, Name = "garge_a_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc1", DefaultName = "Bike", ParentName = "garge_a" },
                new Sensor { Id = 2, Name = "garge_b_voltage", Type = "voltage", Role = "sensor", RegistrationCode = "rc2", DefaultName = "Boat", ParentName = "garge_b" });
            db.UserSensors.AddRange(
                new UserSensor { UserId = "owner", SensorId = 1, IsOwner = true },
                new UserSensor { UserId = "stranger", SensorId = 2, IsOwner = true });
            db.Switches.Add(new Switch { Id = 10, Name = "wiz_SOCKET_10", Type = "socket", Role = "switch" });
            db.Switches.Add(new Switch { Id = 20, Name = "wiz_SOCKET_20", Type = "socket", Role = "switch" });
            db.DiscoveredDevices.AddRange(
                new DiscoveredDevice { DiscoveredBy = "garge_a", Target = "wiz_SOCKET_10", Type = "socket", Timestamp = DateTime.UtcNow },
                new DiscoveredDevice { DiscoveredBy = "garge_b", Target = "wiz_SOCKET_20", Type = "socket", Timestamp = DateTime.UtcNow });
            AutomationRule Rule(int sensorId, int targetId, double threshold) => new()
            {
                TargetType = "socket",
                TargetId = targetId,
                SensorType = "voltage",
                SensorId = sensorId,
                Condition = "<",
                Threshold = threshold,
                Action = "on"
            };
            db.AutomationRules.AddRange(Rule(1, 10, 12.2), Rule(2, 10, 12.9), Rule(1, 20, 12.9));
            await db.SaveChangesAsync(ct);

            var feed = await CreateAutomationController(db, isAdmin: true).GetRules(ct);
            var (security, _, _) = SecurityTestData.BuildService(db);
            var chargingRule = await security.FindChargingRuleAsync(1, ct);

            var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(Assert.IsType<OkObjectResult>(feed.Result).Value);
            var rule = Assert.Single(rules);
            Assert.Equal((1, 10), (rule.SensorId, rule.TargetId));
            Assert.Equal(12.2, chargingRule!.Threshold);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    [Fact]
    public async Task TurningASensorOff_StopsItsRuleGargeSecurityAndShares_TurningItOnBringsThemBack()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var ct = TestContext.Current.CancellationToken;
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_rules_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync(ct);
        try
        {
            // Battery sensor 1 on device garge_a charges from socket 10, which device garge_b found. The owner
            // owns both sensors and pays for two, so either can be turned back on.
            SecurityTestData.AddSensor(db, id: 1, device: "garge_a");
            SecurityTestData.AddSensor(db, id: 2, device: "garge_b");
            SecurityTestData.AddSocket(db, discoveredBy: "garge_b");
            SecurityTestData.AddChargingRule(db);
            SecurityTestData.AddOwner(db, sensorId: 1);
            SecurityTestData.AddOwner(db, sensorId: 2);
            // A friend can read sensor 1 through a share.
            db.Users.Add(new User { Id = "viewer", UserName = "viewer", Email = "viewer@example.com", FirstName = "Test", LastName = "User" });
            db.UserSensors.Add(new UserSensor { UserId = "viewer", SensorId = 1, IsOwner = false, Permission = SharePermission.Read });
            db.Products.AddRange(
                new Product { Id = 1, Name = "Primary", PriceInOre = 0, Interval = BillingInterval.Monthly, Type = ProductType.Primary },
                new Product { Id = 2, Name = "Extra sensor", PriceInOre = 0, Interval = BillingInterval.Monthly, Type = ProductType.AddOn });
            db.Subscriptions.AddRange(
                new Subscription { UserId = SecurityTestData.Owner, ProductId = 1, VippsAgreementId = "a1", Status = SubscriptionStatus.Active },
                new Subscription { UserId = SecurityTestData.Owner, ProductId = 2, VippsAgreementId = "a2", Status = SubscriptionStatus.Active });
            await db.SaveChangesAsync(ct);
            GrantRoles(db, SecurityTestData.Owner, RoleNames.GargeSecurity);
            var (security, _, _) = SecurityTestData.BuildService(db);
            Assert.Equal(SecuritySetResult.Ok, await security.SetAsync(SecurityTestData.Owner, 1, true, ct));

            var services = new ServiceCollection();
            services.AddScoped(_ => new ApplicationDbContext(options));
            services.AddScoped<ISecurityModeService>(sp => SecurityTestData.BuildService(sp.GetRequiredService<ApplicationDbContext>()).Service);
            var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            var reconciler = new AutomationRuleReconciler(db, scopes, NullLogger<AutomationRuleReconciler>.Instance);
            var ownership = new DeviceOwnershipService(scopes, new MemoryCache(new MemoryCacheOptions()));
            var sensors = CreateSensorController(db, reconciler, ownership, SecurityTestData.Owner);
            var viewer = CreateSensorController(db, reconciler, ownership, "viewer");

            async Task<int> FeedCountAsync()
            {
                var feed = await CreateAutomationController(db, isAdmin: true).GetRules(ct);
                return Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(Assert.IsType<OkObjectResult>(feed.Result).Value).Count();
            }
            Task<bool> SecurityOnAsync() => db.UserSensorSecurities.AsNoTracking().Select(r => r.Enabled).SingleAsync(ct);
            async Task<int?> ViewerReadStatusAsync()
                => (await viewer.GetSensorData(1, null, null, null, groupBy: "", ct: ct)) switch
                {
                    ObjectResult o => o.StatusCode ?? 200,
                    var other => throw new Xunit.Sdk.XunitException($"Unexpected {other}"),
                };

            Assert.Equal(1, await FeedCountAsync());
            Assert.Equal(200, await ViewerReadStatusAsync());

            // The rule's own sensor turned off.
            Assert.IsType<OkObjectResult>(await sensors.SuspendSensor(1));
            Assert.Equal(0, await FeedCountAsync());
            Assert.Null(await security.FindChargingRuleAsync(1, ct));
            Assert.False(await SecurityOnAsync());
            // The friend's readings and live updates stop with it.
            Assert.Equal(403, await ViewerReadStatusAsync());
            Assert.Empty(await ownership.ListSensorLiveReadersAsync(1, ct));

            Assert.IsType<OkObjectResult>(await sensors.ActivateSensor(1));
            Assert.Equal(1, await FeedCountAsync());
            Assert.Equal(200, await ViewerReadStatusAsync());
            Assert.Equal(new[] { SecurityTestData.Owner, "viewer" }, (await ownership.ListSensorLiveReadersAsync(1, ct)).OrderBy(x => x));
            Assert.Equal(SecuritySetResult.Ok, await security.SetAsync(SecurityTestData.Owner, 1, true, ct));

            // The sensor whose device found the socket turned off.
            Assert.IsType<OkObjectResult>(await sensors.SuspendSensor(2));
            Assert.Equal(0, await FeedCountAsync());
            Assert.Null(await security.FindChargingRuleAsync(1, ct));
            Assert.False(await SecurityOnAsync());

            Assert.IsType<OkObjectResult>(await sensors.ActivateSensor(2));
            Assert.Equal(1, await FeedCountAsync());

            // A timer started while the rule could run stays in the feed until the operator clears it.
            var rule = await db.AutomationRules.SingleAsync(ct);
            rule.TimerDurationHours = 2;
            rule.TimerActivatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            Assert.IsType<OkObjectResult>(await sensors.SuspendSensor(1));
            Assert.Equal(1, await FeedCountAsync());
            Assert.IsType<NoContentResult>(await CreateAutomationController(db, isAdmin: true).TimerClear(rule.Id));
            Assert.Equal(0, await FeedCountAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    private SensorController CreateSensorController(ApplicationDbContext db, IAutomationRuleReconciler rules, IDeviceOwnershipService ownership, string userId)
    {
        var hub = new Mock<IHubContext<DeviceHub>>();
        var controller = new SensorController(db, MockMapper.Object, NullLogger<SensorController>.Instance, ownership, hub.Object,
            new SubscriptionCapacityService(db, new MemoryCache(new MemoryCacheOptions())), new PermissionService(db),
            Mock.Of<ISecurityModeService>(), rules);
        controller.ControllerContext = MakeControllerContext(userId);
        return controller;
    }
}
