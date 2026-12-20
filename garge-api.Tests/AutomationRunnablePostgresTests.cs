using garge_api.Dtos.Automation;
using garge_api.Models;
using garge_api.Models.Automation;
using garge_api.Models.Mqtt;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
}
