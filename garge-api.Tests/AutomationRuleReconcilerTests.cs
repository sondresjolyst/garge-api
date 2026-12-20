using garge_api.Models;
using garge_api.Models.Automation;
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

public class AutomationRuleReconcilerTests : ControllerTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Gateway sensor 1 on "gw" found socket 10. Battery sensors 8 and 9 have charging rules to it.
    private static void SeedRules(ApplicationDbContext db)
    {
        db.Sensors.Add(new Sensor { Id = 1, Name = "gw_temp", Type = "temperature", Role = "sensor", RegistrationCode = "rc1", DefaultName = "Gateway", ParentName = "gw" });
        db.Switches.Add(new Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = DateTime.UtcNow });
        foreach (var sensorId in new[] { 8, 9 })
            db.AutomationRules.Add(new AutomationRule
            {
                TargetType = "socket", TargetId = 10, SensorType = "voltage", SensorId = sensorId,
                Condition = "<", Threshold = 12.4, Action = "on"
            });
    }

    [Fact]
    public async Task ReconcileRulesTouching_QueryFails_DoesNotThrow()
    {
        var db = CreateDbContext();
        await db.DisposeAsync();
        var reconciler = new AutomationRuleReconciler(db, Mock.Of<IServiceScopeFactory>(), NullLogger<AutomationRuleReconciler>.Instance);

        await reconciler.ReconcileRulesTouchingAsync([1], Ct);
    }

    [Fact]
    public async Task ReconcileRulesTouching_FailedReconcile_NextStillRunsAndSavesNothingOfIt()
    {
        var dbName = Guid.NewGuid().ToString();
        var db = CreateDbContext(dbName);
        SeedRules(db);
        await db.SaveChangesAsync(Ct);
        var nextRan = false;
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateDbContext(dbName));
        services.AddScoped<ISecurityModeService>(sp =>
        {
            // Sensor 8 changes its context and then fails. Sensor 9 saves its own context.
            var scoped = sp.GetRequiredService<ApplicationDbContext>();
            var security = new Mock<ISecurityModeService>();
            security.Setup(s => s.ReconcileSensorAsync(8, It.IsAny<CancellationToken>()))
                .Callback(() => scoped.UserSensorSecurities.Add(new UserSensorSecurity { UserId = "half-done", SensorId = 8, Enabled = true }))
                .ThrowsAsync(new InvalidOperationException("reconcile failed"));
            security.Setup(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()))
                .Callback(() => nextRan = true)
                .Returns(() => scoped.SaveChangesAsync(Ct));
            return security.Object;
        });
        var reconciler = new AutomationRuleReconciler(db, services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AutomationRuleReconciler>.Instance);

        await reconciler.ReconcileRulesTouchingAsync([1], Ct);

        Assert.True(nextRan);
        using var check = CreateDbContext(dbName);
        Assert.Empty(check.UserSensorSecurities);
    }

    [Fact]
    public async Task DeletingAnAccount_ReconcilesRulesThatReliedOnItsSensors()
        => await DeleteAccountAsync(reconcileFails: false);

    [Fact]
    public async Task DeletingAnAccount_ReconcileFails_DeletionAndLaterHandlersStillComplete()
        => await DeleteAccountAsync(reconcileFails: true);

    private sealed class RecordingHandler : IAccountDeletedHandler<User>
    {
        public bool Ran { get; private set; }
        public Task OnDeletedAsync(User user, CancellationToken cancellationToken) { Ran = true; return Task.CompletedTask; }
    }

    private async Task DeleteAccountAsync(bool reconcileFails)
    {
        // The deleted user owns gateway sensor 1, whose device found the socket that rules from sensors 8 and 9 switch.
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        services.AddIdentityCore<User>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddAppKitAccounts<User, ApplicationDbContext>();
        services.AddScoped<IAnonymizationService, AnonymizationService>();
        services.AddSingleton(new Mock<IDeviceOwnershipService>().Object);
        var security = new Mock<ISecurityModeService>();
        if (reconcileFails)
            security.Setup(s => s.ReconcileSensorAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("reconcile failed"));
        services.AddSingleton(security.Object);
        var later = new RecordingHandler();
        services.AddScoped<IAutomationRuleReconciler, AutomationRuleReconciler>();
        services.AddScoped<AccountRuleReconcile>();
        services.AddScoped<IAccountDataEraser<User>>(sp => sp.GetRequiredService<AccountRuleReconcile>());
        services.AddScoped<IAccountDataEraser<User>, AccountDataEraser>();
        services.AddScoped<IAccountDeletedHandler<User>>(sp => sp.GetRequiredService<AccountRuleReconcile>());
        services.AddSingleton<IAccountDeletedHandler<User>>(later);
        using var provider = services.BuildServiceProvider();

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Users.Add(new User { Id = "user-1", UserName = "user-1", Email = "user-1@example.com", FirstName = "Test", LastName = "User" });
            SeedRules(db);
            db.UserSensors.Add(new UserSensor { UserId = "user-1", SensorId = 1, IsOwner = true });
            await db.SaveChangesAsync(Ct);
        }

        using (var scope = provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await users.FindByIdAsync("user-1");
            await scope.ServiceProvider.GetRequiredService<IAccountDeleter<User>>().DeleteAsync(user!, Ct);
        }

        security.Verify(s => s.ReconcileSensorAsync(8, It.IsAny<CancellationToken>()), Times.Once);
        security.Verify(s => s.ReconcileSensorAsync(9, It.IsAny<CancellationToken>()), Times.Once);
        Assert.True(later.Ran);
        using var check = provider.CreateScope();
        Assert.True(check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.Single().IsDeleted);
    }
}
