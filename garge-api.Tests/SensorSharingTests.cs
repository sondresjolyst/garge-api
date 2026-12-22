using garge_api.Controllers;
using garge_api.Dtos.Common;
using garge_api.Hubs;
using garge_api.Models;
using garge_api.Models.Group;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using garge_api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Verifies sensor sharing: an owner can share Read/Edit with another user by email; the recipient gets
/// a viewer row + an ownership period from share time; revoke and re-share work; owner-unclaim cascades
/// to recipients while a recipient's unclaim only removes themselves.
/// </summary>
public class SensorSharingTests : ControllerTestBase
{
    private SensorController CreateController(ApplicationDbContext db, string userId, bool isAdmin = false,
        ISecurityModeService? security = null, IServiceScopeFactory? scopes = null)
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
            new PermissionService(db), security ?? Mock.Of<ISecurityModeService>(), Rules(db, security, scopes));
        controller.ControllerContext = MakeControllerContext(userId, isAdmin);
        return controller;
    }

    // The real reconciler, resolving Garge Security from the given scopes or from one holding the given service.
    private static AutomationRuleReconciler Rules(ApplicationDbContext db, ISecurityModeService? security, IServiceScopeFactory? scopes)
    {
        scopes ??= new ServiceCollection()
            .AddSingleton(security ?? Mock.Of<ISecurityModeService>())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        return new AutomationRuleReconciler(db, scopes, NullLogger<AutomationRuleReconciler>.Instance);
    }

    private static Sensor MakeSensor(int id = 1) => new()
    {
        Id = id, Name = $"garge_volt_{id}", Type = "voltage", Role = "sensor",
        RegistrationCode = $"rc{id}", DefaultName = "Battery", ParentName = "gw"
    };

    private static User MakeUser(string id, string email) => new()
    {
        Id = id, UserName = id, Email = email, NormalizedEmail = email.ToUpperInvariant(),
        FirstName = "F", LastName = "L"
    };

    private static async Task SeedOwnedSensorAsync(ApplicationDbContext db, string ownerId, int sensorId = 1)
    {
        db.Sensors.Add(MakeSensor(sensorId));
        db.UserSensors.Add(new UserSensor { UserId = ownerId, SensorId = sensorId, IsOwner = true });
        await db.SaveChangesAsync();
    }

    private static ShareRequestDto Share(string email, SharePermission p = SharePermission.Read) =>
        new() { Email = email, Permission = p };

    [Fact]
    public async Task ShareSensor_CreatesViewerRowAndOwnershipPeriodFromShareTime()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");

        var result = await CreateController(db, "owner").ShareSensor(1, Share("viewer@x", SharePermission.Edit));

        Assert.IsType<OkObjectResult>(result);
        var row = db.UserSensors.Single(us => us.UserId == "viewer" && us.SensorId == 1);
        Assert.False(row.IsOwner);
        Assert.Equal(SharePermission.Edit, row.Permission);
        var period = db.SensorOwnershipPeriods.Single(p => p.UserId == "viewer" && p.SensorId == 1);
        Assert.Null(period.EndedAt);
        Assert.NotEqual(SensorOwnershipPeriod.FirstOwnerStart, period.StartedAt); // from now, not the full-history epoch
        Assert.True(period.FromShare);
    }

    [Fact]
    public async Task ShareSensor_NotOwner_Forbid()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("stranger", "stranger@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");

        var result = await CreateController(db, "stranger").ShareSensor(1, Share("viewer@x"));

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task ShareSensor_UnknownEmail_NotFound()
    {
        using var db = CreateDbContext();
        db.Users.Add(MakeUser("owner", "owner@x"));
        await SeedOwnedSensorAsync(db, "owner");

        var result = await CreateController(db, "owner").ShareSensor(1, Share("ghost@x"));

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task ShareSensor_Reshare_UpdatesPermission_NoDuplicateRowOrPeriod()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");

        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x", SharePermission.Read));
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x", SharePermission.Edit));

        var rows = db.UserSensors.Where(us => us.UserId == "viewer" && us.SensorId == 1).ToList();
        Assert.Single(rows);
        Assert.Equal(SharePermission.Edit, rows[0].Permission);
        Assert.Single(db.SensorOwnershipPeriods.Where(p => p.UserId == "viewer" && p.SensorId == 1));
    }

    [Fact]
    public async Task RevokeShare_RemovesViewerAndClosesPeriod()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x"));

        var result = await CreateController(db, "owner").RevokeShare(1, "viewer");

        Assert.IsType<OkObjectResult>(result);
        Assert.DoesNotContain(db.UserSensors, us => us.UserId == "viewer" && us.SensorId == 1);
        Assert.NotNull(db.SensorOwnershipPeriods.Single(p => p.UserId == "viewer" && p.SensorId == 1).EndedAt);
    }

    [Fact]
    public async Task RevokeShare_TakesTheSensorOutOfTheViewersGroupsOnly()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x"));
        db.Groups.AddRange(new Group { Id = 1, Name = "Car", UserId = "owner" }, new Group { Id = 2, Name = "Boat", UserId = "viewer" });
        db.GroupSensors.AddRange(new GroupSensor { GroupId = 1, SensorId = 1 }, new GroupSensor { GroupId = 2, SensorId = 1 });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await CreateController(db, "owner").RevokeShare(1, "viewer");

        Assert.Equal(1, Assert.Single(db.GroupSensors).GroupId);
    }

    [Fact]
    public async Task RevokeShare_NotOwner_Forbid()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"), MakeUser("stranger", "s@x"));
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x"));

        var result = await CreateController(db, "stranger").RevokeShare(1, "viewer");

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task ListShares_ReturnsRecipientsWithPermission()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x", SharePermission.Edit));

        var result = await CreateController(db, "owner").ListShares(1);

        var ok = Assert.IsType<OkObjectResult>(result);
        var shares = Assert.IsAssignableFrom<IEnumerable<ShareRecipientDto>>(ok.Value);
        var s = Assert.Single(shares);
        Assert.Equal("viewer", s.UserId);
        Assert.Equal(SharePermission.Edit, s.Permission);
    }

    [Fact]
    public async Task UnclaimSensor_Owner_CascadesToViewers()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x"));

        var result = await CreateController(db, "owner").UnclaimSensor(1);

        Assert.IsType<OkObjectResult>(result);
        Assert.DoesNotContain(db.UserSensors, us => us.SensorId == 1);          // owner + viewer both gone
        Assert.All(db.SensorOwnershipPeriods.Where(p => p.SensorId == 1), p => Assert.NotNull(p.EndedAt));
    }

    [Fact]
    public async Task UnclaimSensor_OrphansDiscoveredSocket_RevokesItsShares()
    {
        // Owner indirectly owns socket-a via sensor 1's gateway, and shared it. Unclaiming the sensor
        // leaves socket-a with no owner, so its share must be revoked (the discovery edge).
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        db.Sensors.Add(MakeSensor(1)); // ParentName "gw"
        db.UserSensors.Add(new UserSensor { UserId = "owner", SensorId = 1, IsOwner = true });
        db.Switches.Add(new Switch { Id = 10, Name = "socket-a", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "socket-a", Type = "socket", Timestamp = DateTime.UtcNow });
        db.UserSwitches.Add(new UserSwitch { UserId = "viewer", SwitchId = 10, IsOwner = false, Permission = SharePermission.Read });
        db.SwitchOwnershipPeriods.Add(new SwitchOwnershipPeriod { UserId = "viewer", SwitchId = 10, StartedAt = DateTime.UtcNow, EndedAt = null });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateController(db, "owner").UnclaimSensor(1);

        Assert.IsType<OkObjectResult>(result);
        Assert.DoesNotContain(db.UserSwitches, us => us.SwitchId == 10);
        Assert.NotNull(db.SwitchOwnershipPeriods.Single(p => p.SwitchId == 10).EndedAt);
    }

    [Fact]
    public async Task UnclaimSensor_SocketStillOwned_KeepsItsShares()
    {
        // A second owner still owns the socket indirectly, so unclaiming one sensor keeps the share.
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("other", "other@x"), MakeUser("viewer", "viewer@x"));
        db.Sensors.Add(MakeSensor(1)); // gw
        db.Sensors.Add(new Sensor { Id = 2, Name = "garge_volt_2", Type = "voltage", Role = "sensor", RegistrationCode = "rc2", DefaultName = "Battery", ParentName = "gw" });
        db.UserSensors.AddRange(
            new UserSensor { UserId = "owner", SensorId = 1, IsOwner = true },
            new UserSensor { UserId = "other", SensorId = 2, IsOwner = true });
        db.Switches.Add(new Switch { Id = 10, Name = "socket-a", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "socket-a", Type = "socket", Timestamp = DateTime.UtcNow });
        db.UserSwitches.Add(new UserSwitch { UserId = "viewer", SwitchId = 10, IsOwner = false, Permission = SharePermission.Read });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await CreateController(db, "owner").UnclaimSensor(1);

        Assert.Contains(db.UserSwitches, us => us.SwitchId == 10 && us.UserId == "viewer"); // still owned by "other"
    }

    [Fact]
    public async Task UnclaimSensor_Viewer_LeavesOnly_OwnerIntact()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x"));

        var result = await CreateController(db, "viewer").UnclaimSensor(1);

        Assert.IsType<OkObjectResult>(result);
        Assert.DoesNotContain(db.UserSensors, us => us.UserId == "viewer" && us.SensorId == 1);   // viewer left
        Assert.Contains(db.UserSensors, us => us.UserId == "owner" && us.SensorId == 1 && us.IsOwner); // owner stays
    }

    // The owner's gateway sensor 1 found socket 10. The viewer, holding Edit on sensor 1, drives that socket
    // from their own battery sensor 9 on another device.
    private async Task SeedViewerRuleOnOwnersSocketAsync(ApplicationDbContext db)
    {
        db.Users.AddRange(MakeUser("owner", "owner@x"), MakeUser("viewer", "viewer@x"));
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = DateTime.UtcNow });
        db.Sensors.Add(new Sensor { Id = 9, Name = "garge_volt_9", Type = "voltage", Role = "sensor", RegistrationCode = "rc9", DefaultName = "Battery", ParentName = "gw9" });
        db.UserSensors.Add(new UserSensor { UserId = "viewer", SensorId = 9, IsOwner = true });
        db.AutomationRules.Add(new garge_api.Models.Automation.AutomationRule
        {
            TargetType = "socket", TargetId = 10, SensorType = "voltage", SensorId = 9, Condition = "<", Threshold = 12.4, Action = "on"
        });
        await SeedOwnedSensorAsync(db, "owner");
        await CreateController(db, "owner").ShareSensor(1, Share("viewer@x", SharePermission.Edit));
    }

    [Fact]
    public async Task RevokeShare_ReconcilesTheSensorOfARuleOnASocketItsDeviceFound()
    {
        using var db = CreateDbContext();
        await SeedViewerRuleOnOwnersSocketAsync(db);
        var security = new Mock<ISecurityModeService>();

        await CreateController(db, "owner", security: security.Object).RevokeShare(1, "viewer");

        security.Verify(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ShareSensor_DowngradeToRead_ReconcilesTheSensorOfARuleOnASocketItsDeviceFound()
    {
        using var db = CreateDbContext();
        await SeedViewerRuleOnOwnersSocketAsync(db);
        var security = new Mock<ISecurityModeService>();

        await CreateController(db, "owner", security: security.Object).ShareSensor(1, Share("viewer@x", SharePermission.Read));

        security.Verify(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnclaimSensor_Owner_ReconcilesTheSensorOfARuleOnASocketItsDeviceFound()
    {
        using var db = CreateDbContext();
        await SeedViewerRuleOnOwnersSocketAsync(db);
        var security = new Mock<ISecurityModeService>();

        await CreateController(db, "owner", security: security.Object).UnclaimSensor(1);

        security.Verify(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RevokeShare_ReconcileFails_ShareIsStillRevoked()
    {
        using var db = CreateDbContext();
        await SeedViewerRuleOnOwnersSocketAsync(db);
        var security = new Mock<ISecurityModeService>();
        security.Setup(s => s.ReconcileSensorAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("reconcile failed"));

        var result = await CreateController(db, "owner", security: security.Object).RevokeShare(1, "viewer");

        Assert.IsType<OkObjectResult>(result);
        Assert.DoesNotContain(db.UserSensors, us => us.UserId == "viewer" && us.SensorId == 1);
    }

    [Fact]
    public async Task RevokeShare_TurnsOffGargeSecurityThatReliedOnTheShare()
    {
        // The viewer armed Garge Security on their battery sensor 9 with a rule to the owner's socket,
        // reachable through their Edit share of the owner's gateway sensor 1.
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDbContext(dbName);
        await SeedViewerRuleOnOwnersSocketAsync(db);
        db.UserProfiles.Add(new UserProfile { Id = "viewer", User = db.Users.Single(u => u.Id == "viewer"), PushNotificationsEnabled = true, EmailNotificationsEnabled = true });
        GrantRoles(db, "viewer", garge_api.Constants.RoleNames.GargeSecurity);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var (armed, _, _) = SecurityTestData.BuildService(db);
        Assert.Equal(SecuritySetResult.Ok, await armed.SetAsync("viewer", 9, true, TestContext.Current.CancellationToken));
        var scopes = new ServiceCollection()
            .AddScoped(_ => CreateDbContext(dbName))
            .AddScoped<ISecurityModeService>(sp => SecurityTestData.BuildService(sp.GetRequiredService<ApplicationDbContext>()).Service)
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

        await CreateController(db, "owner", scopes: scopes).RevokeShare(1, "viewer");

        using var check = CreateDbContext(dbName);
        Assert.False(check.UserSensorSecurities.Single(r => r.UserId == "viewer" && r.SensorId == 9).Enabled);
    }

    private SensorController HungUp(SensorController controller)
    {
        controller.ControllerContext.HttpContext.RequestAborted = new CancellationToken(canceled: true);
        return controller;
    }

    [Fact]
    public async Task ShareSensor_ClientHangsUp_StillReconciles()
    {
        using var db = CreateDbContext();
        await SeedViewerRuleOnOwnersSocketAsync(db);
        var security = new Mock<ISecurityModeService>();

        await HungUp(CreateController(db, "owner", security: security.Object)).ShareSensor(1, Share("viewer@x", SharePermission.Read));

        security.Verify(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnclaimSensor_ClientHangsUp_StillReconciles()
    {
        using var db = CreateDbContext();
        await SeedViewerRuleOnOwnersSocketAsync(db);
        var security = new Mock<ISecurityModeService>();

        await HungUp(CreateController(db, "owner", security: security.Object)).UnclaimSensor(1);

        security.Verify(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RevokeShare_ClientHangsUp_StillTurnsOffGargeSecurityThatReliedOnTheShare()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDbContext(dbName);
        await SeedViewerRuleOnOwnersSocketAsync(db);
        db.UserProfiles.Add(new UserProfile { Id = "viewer", User = db.Users.Single(u => u.Id == "viewer"), PushNotificationsEnabled = true, EmailNotificationsEnabled = true });
        GrantRoles(db, "viewer", garge_api.Constants.RoleNames.GargeSecurity);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var (armed, _, _) = SecurityTestData.BuildService(db);
        Assert.Equal(SecuritySetResult.Ok, await armed.SetAsync("viewer", 9, true, TestContext.Current.CancellationToken));
        var scopes = new ServiceCollection()
            .AddScoped(_ => CreateDbContext(dbName))
            .AddScoped<ISecurityModeService>(sp => SecurityTestData.BuildService(sp.GetRequiredService<ApplicationDbContext>()).Service)
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

        await HungUp(CreateController(db, "owner", scopes: scopes)).RevokeShare(1, "viewer");

        using var check = CreateDbContext(dbName);
        Assert.False(check.UserSensorSecurities.Single(r => r.UserId == "viewer" && r.SensorId == 9).Enabled);
    }
}
