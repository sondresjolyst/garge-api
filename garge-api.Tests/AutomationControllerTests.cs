using garge_api.Constants;
using garge_api.Dtos.Automation;
using garge_api.Models;
using garge_api.Models.Automation;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using garge_api.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace garge_api.Tests;

public class AutomationControllerTests : ControllerTestBase
{
    private static AutomationRule MakeRule(int targetId = 10, int sensorId = 5) => new()
    {
        TargetType = "switch",
        TargetId = targetId,
        SensorType = "sensor",
        SensorId = sensorId,
        Condition = ">",
        Threshold = 20,
        Action = "on"
    };

    [Fact]
    public async Task GetRules_AdminUser_ReturnsAllRules()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "owner-a", isOwner: true);
        SeedChain(db, "owner-b", sensorId: 6, hub: "hub-2", switchId: 20, switchName: "switch-b");
        db.AutomationRules.AddRange(MakeRule(), MakeRule(targetId: 20, sensorId: 6));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, isAdmin: true).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value);
        Assert.Equal(2, rules.Count());
    }

    [Fact]
    public async Task GetRules_RegularUser_ReturnsOnlyAccessibleRules()
    {
        var db = CreateDbContext();

        db.Switches.Add(new Switch { Id = 10, Name = "switch-a", Type = "socket", Role = "switch" });
        db.Sensors.Add(new Sensor
        {
            Id = 5, Name = "sensor-1", Type = "temperature", Role = "sensor",
            RegistrationCode = "reg-1", DefaultName = "Sensor 1", ParentName = "hub-1"
        });
        db.UserSensors.Add(new UserSensor { UserId = "user-1", SensorId = 5 });
        db.DiscoveredDevices.Add(new DiscoveredDevice
        {
            DiscoveredBy = "hub-1", Target = "switch-a", Type = "socket", Timestamp = DateTime.UtcNow
        });
        db.AutomationRules.AddRange(
            MakeRule(targetId: 10, sensorId: 5),   // accessible
            MakeRule(targetId: 99, sensorId: 99)    // not accessible
        );
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "user-1", isAdmin: false).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value);
        Assert.Single(rules);
    }

    [Fact]
    public async Task GetRules_UserWithNoAccess_ReturnsEmpty()
    {
        var db = CreateDbContext();
        db.AutomationRules.Add(MakeRule());
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "user-1", isAdmin: false).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value);
        Assert.Empty(rules);
    }

    [Fact]
    public async Task GetRules_EditShareViewer_SeesAccessibleRule()
    {
        // An Edit share of the gateway sensor confers automation access, so the rule is listed.
        var db = CreateDbContext();
        SeedAccessChain(db, "viewer", isOwner: false, permission: SharePermission.Edit);
        db.AutomationRules.AddRange(
            MakeRule(targetId: 10, sensorId: 5),    // accessible via the edit share
            MakeRule(targetId: 99, sensorId: 99));  // unrelated target
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "viewer", isAdmin: false).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value).ToList();
        Assert.Single(rules);
        Assert.Equal(10, rules[0].TargetId);
    }

    [Fact]
    public async Task GetRules_ReadShareViewer_SeesNoRules()
    {
        // A read-only share must not expose the owner's automations.
        var db = CreateDbContext();
        SeedAccessChain(db, "viewer", isOwner: false, permission: SharePermission.Read);
        db.AutomationRules.Add(MakeRule(targetId: 10, sensorId: 5));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "viewer", isAdmin: false).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value);
        Assert.Empty(rules);
    }

    [Fact]
    public async Task GetRules_OwnerWithMultipleRules_ReturnsExactlyAccessibleSet()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "user-1", isOwner: true);
        AddSensor(db, "user-1", sensorId: 7, hub: "hub-9");
        AddSensor(db, "stranger", sensorId: 6, hub: "hub-6");
        db.AutomationRules.AddRange(
            MakeRule(targetId: 10, sensorId: 5),    // own sensor, target switch-a discovered by hub-1
            MakeRule(targetId: 10, sensorId: 7),    // own sensor, same target
            MakeRule(targetId: 99, sensorId: 5),    // own sensor, unknown target, not listed
            MakeRule(targetId: 10, sensorId: 6));   // a stranger's sensor, not listed
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "user-1", isAdmin: false).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value).ToList();
        Assert.Equal(new[] { 5, 7 }, rules.Select(r => r.SensorId).OrderBy(x => x));
    }

    [Fact]
    public async Task GetRules_MixedOwnedAndEditShared_ReturnsExactCrossChainSet()
    {
        // The caller reaches one target switch as the gateway-sensor owner and a second target switch
        // through an Edit share of a different gateway sensor. A third target, reachable only by a
        // stranger, must stay out. The returned set must be exactly the two accessible targets.
        var db = CreateDbContext();

        // Chain A: caller owns sensor 5 on hub-1, which discovered switch-a (id 10).
        db.Switches.Add(new Switch { Id = 10, Name = "switch-a", Type = "socket", Role = "switch" });
        db.Sensors.Add(new Sensor
        {
            Id = 5, Name = "sensor-1", Type = "temperature", Role = "sensor",
            RegistrationCode = "reg-1", DefaultName = "Sensor 1", ParentName = "hub-1"
        });
        db.UserSensors.Add(new UserSensor { UserId = "mix", SensorId = 5, IsOwner = true });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "hub-1", Target = "switch-a", Type = "socket", Timestamp = DateTime.UtcNow });

        // Chain B: caller has an Edit share of sensor 6 on hub-2, which discovered switch-b (id 20).
        db.Switches.Add(new Switch { Id = 20, Name = "switch-b", Type = "socket", Role = "switch" });
        db.Sensors.Add(new Sensor
        {
            Id = 6, Name = "sensor-2", Type = "voltage", Role = "sensor",
            RegistrationCode = "reg-2", DefaultName = "Sensor 2", ParentName = "hub-2"
        });
        db.UserSensors.Add(new UserSensor { UserId = "mix", SensorId = 6, IsOwner = false, Permission = SharePermission.Edit });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "hub-2", Target = "switch-b", Type = "socket", Timestamp = DateTime.UtcNow });

        // Chain C: a stranger owns sensor 7 on hub-3, which discovered switch-c (id 30). Off-limits.
        db.Switches.Add(new Switch { Id = 30, Name = "switch-c", Type = "socket", Role = "switch" });
        db.Sensors.Add(new Sensor
        {
            Id = 7, Name = "sensor-3", Type = "voltage", Role = "sensor",
            RegistrationCode = "reg-3", DefaultName = "Sensor 3", ParentName = "hub-3"
        });
        db.UserSensors.Add(new UserSensor { UserId = "stranger", SensorId = 7, IsOwner = true });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "hub-3", Target = "switch-c", Type = "socket", Timestamp = DateTime.UtcNow });

        db.AutomationRules.AddRange(
            MakeRule(targetId: 10, sensorId: 5),   // accessible via owned chain A
            MakeRule(targetId: 20, sensorId: 6),   // accessible via edit-shared chain B
            MakeRule(targetId: 30, sensorId: 7),   // stranger-only chain C
            MakeRule(targetId: 99, sensorId: 99)); // unknown target
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "mix", isAdmin: false).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value).ToList();
        Assert.Equal(new[] { 10, 20 }, rules.Select(r => r.TargetId).OrderBy(x => x));
    }

    [Fact]
    public async Task CreateRule_AdminUser_ReturnsCreatedRule()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "owner", isOwner: true);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = new CreateAutomationRuleDto
        {
            TargetType = "switch", TargetId = 10, SensorType = "sensor", SensorId = 5,
            Condition = ">", Threshold = 25, Action = "on", IsEnabled = true
        };

        var result = await CreateAutomationController(db, isAdmin: true).CreateRule(dto);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rule = Assert.IsType<AutomationRuleDto>(ok.Value);
        Assert.Equal("on", rule.Action);
        Assert.Equal(25, rule.Threshold);
        Assert.Single(db.AutomationRules);
    }

    private static void SeedAccessChain(ApplicationDbContext db, string userId, bool isOwner, SharePermission permission = SharePermission.Read)
    {
        db.Switches.Add(new Switch { Id = 10, Name = "switch-a", Type = "socket", Role = "switch" });
        db.Sensors.Add(new Sensor
        {
            Id = 5, Name = "sensor-1", Type = "temperature", Role = "sensor",
            RegistrationCode = "reg-1", DefaultName = "Sensor 1", ParentName = "hub-1"
        });
        db.UserSensors.Add(new UserSensor { UserId = userId, SensorId = 5, IsOwner = isOwner, Permission = permission });
        db.DiscoveredDevices.Add(new DiscoveredDevice
        {
            DiscoveredBy = "hub-1", Target = "switch-a", Type = "socket", Timestamp = DateTime.UtcNow
        });
    }

    private static CreateAutomationRuleDto MakeCreateDto() => new()
    {
        TargetType = "switch", TargetId = 10, SensorType = "sensor", SensorId = 5,
        Condition = ">", Threshold = 25, Action = "on", IsEnabled = true
    };

    [Fact]
    public async Task CreateRule_ReadShareViewer_Forbidden()
    {
        // A read-only share must not let the recipient create automations on the owner's garage.
        var db = CreateDbContext();
        SeedAccessChain(db, "viewer", isOwner: false, permission: SharePermission.Read);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "viewer", isAdmin: false).CreateRule(MakeCreateDto());

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Empty(db.AutomationRules);
    }

    [Fact]
    public async Task CreateRule_EditShareViewer_Allowed()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "viewer", isOwner: false, permission: SharePermission.Edit);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, userId: "viewer", isAdmin: false).CreateRule(MakeCreateDto());

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Single(db.AutomationRules);
    }

    [Fact]
    public async Task MarkTriggered_RuleNotFound_ReturnsNotFound()
    {
        var db = CreateDbContext();

        var result = await CreateAutomationController(db, isAdmin: true).MarkTriggered(999);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task MarkTriggered_AdminUser_SetsLastTriggeredAtAndReturnsNoContent()
    {
        var db = CreateDbContext();
        var rule = MakeRule();
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, isAdmin: true).MarkTriggered(rule.Id);

        Assert.IsType<NoContentResult>(result);
        Assert.NotNull(db.AutomationRules.Find(rule.Id)!.LastTriggeredAt);
    }
    [Fact]
    public async Task DeleteRule_ThatEnforcesGargeSecurity_TurnsSecurityOff()
    {
        var db = CreateDbContext();
        SecurityTestData.SeedReady(db);
        GrantRoles(db, SecurityTestData.Owner, RoleNames.GargeSecurity);
        var (security, _, _) = SecurityTestData.BuildService(db);
        await security.SetAsync(SecurityTestData.Owner, SecurityTestData.SensorId, true, TestContext.Current.CancellationToken);
        var rule = db.AutomationRules.Single();
        var controller = CreateAutomationController(db, isAdmin: true, security: security);

        await controller.DeleteRule(rule.Id);

        Assert.False(db.UserSensorSecurities.Single().Enabled);
        Assert.Equal(SecurityMode.LongSleepSeconds, db.SensorSecurityStates.Single().RequestedSleepSeconds);
    }

    [Fact]
    public async Task UpdateRule_FlippedToGreaterThan_TurnsSecurityOff()
    {
        var db = CreateDbContext();
        SecurityTestData.SeedReady(db);
        GrantRoles(db, SecurityTestData.Owner, RoleNames.GargeSecurity);
        var (security, _, _) = SecurityTestData.BuildService(db);
        await security.SetAsync(SecurityTestData.Owner, SecurityTestData.SensorId, true, TestContext.Current.CancellationToken);
        var rule = db.AutomationRules.Single();
        var controller = CreateAutomationController(db, isAdmin: true, security: security);

        await controller.UpdateRule(rule.Id, new UpdateAutomationRuleDto
        {
            TargetType = rule.TargetType,
            TargetId = rule.TargetId,
            SensorType = rule.SensorType,
            SensorId = rule.SensorId,
            Condition = ">",
            Threshold = rule.Threshold,
            Action = rule.Action,
            IsEnabled = true,
        });

        Assert.False(db.UserSensorSecurities.Single().Enabled);
    }

    private static void AddSensor(ApplicationDbContext db, string userId, int sensorId, string hub,
        bool isOwner = true, SharePermission permission = SharePermission.Read)
    {
        if (db.Sensors.Local.All(s => s.Id != sensorId))
        {
            db.Sensors.Add(new Sensor
            {
                Id = sensorId, Name = $"sensor-{sensorId}", Type = "voltage", Role = "sensor",
                RegistrationCode = $"reg-{sensorId}", DefaultName = $"Sensor {sensorId}", ParentName = hub
            });
        }
        db.UserSensors.Add(new UserSensor { UserId = userId, SensorId = sensorId, IsOwner = isOwner, Permission = permission });
    }

    private static void SeedChain(ApplicationDbContext db, string userId, int sensorId, string hub, int switchId, string switchName)
    {
        AddSensor(db, userId, sensorId, hub);
        db.Switches.Add(new Switch { Id = switchId, Name = switchName, Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = hub, Target = switchName, Type = "socket", Timestamp = DateTime.UtcNow });
    }

    private const int OtherSensorId = 8;

    // The caller owns sensor 5, whose hub discovered switch 10. Sensor 8 belongs to someone else.
    private ApplicationDbContext SeedCallerAndOtherOwner()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "user-1", isOwner: true);
        AddSensor(db, "other", OtherSensorId, "hub-8");
        return db;
    }

    private static UpdateAutomationRuleDto MakeUpdateDto(int sensorId) => new()
    {
        TargetType = "switch", TargetId = 10, SensorType = "sensor", SensorId = sensorId,
        Condition = "<", Threshold = 12.4, Action = "on", IsEnabled = true
    };

    [Fact]
    public async Task CreateRule_SensorTheCallerCannotEdit_Forbidden()
    {
        var db = SeedCallerAndOtherOwner();
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var security = new Mock<ISecurityModeService>();
        var dto = MakeCreateDto();
        dto.SensorId = OtherSensorId;

        var result = await CreateAutomationController(db, security: security.Object).CreateRule(dto);

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Empty(db.AutomationRules);
        security.Verify(s => s.ReconcileSensorAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateRule_ReadShareOfTheSensor_Forbidden()
    {
        // A read-only share lets the caller see the sensor, not drive a socket from it.
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "user-1", OtherSensorId, "hub-8", isOwner: false, permission: SharePermission.Read);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = MakeCreateDto();
        dto.SensorId = OtherSensorId;

        var result = await CreateAutomationController(db).CreateRule(dto);

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Empty(db.AutomationRules);
    }

    [Fact]
    public async Task CreateRule_EditShareOfTheSensor_Allowed()
    {
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "user-1", OtherSensorId, "hub-8", isOwner: false, permission: SharePermission.Edit);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = MakeCreateDto();
        dto.SensorId = OtherSensorId;

        var result = await CreateAutomationController(db).CreateRule(dto);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(OtherSensorId, db.AutomationRules.Single().SensorId);
    }

    [Fact]
    public async Task CreateRule_OwnSensorOnAnotherDevice_Allowed()
    {
        // A battery sensor on one device can drive a socket that the caller's other device discovered.
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "user-1", 9, "hub-9");
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = MakeCreateDto();
        dto.SensorId = 9;

        var result = await CreateAutomationController(db).CreateRule(dto);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(9, db.AutomationRules.Single().SensorId);
    }

    [Fact]
    public async Task UpdateRule_ToASensorTheCallerCannotEdit_Forbidden()
    {
        var db = SeedCallerAndOtherOwner();
        var rule = MakeRule(targetId: 10, sensorId: 5);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).UpdateRule(rule.Id, MakeUpdateDto(OtherSensorId));

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Equal(5, db.AutomationRules.Single().SensorId);
    }

    [Fact]
    public async Task UpdateRule_SavedRuleOnASensorTheCallerCannotEdit_NotFound()
    {
        // A rule saved before the sensor check existed must not stay editable by keeping its sensor.
        var db = SeedCallerAndOtherOwner();
        var rule = MakeRule(targetId: 10, sensorId: OtherSensorId);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).UpdateRule(rule.Id, MakeUpdateDto(OtherSensorId));

        Assert.IsType<NotFoundResult>(result.Result);
        Assert.Equal(20, db.AutomationRules.Single().Threshold);
    }

    [Fact]
    public async Task DeleteRule_RuleOnASensorTheCallerCannotEdit_NotFound()
    {
        var db = SeedCallerAndOtherOwner();
        var rule = MakeRule(targetId: 10, sensorId: OtherSensorId);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).DeleteRule(rule.Id);

        Assert.IsType<NotFoundResult>(result);
        Assert.Single(db.AutomationRules);
    }

    [Fact]
    public async Task GetRules_RuleOnASensorTheCallerCannotEdit_NotListed()
    {
        var db = SeedCallerAndOtherOwner();
        db.AutomationRules.AddRange(
            MakeRule(targetId: 10, sensorId: 5),
            MakeRule(targetId: 10, sensorId: OtherSensorId));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value).ToList();
        Assert.Equal(5, Assert.Single(rules).SensorId);
    }

    [Fact]
    public async Task GetRules_AdminUser_LeavesOutRulesThatCannotRun()
    {
        // The operator reads this list as an admin and runs every rule in it.
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "friend", 9, "hub-9");
        AddSensor(db, "user-1", 9, "hub-9", isOwner: false, permission: SharePermission.Edit);
        db.AutomationRules.AddRange(
            MakeRule(targetId: 10, sensorId: 5),               // the caller's own sensor
            MakeRule(targetId: 10, sensorId: 9),               // a sensor shared with the caller for editing
            MakeRule(targetId: 10, sensorId: OtherSensorId));  // a sensor the socket's owner cannot edit
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, isAdmin: true).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value);
        Assert.Equal(new[] { 5, 9 }, rules.Select(r => r.SensorId).OrderBy(x => x));
    }

    // The socket's owner shared their gateway sensor 5 with the caller for editing, the caller saved a rule
    // from their own battery sensor 9 to socket 10, and the share was later removed.
    private ApplicationDbContext SeedRuleAfterShareRemoved(out AutomationRule rule)
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "owner", isOwner: true);
        AddSensor(db, "user-1", 9, "hub-9");
        rule = MakeRule(targetId: 10, sensorId: 9);
        db.AutomationRules.Add(rule);
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task ShareRemoved_RuleIsNoLongerListed()
    {
        var db = SeedRuleAfterShareRemoved(out _);

        var result = await CreateAutomationController(db).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value));
    }

    [Fact]
    public async Task ShareRemoved_RuleCanNoLongerBeTriggeredOrTimed()
    {
        var db = SeedRuleAfterShareRemoved(out var rule);
        var controller = CreateAutomationController(db);

        Assert.IsType<NotFoundResult>(await controller.MarkTriggered(rule.Id));
        Assert.IsType<NotFoundResult>(await controller.TimerStart(rule.Id));
        Assert.Null(db.AutomationRules.Single().LastTriggeredAt);
        Assert.Null(db.AutomationRules.Single().TimerActivatedAt);
    }

    [Fact]
    public async Task ShareRemoved_AdminCanDeleteTheRule()
    {
        var db = SeedRuleAfterShareRemoved(out var rule);

        var result = await CreateAutomationController(db, userId: "admin", isAdmin: true).DeleteRule(rule.Id);

        Assert.IsType<NoContentResult>(result);
        Assert.Empty(db.AutomationRules);
    }

    [Fact]
    public async Task ShareRemoved_RuleCannotBeChangedClearedOrDeleted()
    {
        var db = SeedRuleAfterShareRemoved(out var rule);
        var started = DateTime.UtcNow.AddMinutes(-5);
        rule.TimerActivatedAt = started;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var controller = CreateAutomationController(db);

        Assert.IsType<NotFoundResult>((await controller.UpdateRule(rule.Id, MakeUpdateDto(9))).Result);
        Assert.IsType<NotFoundResult>(await controller.TimerClear(rule.Id));
        Assert.IsType<NotFoundResult>(await controller.DeleteRule(rule.Id));
        var saved = db.AutomationRules.Single();
        Assert.Equal(20, saved.Threshold);
        Assert.Equal(started, saved.TimerActivatedAt);
    }

    [Fact]
    public async Task UpdateRule_ToASocketTheCallerCannotReach_Forbidden()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "user-1", isOwner: true);
        SeedChain(db, "stranger", sensorId: 6, hub: "hub-2", switchId: 20, switchName: "switch-b");
        var rule = MakeRule(targetId: 10, sensorId: 5);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = MakeUpdateDto(5);
        dto.TargetId = 20;

        var result = await CreateAutomationController(db).UpdateRule(rule.Id, dto);

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Equal(10, db.AutomationRules.Single().TargetId);
    }

    [Fact]
    public async Task SensorOwnershipMoved_RuleFollowsTheSensorAndStopsRunning()
    {
        // The caller saved a rule from battery sensor 9 to their socket 10, then sold sensor 9.
        var db = CreateDbContext();
        SeedAccessChain(db, "user-1", isOwner: true);
        AddSensor(db, "buyer", 9, "hub-9");
        var rule = MakeRule(targetId: 10, sensorId: 9);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;

        var sellerList = Assert.IsType<OkObjectResult>((await CreateAutomationController(db).GetRules(ct)).Result);
        var buyerList = Assert.IsType<OkObjectResult>((await CreateAutomationController(db, userId: "buyer").GetRules(ct)).Result);
        var feed = Assert.IsType<OkObjectResult>((await CreateAutomationController(db, isAdmin: true).GetRules(ct)).Result);

        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(sellerList.Value));
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(buyerList.Value));
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(feed.Value));
        Assert.IsType<NotFoundResult>(await CreateAutomationController(db).DeleteRule(rule.Id));
    }

    // The owner holds gateway sensor 5, which found socket 10, and battery sensor 9. The caller has Read on
    // sensor 5 and Edit on sensor 9.
    private ApplicationDbContext SeedEditOnSensorReadOnGateway()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "owner", isOwner: true);
        db.UserSensors.Add(new UserSensor { UserId = "user-1", SensorId = 5, IsOwner = false, Permission = SharePermission.Read });
        AddSensor(db, "owner", 9, "hub-9");
        AddSensor(db, "user-1", 9, "hub-9", isOwner: false, permission: SharePermission.Edit);
        return db;
    }

    [Fact]
    public async Task EditOnSensorReadOnGateway_CreateForbidden()
    {
        var db = SeedEditOnSensorReadOnGateway();
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = MakeCreateDto();
        dto.SensorId = 9;

        var result = await CreateAutomationController(db).CreateRule(dto);

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Empty(db.AutomationRules);
    }

    [Fact]
    public async Task EditOnSensorReadOnGateway_UpdateOntoThatSocketForbidden()
    {
        var db = SeedEditOnSensorReadOnGateway();
        SeedChain(db, "user-1", sensorId: 6, hub: "hub-2", switchId: 20, switchName: "switch-b");
        var rule = MakeRule(targetId: 20, sensorId: 9);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).UpdateRule(rule.Id, MakeUpdateDto(9));

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Equal(20, db.AutomationRules.Single().TargetId);
    }

    [Fact]
    public async Task EditOnSensorReadOnGateway_OwnersRuleIsNotListed()
    {
        var db = SeedEditOnSensorReadOnGateway();
        db.AutomationRules.Add(MakeRule(targetId: 10, sensorId: 9));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value));
    }

    [Fact]
    public async Task EditOnSensorReadOnGateway_OwnersRuleCannotBeChangedClearedOrDeleted()
    {
        var db = SeedEditOnSensorReadOnGateway();
        var started = DateTime.UtcNow.AddMinutes(-5);
        var rule = MakeRule(targetId: 10, sensorId: 9);
        rule.TimerActivatedAt = started;
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var controller = CreateAutomationController(db);

        Assert.IsType<NotFoundResult>((await controller.UpdateRule(rule.Id, MakeUpdateDto(9))).Result);
        Assert.IsType<NotFoundResult>(await controller.TimerClear(rule.Id));
        Assert.IsType<NotFoundResult>(await controller.DeleteRule(rule.Id));
        var saved = db.AutomationRules.Single();
        Assert.Equal(20, saved.Threshold);
        Assert.Equal(started, saved.TimerActivatedAt);
    }

    [Fact]
    public async Task EditOnSensorReadOnGateway_CannotRebindTheOwnersSocketToOwnSensor()
    {
        var db = SeedEditOnSensorReadOnGateway();
        AddSensor(db, "user-1", 7, "hub-7");
        var rule = MakeRule(targetId: 10, sensorId: 9);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db).UpdateRule(rule.Id, MakeUpdateDto(7));

        Assert.IsType<NotFoundResult>(result.Result);
        Assert.Equal(9, db.AutomationRules.Single().SensorId);
    }

    [Theory]
    [InlineData(SharePermission.Read, false)]
    [InlineData(SharePermission.Edit, true)]
    public async Task AdminFeed_SplitChain_RunsOnlyWhenTheSocketOwnerCanEditTheSensor(SharePermission permission, bool runs)
    {
        // The socket's owner holds the gateway, someone else owns the battery sensor and shares it.
        var db = CreateDbContext();
        SeedAccessChain(db, "owner", isOwner: true);
        AddSensor(db, "battery-owner", 9, "hub-9");
        AddSensor(db, "owner", 9, "hub-9", isOwner: false, permission: permission);
        db.AutomationRules.Add(MakeRule(targetId: 10, sensorId: 9));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, isAdmin: true).GetRules(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(runs ? 1 : 0, Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value).Count());
    }

    [Fact]
    public async Task ReadSharee_CannotTriggerStartOrClearTheTimer()
    {
        var db = CreateDbContext();
        SeedAccessChain(db, "user-1", isOwner: false, permission: SharePermission.Read);
        db.UserSensors.Add(new UserSensor { UserId = "owner", SensorId = 5, IsOwner = true });
        var started = DateTime.UtcNow.AddMinutes(-5);
        var rule = MakeRule(targetId: 10, sensorId: 5);
        rule.TimerActivatedAt = started;
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var controller = CreateAutomationController(db);

        Assert.IsType<NotFoundResult>(await controller.MarkTriggered(rule.Id));
        Assert.IsType<NotFoundResult>(await controller.TimerStart(rule.Id));
        Assert.IsType<NotFoundResult>(await controller.TimerClear(rule.Id));
        Assert.Null(db.AutomationRules.Single().LastTriggeredAt);
        Assert.Equal(started, db.AutomationRules.Single().TimerActivatedAt);
    }

    [Fact]
    public async Task CreateRule_AdminUser_RuleThatCannotRun_Unprocessable()
    {
        var db = SeedCallerAndOtherOwner();
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var dto = MakeCreateDto();
        dto.SensorId = OtherSensorId;

        var result = await CreateAutomationController(db, isAdmin: true).CreateRule(dto);

        Assert.IsType<UnprocessableEntityObjectResult>(result.Result);
        Assert.Empty(db.AutomationRules);
    }

    [Fact]
    public async Task UpdateRule_AdminUser_ChangeThatCannotRun_Unprocessable()
    {
        var db = SeedCallerAndOtherOwner();
        var rule = MakeRule(targetId: 10, sensorId: 5);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAutomationController(db, isAdmin: true).UpdateRule(rule.Id, MakeUpdateDto(OtherSensorId));

        Assert.IsType<UnprocessableEntityObjectResult>(result.Result);
        Assert.Equal(5, db.AutomationRules.Single().SensorId);
    }

    [Fact]
    public async Task RuleOnASensorTheCallerCannotEdit_CannotBeTriggeredOrTimed()
    {
        // The caller reaches the socket but not the rule's sensor.
        var db = SeedCallerAndOtherOwner();
        var rule = MakeRule(targetId: 10, sensorId: OtherSensorId);
        db.AutomationRules.Add(rule);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var controller = CreateAutomationController(db);

        Assert.IsType<NotFoundResult>(await controller.MarkTriggered(rule.Id));
        Assert.IsType<NotFoundResult>(await controller.TimerStart(rule.Id));
        Assert.Null(db.AutomationRules.Single().LastTriggeredAt);
        Assert.Null(db.AutomationRules.Single().TimerActivatedAt);
    }

    private static garge_api.Controllers.AutomationController CreateControllerInRole(ApplicationDbContext db, string role)
    {
        var controller = CreateAutomationController(db, userId: "staff");
        controller.ControllerContext.HttpContext.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(System.Security.Claims.ClaimTypes.NameIdentifier, "staff"), new(System.Security.Claims.ClaimTypes.Role, role)], "Test"));
        return controller;
    }

    // Rule on sensor 5 can run. Rule on sensor 8 cannot: its owner cannot edit the socket's gateway.
    private ApplicationDbContext SeedRunnableAndStaleRule()
    {
        var db = SeedCallerAndOtherOwner();
        db.AutomationRules.AddRange(MakeRule(targetId: 10, sensorId: 5), MakeRule(targetId: 10, sensorId: OtherSensorId));
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task GetRules_AdminAsksForRulesThatCannotRun_GetsAllMarked()
    {
        var db = SeedRunnableAndStaleRule();

        var result = await CreateControllerInRole(db, RoleNames.Admin).GetRules(TestContext.Current.CancellationToken, includeNotRunnable: true);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rules = Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value);
        Assert.Equal(new[] { (5, true), (OtherSensorId, false) }, rules.Select(r => (r.SensorId, r.Runnable)).OrderBy(x => x.SensorId));
    }

    [Fact]
    public async Task GetRules_AutomationAdminAsksForRulesThatCannotRun_GetsTheRunnableFeed()
    {
        var db = SeedRunnableAndStaleRule();

        var result = await CreateControllerInRole(db, RoleNames.AutomationAdmin).GetRules(TestContext.Current.CancellationToken, includeNotRunnable: true);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rule = Assert.Single(Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value));
        Assert.Equal((5, true), (rule.SensorId, rule.Runnable));
    }

    private static void TurnOff(ApplicationDbContext db, string userId, int sensorId)
    {
        db.SaveChanges();
        db.UserSensors.Single(us => us.UserId == userId && us.SensorId == sensorId).SuspendedAt = DateTime.UtcNow;
        db.SaveChanges();
    }

    private static async Task<List<AutomationRuleDto>> ListAsync(garge_api.Controllers.AutomationController controller, bool includeNotRunnable = false)
    {
        var result = await controller.GetRules(TestContext.Current.CancellationToken, includeNotRunnable);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        return Assert.IsAssignableFrom<IEnumerable<AutomationRuleDto>>(ok.Value).ToList();
    }

    // The caller owns gateway sensor 5, whose hub found socket 10, and battery sensor 9 on another hub. Both
    // sensors have a rule to socket 10.
    private ApplicationDbContext SeedTwoRulesOfOneOwner()
    {
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "user-1", 9, "hub-9");
        db.AutomationRules.AddRange(MakeRule(targetId: 10, sensorId: 5), MakeRule(targetId: 10, sensorId: 9));
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task AdminFeed_RuleSensorTurnedOff_RuleLeavesTheFeed()
    {
        var db = SeedTwoRulesOfOneOwner();
        TurnOff(db, "user-1", 9);

        var rules = await ListAsync(CreateAutomationController(db, isAdmin: true));

        Assert.Equal(new[] { 5 }, rules.Select(r => r.SensorId));
    }

    [Fact]
    public async Task AdminFeed_SensorThatFoundTheSocketTurnedOff_RuleLeavesTheFeed()
    {
        var db = SeedTwoRulesOfOneOwner();
        TurnOff(db, "user-1", 5);

        Assert.Empty(await ListAsync(CreateAutomationController(db, isAdmin: true)));
    }

    [Fact]
    public async Task AdminFeed_OwnerTurnsOffASharedSensor_EditShareStopsRunningTheRule()
    {
        // A friend shares battery sensor 9 with the caller for editing, and the caller's rule charges it from
        // socket 10. The friend turning sensor 9 off stops the rule, or a sensor nobody pays for keeps working.
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "friend", 9, "hub-9");
        AddSensor(db, "user-1", 9, "hub-9", isOwner: false, permission: SharePermission.Edit);
        db.AutomationRules.Add(MakeRule(targetId: 10, sensorId: 9));
        db.SaveChanges();
        Assert.Single(await ListAsync(CreateAutomationController(db, isAdmin: true)));

        TurnOff(db, "friend", 9);

        Assert.Empty(await ListAsync(CreateAutomationController(db, isAdmin: true)));
    }

    [Fact]
    public async Task AdminFeed_OneOfTwoOwnersTurnsTheSensorOff_TheirRuleStops()
    {
        // Sensor 9 has two owners. Only the caller reaches socket 10, so only the caller's sensor being on counts.
        var db = SeedCallerAndOtherOwner();
        AddSensor(db, "user-1", 9, "hub-9");
        AddSensor(db, "co-owner", 9, "hub-9");
        db.AutomationRules.Add(MakeRule(targetId: 10, sensorId: 9));
        db.SaveChanges();

        TurnOff(db, "user-1", 9);

        Assert.Empty(await ListAsync(CreateAutomationController(db, isAdmin: true)));
    }

    [Fact]
    public async Task GetRules_AdminAsksForRulesThatCannotRun_TurnedOffSensorMarkedNotRunnable()
    {
        var db = SeedTwoRulesOfOneOwner();
        TurnOff(db, "user-1", 9);

        var rules = await ListAsync(CreateControllerInRole(db, RoleNames.Admin), includeNotRunnable: true);

        Assert.Equal(new[] { (5, true), (9, false) }, rules.Select(r => (r.SensorId, r.Runnable)).OrderBy(x => x.SensorId));
    }

    [Fact]
    public async Task GetRules_OwnerTurnedASensorOff_StillSeesTheRuleMarkedNotRunnable()
    {
        var db = SeedTwoRulesOfOneOwner();
        TurnOff(db, "user-1", 9);

        var rules = await ListAsync(CreateAutomationController(db));

        Assert.Equal(new[] { (5, true), (9, false) }, rules.Select(r => (r.SensorId, r.Runnable)).OrderBy(x => x.SensorId));
    }

    [Fact]
    public async Task SensorTurnedOff_OwnerCanStillChangeAndDeleteTheRule()
    {
        var db = SeedTwoRulesOfOneOwner();
        TurnOff(db, "user-1", 9);
        var rule = db.AutomationRules.Single(r => r.SensorId == 9);
        var controller = CreateAutomationController(db);

        var updated = await controller.UpdateRule(rule.Id, MakeUpdateDto(9));

        var dto = Assert.IsType<AutomationRuleDto>(Assert.IsType<OkObjectResult>(updated.Result).Value);
        Assert.False(dto.Runnable);
        Assert.Equal(12.4, db.AutomationRules.Single(r => r.Id == rule.Id).Threshold);
        Assert.IsType<NoContentResult>(await controller.DeleteRule(rule.Id));
        Assert.DoesNotContain(db.AutomationRules, r => r.Id == rule.Id);
    }

    [Fact]
    public async Task CreateRule_OnATurnedOffSensor_SavedButNotRunnable()
    {
        var db = SeedCallerAndOtherOwner();
        TurnOff(db, "user-1", 5);

        var result = await CreateAutomationController(db).CreateRule(MakeCreateDto());

        var dto = Assert.IsType<AutomationRuleDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.False(dto.Runnable);
        Assert.Single(db.AutomationRules);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimerStart_RuleOnATurnedOffSensor_RefusedSoTheOperatorLeavesTheSocketOff(bool isAdmin)
    {
        var db = SeedTwoRulesOfOneOwner();
        var running = db.AutomationRules.Single(r => r.SensorId == 5);
        var stopped = db.AutomationRules.Single(r => r.SensorId == 9);
        TurnOff(db, "user-1", 9);
        var controller = CreateAutomationController(db, isAdmin: isAdmin);

        Assert.IsType<NoContentResult>(await controller.TimerStart(running.Id));
        Assert.IsType<ConflictObjectResult>(await controller.TimerStart(stopped.Id));
        Assert.Null(db.AutomationRules.Single(r => r.Id == stopped.Id).TimerActivatedAt);
    }

    [Fact]
    public async Task AdminFeed_TimerRunningWhenTheSensorIsTurnedOff_StaysUntilTheOperatorClearsIt()
    {
        // Rule 9 is timed and its timer started while it could run. A stale timer on an untimed rule never counts.
        var db = SeedTwoRulesOfOneOwner();
        var timed = db.AutomationRules.Single(r => r.SensorId == 9);
        timed.TimerDurationHours = 2;
        AddSensor(db, "user-1", 7, "hub-7");
        var untimed = MakeRule(targetId: 10, sensorId: 7);
        untimed.TimerActivatedAt = DateTime.UtcNow;
        db.AutomationRules.Add(untimed);
        db.SaveChanges();
        Assert.IsType<NoContentResult>(await CreateAutomationController(db).TimerStart(timed.Id));
        var operatorController = CreateControllerInRole(db, RoleNames.AutomationAdmin);
        // While it can run, the rule is listed once.
        Assert.Equal(new[] { 5, 7, 9 }, (await ListAsync(operatorController)).Select(r => r.SensorId).OrderBy(x => x));
        TurnOff(db, "user-1", 9);
        TurnOff(db, "user-1", 7);

        var feed = await ListAsync(operatorController);

        Assert.Equal(new[] { (5, true), (9, false) }, feed.Select(r => (r.SensorId, r.Runnable)).OrderBy(x => x.SensorId));
        Assert.IsType<ConflictObjectResult>(await operatorController.TimerStart(timed.Id));
        Assert.IsType<NoContentResult>(await operatorController.TimerClear(timed.Id));
        Assert.Equal(new[] { 5 }, (await ListAsync(operatorController)).Select(r => r.SensorId));
    }

    private static void RunTimer(AutomationRule rule, DateTime startedAt)
    {
        rule.TimerDurationHours = 2;
        rule.TimerActivatedAt = startedAt;
    }

    [Fact]
    public async Task AdminFeed_ExpiredTimerOnATurnedOffSensor_StaysSoTheOperatorTurnsTheSocketOff()
    {
        var db = SeedTwoRulesOfOneOwner();
        RunTimer(db.AutomationRules.Single(r => r.SensorId == 9), DateTime.UtcNow.AddHours(-3));
        db.SaveChanges();
        TurnOff(db, "user-1", 9);

        var feed = await ListAsync(CreateControllerInRole(db, RoleNames.AutomationAdmin));

        Assert.Equal(new[] { (5, true), (9, false) }, feed.Select(r => (r.SensorId, r.Runnable)).OrderBy(x => x.SensorId));
    }

    [Fact]
    public async Task AdminFeed_TimerOnARuleWhoseShareWasRemoved_IsLeftOut()
    {
        var db = SeedRuleAfterShareRemoved(out var rule);
        RunTimer(rule, DateTime.UtcNow);
        db.SaveChanges();

        Assert.Empty(await ListAsync(CreateControllerInRole(db, RoleNames.AutomationAdmin)));
    }

    [Fact]
    public async Task AdminFeed_TimerOnARuleWhoseSensorWasSold_IsLeftOut()
    {
        // The caller saved a timed rule from battery sensor 9 to their socket 10, then sold sensor 9.
        var db = CreateDbContext();
        SeedAccessChain(db, "user-1", isOwner: true);
        AddSensor(db, "buyer", 9, "hub-9");
        var rule = MakeRule(targetId: 10, sensorId: 9);
        RunTimer(rule, DateTime.UtcNow);
        db.AutomationRules.Add(rule);
        db.SaveChanges();

        Assert.Empty(await ListAsync(CreateControllerInRole(db, RoleNames.AutomationAdmin)));
    }

    [Fact]
    public async Task AdminFeed_TimerOnARuleWhoseEndsAreEditedByTwoUsers_IsLeftOutWhenTheSensorIsTurnedOff()
    {
        // "socket-owner" owns gateway sensor 5, which found socket 10. "battery-owner" owns battery sensor 9.
        // No one user edits both ends.
        var db = CreateDbContext();
        SeedAccessChain(db, "socket-owner", isOwner: true);
        AddSensor(db, "battery-owner", 9, "hub-9");
        var rule = MakeRule(targetId: 10, sensorId: 9);
        RunTimer(rule, DateTime.UtcNow);
        db.AutomationRules.Add(rule);
        db.SaveChanges();
        TurnOff(db, "battery-owner", 9);

        Assert.Empty(await ListAsync(CreateControllerInRole(db, RoleNames.AutomationAdmin)));
    }
}
