using garge_api.Constants;
using garge_api.Controllers;
using garge_api.Dtos.Subscription;
using Microsoft.AspNetCore.Http;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Text.Json;
using Xunit;

namespace garge_api.Tests;

public class SubscriptionsControllerTests : ControllerTestBase
{
    private static Mock<IVippsService> MockVipps()
    {
        return new Mock<IVippsService>();
    }

    private static Mock<IAppSettingsCache> MockSettingsCache(AppSettings? settings = null)
    {
        var m = new Mock<IAppSettingsCache>();
        m.Setup(c => c.GetAsync()).ReturnsAsync(settings ?? new AppSettings { Id = 1 });
        return m;
    }

    private static IOptions<AppOptions> AppOpts() => Options.Create(new AppOptions
    {
        FrontendBaseUrl = "https://www.garge.no",
        ApiBaseUrl = "https://garge-api.prod.tumogroup.com"
    });

    private SubscriptionsController CreateController(
        ApplicationDbContext db, string userId = "user-1",
        Mock<IVippsService>? vipps = null, AppSettings? settings = null,
        IInvoiceService? invoice = null)
    {
        var ctrl = new SubscriptionsController(
            db, (vipps ?? MockVipps()).Object,
            invoice ?? new Mock<IInvoiceService>().Object,
            MockSettingsCache(settings).Object,
            AppOpts(),
            MockMapper.Object,
            NullLogger<SubscriptionsController>.Instance);
        ctrl.ControllerContext = MakeControllerContext(userId);
        return ctrl;
    }

    /// <summary>A delivery to the subscription webhook, handled by <see cref="SubscriptionWebhookHandler"/> with these services.</summary>
    private static VippsWebhookCall CreateWebhook(
        ApplicationDbContext db,
        Mock<IVippsService>? vipps = null, AppSettings? settings = null,
        IInvoiceService? invoice = null, ISubscriptionEmailService? subEmail = null, ISecurityNotifier? notifier = null)
    {
        var vippsService = (vipps ?? MockVipps()).Object;
        var invoiceService = invoice ?? new Mock<IInvoiceService>().Object;
        var email = subEmail ?? new Mock<ISubscriptionEmailService>().Object;
        var push = new Mock<IWebPushService>();
        push.Setup(p => p.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return new VippsWebhookCall(db, GargeVippsWebhooks.SubscriptionSlot, settings, services =>
        {
            services.AddSingleton(vippsService);
            services.AddSingleton(invoiceService);
            services.AddSingleton(email);
            services.AddSingleton(push.Object);
            services.AddSingleton(notifier ?? new Mock<ISecurityNotifier>().Object);
        });
    }

    [Theory]
    [InlineData("recurring.agreement-activated.v1", SubscriptionStatus.Active)]
    [InlineData("recurring.agreement-stopped.v1",   SubscriptionStatus.Stopped)]
    [InlineData("recurring.agreement-expired.v1",   SubscriptionStatus.Expired)]
    [InlineData("recurring.agreement-rejected.v1",  SubscriptionStatus.Stopped)]
    [InlineData("unknown.event.v1",                 SubscriptionStatus.Pending)]
    public async Task Webhook_KnownEventTypes_UpdatesStatusCorrectly(
        string eventType, SubscriptionStatus expected)
    {
        using var db = CreateDbContext();
        await db.AppSettings.AddAsync(new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" }, TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1",
            ProductId = 1,
            VippsAgreementId = "agr_test",
            Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new VippsRecurringEvent
        {
            AgreementId = "agr_test",
            Msn = "msn-prod",
            EventId = $"evt-{eventType}",
            EventType = eventType,
            Occurred = DateTime.UtcNow
        };
        var body = JsonSerializer.Serialize(payload);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, body);

        var result = await ctrl.Webhook();

        Assert.Equal(200, result);
        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected, updated.Status);
    }

    private static async Task<Invoice> SeedChargeInvoiceAsync(ApplicationDbContext db, int amount = 29900, int refunded = 0, string? chargeId = "chr-77")
    {
        db.Products.Add(new Product { Id = 41, Name = "Garge Basic", PriceInOre = 29900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true });
        var sub = new Subscription { UserId = "user-1", ProductId = 41, VippsAgreementId = "agr_refund", Status = SubscriptionStatus.Active, IsTest = true };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync();
        var invoice = new Invoice { SubscriptionId = sub.Id, VippsChargeId = chargeId, AmountInOre = amount, RefundedInOre = refunded, IssuedAt = DateTime.UtcNow, PdfData = [1] };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice;
    }

    [Fact]
    public async Task RefundCharge_WithoutAnAmount_RefundsWhatIsLeft_AndCreditsIt()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db, refunded: 9900);
        var vipps = MockVipps();
        var invoice = new Mock<IInvoiceService>();
        invoice.Setup(i => i.CreditRefundsAsync(charge.Id, It.IsAny<CancellationToken>())).ReturnsAsync(99);

        var result = await CreateController(db, vipps: vipps, invoice: invoice.Object).RefundCharge(charge.Id, new RefundChargeDto());

        Assert.IsType<OkObjectResult>(result);
        vipps.Verify(v => v.RefundChargeAsync("agr_refund", "chr-77", 20000, "Refund, Garge Basic", $"refund-inv-{charge.Id}-9900", true), Times.Once);
        Assert.Equal(29900, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).RefundedInOre);
        invoice.Verify(i => i.CreditRefundsAsync(charge.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RefundCharge_PartOfTheCharge_RecordsJustThat()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db);
        var vipps = MockVipps();

        await CreateController(db, vipps: vipps).RefundCharge(charge.Id, new RefundChargeDto { AmountInOre = 5000 });

        vipps.Verify(v => v.RefundChargeAsync("agr_refund", "chr-77", 5000, It.IsAny<string>(), $"refund-inv-{charge.Id}-0", true), Times.Once);
        Assert.Equal(5000, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).RefundedInOre);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(29901)]
    public async Task RefundCharge_AnAmountOutsideWhatIsLeft_IsRefused(int amount)
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db);
        var vipps = MockVipps();

        var result = await CreateController(db, vipps: vipps).RefundCharge(charge.Id, new RefundChargeDto { AmountInOre = amount });

        Assert.IsType<BadRequestObjectResult>(result);
        vipps.Verify(v => v.RefundChargeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
    }

    [Fact]
    public async Task RefundCharge_AlreadyRefundedInFull_IsRefused()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db, refunded: 29900);

        var result = Assert.IsType<BadRequestObjectResult>(await CreateController(db).RefundCharge(charge.Id, new RefundChargeDto()));
        Assert.Equal("The charge is already refunded in full.", result.Value);
    }

    [Fact]
    public async Task RefundCharge_WithoutAVippsCharge_IsRefused()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db, chargeId: null);

        Assert.IsType<BadRequestObjectResult>(await CreateController(db).RefundCharge(charge.Id, new RefundChargeDto()));
    }

    [Fact]
    public async Task RefundCharge_OfAnOrderInvoiceOrUnknown_IsNotFound()
    {
        using var db = CreateDbContext();
        db.Orders.Add(new Order { Id = 5, UserId = "user-1", TotalInOre = 100, Status = OrderStatus.Paid });
        db.Invoices.Add(new Invoice { Id = 70, OrderId = 5, AmountInOre = 100, IssuedAt = DateTime.UtcNow, PdfData = [1] });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.IsType<NotFoundObjectResult>(await CreateController(db).RefundCharge(70, new RefundChargeDto()));
        Assert.IsType<NotFoundObjectResult>(await CreateController(db).RefundCharge(999, new RefundChargeDto()));
    }

    [Fact]
    public async Task RefundCharge_ThatVippsRefuses_RecordsNothing()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db);
        var vipps = MockVipps();
        vipps.Setup(v => v.RefundChargeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()))
            .ThrowsAsync(new HttpRequestException("400"));
        var invoice = new Mock<IInvoiceService>();

        var result = await CreateController(db, vipps: vipps, invoice: invoice.Object).RefundCharge(charge.Id, new RefundChargeDto());

        Assert.Equal(502, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(0, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).RefundedInOre);
        invoice.Verify(i => i.CreditRefundsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RefundCharge_ACreditNoteThatFails_StillRecordsTheRefund()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db);
        var invoice = new Mock<IInvoiceService>();
        invoice.Setup(i => i.CreditRefundsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("pdf down"));

        var result = await CreateController(db, invoice: invoice.Object).RefundCharge(charge.Id, new RefundChargeDto());

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(29900, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).RefundedInOre);
    }

    [Fact]
    public async Task SubscriptionInvoices_ShowWhatWasRefunded()
    {
        using var db = CreateDbContext();
        var charge = await SeedChargeInvoiceAsync(db, refunded: 5000);

        var ok = Assert.IsType<OkObjectResult>(await CreateController(db).GetSubscriptionInvoices(charge.SubscriptionId!.Value));

        Assert.Contains("\"RefundedInOre\":5000", JsonSerializer.Serialize(ok.Value));
    }

    [Fact]
    public async Task Webhook_InvalidHmac_Returns401()
    {
        using var db = CreateDbContext();
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var body = """{"agreementId":"agr_test","eventType":"recurring.agreement-activated.v1"}""";
        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "correct" });
        SetupInvalidWebhookRequest(ctrl, body);

        var result = await ctrl.Webhook();

        Assert.Equal(401, result);
    }

    [Fact]
    public async Task Webhook_ConcurrentDuplicates_OnlyOneRecorded()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_race", Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new VippsRecurringEvent
        {
            AgreementId = "agr_race",
            Msn = "msn-prod",
            EventId = "evt-race",
            EventType = "recurring.agreement-activated.v1",
            Occurred = DateTime.UtcNow
        };
        var body = JsonSerializer.Serialize(payload);

        var settings = new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" };
        var ctrl1 = CreateWebhook(db, settings: settings);
        var ctrl2 = CreateWebhook(db, settings: settings);
        SetupValidWebhookRequest(ctrl1, body);
        SetupValidWebhookRequest(ctrl2, body);

        var t1 = ctrl1.Webhook();
        var t2 = ctrl2.Webhook();
        await Task.WhenAll(t1, t2);

        Assert.Equal(1, await db.ProcessedWebhookEvents.CountAsync(e => e.Id == "evt-race", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Webhook_DuplicateEvent_SkipsSecondProcessing()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_dup", Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new VippsRecurringEvent
        {
            AgreementId = "agr_dup",
            Msn = "msn-prod",
            EventId = "evt-1",
            EventType = "recurring.agreement-activated.v1",
            Occurred = DateTime.UtcNow
        };
        var body = JsonSerializer.Serialize(payload);

        var settings = new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" };
        var ctrl1 = CreateWebhook(db, settings: settings);
        SetupValidWebhookRequest(ctrl1, body);
        await ctrl1.Webhook();

        var ctrl2 = CreateWebhook(db, settings: settings);
        SetupValidWebhookRequest(ctrl2, body);
        await ctrl2.Webhook();

        Assert.Equal(1, await db.ProcessedWebhookEvents.CountAsync(e => e.Id == "evt-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Webhook_ActivatedEvent_SetsStartDate()
    {
        using var db = CreateDbContext();
        var occurred = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_start",
            Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new
        {
            agreementId = "agr_start",
            msn = "msn-prod",
            eventId = "evt-start",
            eventType = "recurring.agreement-activated.v1",
            occurred
        };
        var body = JsonSerializer.Serialize(payload);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, body);
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(occurred, updated.StartDate);
    }

    [Fact]
    public async Task Webhook_ActivatedForAStoppedSubscription_KeepsItStopped_AndMarksTheAgreementForStopping()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_late",
            Status = SubscriptionStatus.Stopped
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var subEmail = new Mock<ISubscriptionEmailService>();

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" }, subEmail: subEmail.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_late", msn = "msn-prod", eventId = "evt-late",
            eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
        }));
        Assert.Equal(200, await ctrl.Webhook());

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Stopped, updated.Status);
        Assert.NotNull(updated.AgreementStopRequestedAt);
        Assert.Null(updated.StartDate);
    }

    // The background work's send of the admin alerts the webhook saved, over the test's database.
    private static async Task SendAdminAlertsAsync(ApplicationDbContext db, Mock<IVippsService>? vipps, Mock<ISecurityNotifier> notifier)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(db);
        services.AddSingleton((vipps ?? MockVipps()).Object);
        services.AddSingleton(notifier.Object);
        await using var provider = services.BuildServiceProvider();
        foreach (var alert in await db.AdminAlerts.AsNoTracking().Where(a => a.SentAt == null).ToListAsync(TestContext.Current.CancellationToken))
            await AdminAlerts.TrySendAsync(provider, alert.Key, alert.Attempts, TestContext.Current.CancellationToken);
    }

    private static async Task<Mock<ISecurityNotifier>> AdminNotifierAsync(ApplicationDbContext db)
    {
        db.Roles.Add(new Microsoft.AspNetCore.Identity.IdentityRole { Id = "role-admin", Name = "Admin", NormalizedName = "ADMIN" });
        db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<string> { UserId = "admin-1", RoleId = "role-admin" });
        await db.SaveChangesAsync();
        var notifier = new Mock<ISecurityNotifier>();
        notifier.Setup(n => n.NotifyUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return notifier;
    }

    [Theory]
    [InlineData("recurring.agreement-activated.v1", "activated the agreement")]
    [InlineData("recurring.charge-captured.v1", "captured 59.00 kr")]
    public async Task Webhook_ActivationOrCaptureForAStoppedSubscription_TellsTheAdmins(string eventType, string expected)
    {
        using var db = CreateDbContext();
        db.Products.Add(new Product { Id = 51, Name = "Garge Basic", PriceInOre = 5900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true });
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 51, VippsAgreementId = "agr_stopped", Status = SubscriptionStatus.Stopped,
            StartDate = DateTime.UtcNow.AddMonths(-1), NextChargeDate = DateTime.UtcNow.Date.AddDays(3)
        };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var notifier = await AdminNotifierAsync(db);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" }, notifier: notifier.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_stopped", msn = "msn-prod", eventId = $"evt-{eventType}", eventType,
            occurred = DateTime.UtcNow, chargeId = "chr-late", amount = 5900, amountCaptured = 5900
        }));
        Assert.Equal(200, await ctrl.Webhook());
        await SendAdminAlertsAsync(db, null, notifier);

        notifier.Verify(n => n.NotifyUserAsync("admin-1", "Vipps event for a stopped subscription",
            It.Is<string>(m => m.Contains(expected) && m.Contains($"subscription #{sub.Id}")), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(SubscriptionStatus.Stopped, (await db.Subscriptions.SingleAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData("STOPPED", 0)]
    [InlineData("ACTIVE", 1)]
    public async Task Webhook_ActivationOfAStoppedSubscription_TellsTheAdminsOnlyWhenTheAgreementIsActive(string agreement, int alerts)
    {
        using var db = CreateDbContext();
        db.Subscriptions.Add(new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_late2", Status = SubscriptionStatus.Stopped });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var notifier = await AdminNotifierAsync(db);
        var vipps = MockVipps();
        vipps.Setup(v => v.GetAgreementAsync("agr_late2", It.IsAny<bool?>())).ReturnsAsync(new VippsAgreement { Id = "agr_late2", Status = agreement });

        var ctrl = CreateWebhook(db, vipps, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" }, notifier: notifier.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_late2", msn = "msn-prod", eventId = $"evt-late2-{agreement}",
            eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
        }));
        Assert.Equal(200, await ctrl.Webhook());
        await SendAdminAlertsAsync(db, vipps, notifier);

        notifier.Verify(n => n.NotifyUserAsync(It.IsAny<string>(), "Vipps event for a stopped subscription", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(alerts));
    }

    [Fact]
    public async Task Webhook_CaptureForAnActiveSubscription_TellsNoAdmin()
    {
        using var db = CreateDbContext();
        db.Products.Add(new Product { Id = 52, Name = "Garge Basic", PriceInOre = 5900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true });
        db.Subscriptions.Add(new Subscription { UserId = "user-1", ProductId = 52, VippsAgreementId = "agr_active", Status = SubscriptionStatus.Active, StartDate = DateTime.UtcNow.AddMonths(-1) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var notifier = await AdminNotifierAsync(db);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" }, notifier: notifier.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_active", msn = "msn-prod", eventId = "evt-active-capture", eventType = "recurring.charge-captured.v1",
            occurred = DateTime.UtcNow, chargeId = "chr-ok", amount = 5900
        }));
        Assert.Equal(200, await ctrl.Webhook());
        await SendAdminAlertsAsync(db, null, notifier);

        notifier.Verify(n => n.NotifyUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_EachActivationOfAStoppedSubscription_GivesAFreshMark()
    {
        using var db = CreateDbContext();
        var old = DateTime.UtcNow.AddDays(-40);
        db.Subscriptions.Add(new Subscription
        {
            UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_again", Status = SubscriptionStatus.Stopped,
            AgreementStopRequestedAt = old
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var before = DateTime.UtcNow;

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_again", msn = "msn-prod", eventId = "evt-again",
            eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
        }));
        Assert.Equal(200, await ctrl.Webhook());

        var mark = (await db.Subscriptions.SingleAsync(TestContext.Current.CancellationToken)).AgreementStopRequestedAt;
        Assert.NotNull(mark);
        Assert.True(mark >= before, $"{mark} should be after {before}");
    }

    [Fact]
    public async Task Webhook_Activated_VippsReturnsAddress_PopulatesBillingAddress()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_addr1", Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.GetAgreementAsync("agr_addr1", false))
            .ReturnsAsync(new VippsAgreement { Id = "agr_addr1", Sub = "sub-x" });
        vipps.Setup(v => v.GetUserInfoAsync("sub-x", false))
            .ReturnsAsync(new VippsUserInfo
            {
                Address = new VippsAddress { Formatted = "Mårvegen 21a, 4347 Lye, Norway" }
            });

        var payload = new
        {
            agreementId = "agr_addr1",
            msn = "msn-prod",
            eventId = "evt-addr1",
            eventType = "recurring.agreement-activated.v1",
            occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" },
            vipps: vipps);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Mårvegen 21a, 4347 Lye, Norway", updated.BillingAddress);
        Assert.Equal(SubscriptionStatus.Active, updated.Status);
    }

    [Fact]
    public async Task Webhook_Activated_NoSubReturned_LeavesBillingAddressNull()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_addr2", Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.GetAgreementAsync("agr_addr2", false))
            .ReturnsAsync(new VippsAgreement { Id = "agr_addr2", Sub = null });

        var payload = new
        {
            agreementId = "agr_addr2",
            msn = "msn-prod",
            eventId = "evt-addr2",
            eventType = "recurring.agreement-activated.v1",
            occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" },
            vipps: vipps);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Null(updated.BillingAddress);
        Assert.Equal(SubscriptionStatus.Active, updated.Status);
        vipps.Verify(v => v.GetUserInfoAsync(It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_Activated_GetUserInfoThrows_Swallowed_StatusStillActive()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_addr3", Status = SubscriptionStatus.Pending
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.GetAgreementAsync("agr_addr3", false))
            .ReturnsAsync(new VippsAgreement { Id = "agr_addr3", Sub = "sub-y" });
        vipps.Setup(v => v.GetUserInfoAsync("sub-y", false))
            .ThrowsAsync(new HttpRequestException("Vipps userinfo down"));

        var payload = new
        {
            agreementId = "agr_addr3",
            msn = "msn-prod",
            eventId = "evt-addr3",
            eventType = "recurring.agreement-activated.v1",
            occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" },
            vipps: vipps);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        var result = await ctrl.Webhook();

        Assert.Equal(200, result);
        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Null(updated.BillingAddress);
        Assert.Equal(SubscriptionStatus.Active, updated.Status);
    }

    [Fact]
    public async Task Webhook_Activated_BillingAddressAlreadySet_NotOverwritten()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_addr4",
            Status = SubscriptionStatus.Pending,
            BillingAddress = "Existing address"
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        var payload = new
        {
            agreementId = "agr_addr4",
            msn = "msn-prod",
            eventId = "evt-addr4",
            eventType = "recurring.agreement-activated.v1",
            occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" },
            vipps: vipps);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Existing address", updated.BillingAddress);
        vipps.Verify(v => v.GetAgreementAsync(It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_ChargeCaptured_SetsNextChargeDateByInterval()
    {
        using var db = CreateDbContext();
        var occurred = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_charge", Status = SubscriptionStatus.Active
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new
        {
            agreementId = "agr_charge",
            msn = "msn-prod",
            eventId = "evt-charge",
            eventType = "recurring.charge-captured.v1",
            occurred
        };
        var body = JsonSerializer.Serialize(payload);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, body);
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(occurred.AddMonths(1), updated.NextChargeDate);
    }

    [Fact]
    public async Task Webhook_ChargeCaptured_DoesNotCallCreateChargeAsync_SchedulerIsSoleSource()
    {
        using var db = CreateDbContext();
        var occurred = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_no_post", Status = SubscriptionStatus.Active
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();

        var payload = new
        {
            agreementId = "agr_no_post",
            msn = "msn-prod",
            eventId = "evt-no-post",
            eventType = "recurring.charge-captured.v1",
            chargeId = "chg_p",
            occurred
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" },
            vipps: vipps);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        await ctrl.Webhook();

        vipps.Verify(v => v.CreateChargeAsync(
            It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTime>(),
            It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(occurred.AddMonths(1), updated.NextChargeDate);
    }

    [Fact]
    public async Task Webhook_ChargeCaptured_NullOccurred_LeavesNextChargeDateNull()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_noocc", Status = SubscriptionStatus.Active
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new
        {
            agreementId = "agr_noocc",
            msn = "msn-prod",
            eventId = "evt-noocc",
            eventType = "recurring.charge-captured.v1",
            chargeId = "chg_n"
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Null(updated.NextChargeDate);
    }

    [Fact]
    public async Task Webhook_ChargeCaptured_YearlyProduct_NextChargeDateIsPlusOneYear()
    {
        using var db = CreateDbContext();
        var occurred = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        await db.Products.AddAsync(new Product
        {
            Id = 1, Name = "Garge Yearly", PriceInOre = 99900,
            Interval = BillingInterval.Yearly, Type = ProductType.Primary, IsActive = true
        }, TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_yr", Status = SubscriptionStatus.Active
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new
        {
            agreementId = "agr_yr",
            msn = "msn-prod",
            eventId = "evt-yr",
            eventType = "recurring.charge-captured.v1",
            chargeId = "chg_yr",
            occurred
        };
        var ctrl = CreateWebhook(db,
            settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
        await ctrl.Webhook();

        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(occurred.AddYears(1), updated.NextChargeDate);
    }

    private static void SetupValidWebhookRequest(VippsWebhookCall call, string body) => call.Body = body;

    private static void SetupInvalidWebhookRequest(VippsWebhookCall call, string body)
    {
        call.Body = body;
        call.Valid = false;
    }

    private static Product MakePrimaryProduct(int id = 1) => new()
    {
        Id = id, Name = "Garge Basic", PriceInOre = 29900,
        Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true
    };

    private static Product MakeAddOnProduct(int id = 2) => new()
    {
        Id = id, Name = "Garge Extra Sensor", PriceInOre = 4900,
        Interval = BillingInterval.Monthly, Type = ProductType.AddOn, IsActive = true
    };

    [Fact]
    public async Task InitiatePrimary_NoExisting_Returns200WithConfirmationUrl()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new VippsCreateAgreementResponse
            {
                AgreementId = "agr_new",
                VippsConfirmationUrl = "https://vipps.no/confirm/agr_new"
            });

        var ctrl = CreateController(db, vipps: vipps);

        var result = await ctrl.InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "47912345678".Substring(0, 10), ConsentToWaiveWithdrawal = true });

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<InitiateSubscriptionResponseDto>(ok.Value);
        Assert.Equal("agr_new", dto.VippsAgreementId);
        Assert.Equal("https://vipps.no/confirm/agr_new", dto.VippsConfirmationUrl);
    }

    [Fact]
    public async Task InitiatePrimary_WithoutConsent_Returns400()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db);

        var result = await ctrl.InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = false });

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task InitiatePrimary_ExistingActivePrimary_Returns409()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.Subscriptions.AddAsync(new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "existing", Status = SubscriptionStatus.Active
        }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db);
        var result = await ctrl.InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        Assert.IsType<ConflictObjectResult>(result);
    }

    [Fact]
    public async Task InitiateAddOn_WithActivePrimary_Returns200()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        await db.Subscriptions.AddAsync(new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "primary_agr", Status = SubscriptionStatus.Active
        }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "addon_agr", VippsConfirmationUrl = "https://vipps.no/confirm/addon" });

        var ctrl = CreateController(db, vipps: vipps);

        var result = await ctrl.InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 2, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(2, await db.Subscriptions.CountAsync(s => s.UserId == "user-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InitiateAddOn_WithoutPrimary_Returns400()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakeAddOnProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db);
        var result = await ctrl.InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 2, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CancelById_OwnActiveSubscription_Returns200()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "agr_cancel", Status = SubscriptionStatus.Active
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CancelAgreementAsync(It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);

        var ctrl = CreateController(db, vipps: vipps);

        var result = await ctrl.CancelSubscription(sub.Id);

        Assert.IsType<OkResult>(result);
        var updated = await db.Subscriptions.FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Stopped, updated.Status);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CancelById_CancelsEachAgreementInItsOwnEnvironment(bool primaryIsTest, bool addOnIsTest)
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var primary = new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_primary", Status = SubscriptionStatus.Active, IsTest = primaryIsTest };
        var addOn = new Subscription { UserId = "user-1", ProductId = 2, VippsAgreementId = "agr_addon", Status = SubscriptionStatus.Active, IsTest = addOnIsTest };
        await db.Subscriptions.AddRangeAsync([primary, addOn], TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        var ctrl = CreateController(db, vipps: vipps);

        Assert.IsType<OkResult>(await ctrl.CancelSubscription(primary.Id));
        vipps.Verify(v => v.CancelAgreementAsync("agr_primary", $"cancel-{primary.Id}", primaryIsTest), Times.Once);
        vipps.Verify(v => v.CancelAgreementAsync("agr_addon", $"cancel-{addOn.Id}", addOnIsTest), Times.Once);
    }

    [Fact]
    public async Task UpdateQuantity_TestAgreement_PatchesTheCeilingInTheTestEnvironment()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var sub = new Subscription { UserId = "user-1", ProductId = 2, VippsAgreementId = "addon_test", Status = SubscriptionStatus.Active, Quantity = 1, IsTest = true };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        var ctrl = CreateController(db, vipps: vipps);

        Assert.IsType<OkObjectResult>(await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 2 }));
        vipps.Verify(v => v.UpdateAgreementMaxAmountAsync("addon_test", It.IsAny<int>(), It.IsAny<string>(), true), Times.Once);
    }

    [Fact]
    public async Task CancelById_OtherUsersSubscription_Returns404()
    {
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "other-user", ProductId = 1,
            VippsAgreementId = "agr_other", Status = SubscriptionStatus.Active
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db, userId: "user-1");
        var result = await ctrl.CancelSubscription(sub.Id);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task InitiateAddOn_WithQuantity_SendsPriceTimesQuantityToVipps()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        await db.Subscriptions.AddAsync(new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "primary_agr", Status = SubscriptionStatus.Active
        }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        int? capturedUnit = null;
        int? capturedQty = null;
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .Callback<Product, string, string, string, int, int, string>((_, _, _, _, unit, qty, _) =>
            {
                capturedUnit = unit;
                capturedQty = qty;
            })
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "addon_agr", VippsConfirmationUrl = "https://vipps.no/x" });

        var ctrl = CreateController(db, vipps: vipps);

        await ctrl.InitiateSubscription(new InitiateSubscriptionDto
        {
            ProductId = 2, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true, Quantity = 5
        });

        Assert.Equal(4900, capturedUnit);
        Assert.Equal(5, capturedQty);
    }

    [Fact]
    public async Task InitiateAddOn_WithQuantity_StoresQuantityOnSubscription()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        await db.Subscriptions.AddAsync(new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "primary_agr", Status = SubscriptionStatus.Active
        }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "addon_agr", VippsConfirmationUrl = "https://vipps.no/x" });

        var ctrl = CreateController(db, vipps: vipps);

        await ctrl.InitiateSubscription(new InitiateSubscriptionDto
        {
            ProductId = 2, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true, Quantity = 3
        });

        var addon = await db.Subscriptions.SingleAsync(s => s.ProductId == 2, TestContext.Current.CancellationToken);
        Assert.Equal(3, addon.Quantity);
    }

    [Fact]
    public async Task InitiatePrimary_WithQuantityAbove1_Returns400()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db);
        var result = await ctrl.InitiateSubscription(new InitiateSubscriptionDto
        {
            ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true, Quantity = 2
        });

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UpdateQuantity_Increase_PatchesVippsCeilingAndUpdatesRow()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 2, UnitPriceInOre = 4900,
            VippsAgreementId = "addon_agr", Status = SubscriptionStatus.Active, Quantity = 3
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        int? capturedCeiling = null;
        vipps.Setup(v => v.UpdateAgreementMaxAmountAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool?>()))
            .Callback<string, int, string, bool?>((_, amount, _, _) => capturedCeiling = amount)
            .Returns(Task.CompletedTask);

        var ctrl = CreateController(db, vipps: vipps);
        var result = await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 5 });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(4900 * 5, capturedCeiling);
        var updated = await db.Subscriptions.FindAsync(new object?[] { sub.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(5, updated!.Quantity);
    }

    [Fact]
    public async Task UpdateQuantity_Decrease_DbOnlyNoVippsCall()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 2,
            VippsAgreementId = "addon_agr", Status = SubscriptionStatus.Active, Quantity = 5
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.UpdateAgreementMaxAmountAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool?>()))
            .Returns(Task.CompletedTask);

        var ctrl = CreateController(db, vipps: vipps);
        var result = await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 3 });

        Assert.IsType<OkObjectResult>(result);
        vipps.Verify(v => v.UpdateAgreementMaxAmountAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
        var updated = await db.Subscriptions.FindAsync(new object?[] { sub.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(3, updated!.Quantity);
    }

    [Fact]
    public async Task UpdateQuantity_NotOwner_Returns404()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakeAddOnProduct(), TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "other-user", ProductId = 2,
            VippsAgreementId = "addon_agr", Status = SubscriptionStatus.Active, Quantity = 1
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db, userId: "user-1");
        var result = await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 5 });

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task UpdateQuantity_Primary_Returns400()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1,
            VippsAgreementId = "primary_agr", Status = SubscriptionStatus.Active, Quantity = 1
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db);
        var result = await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 2 });

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task UpdateQuantity_NotActive_Returns400()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakeAddOnProduct(), TestContext.Current.CancellationToken);
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 2,
            VippsAgreementId = "addon_agr", Status = SubscriptionStatus.Pending, Quantity = 1
        };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateController(db);
        var result = await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 3 });

        Assert.IsType<BadRequestObjectResult>(result);
    }

    private static Subscription MoneySub(string agreementId, int quantity = 1, bool isTest = false, SubscriptionStatus status = SubscriptionStatus.Active) => new()
    {
        UserId = "user-1", ProductId = 1, UnitPriceInOre = 29900, VippsAgreementId = agreementId,
        Status = status, Quantity = quantity, IsTest = isTest
    };

    private static AppSettings WebhookSettings(bool vat = false) =>
        new() { Id = 1, VippsSubscriptionWebhookSecret = "secret", VatEnabled = vat };

    [Fact]
    public async Task Webhook_ChargeCaptured_InvoicesTheAmountVippsCharged()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_amount", quantity: 3);
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var invoice = new Mock<IInvoiceService>();
        var payload = new
        {
            agreementId = "agr_amount", msn = "msn-prod", eventId = "evt-amount",
            eventType = "recurring.charge-captured.v1", chargeId = "chg_amount",
            amount = 112125, occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db, settings: WebhookSettings(vat: true), invoice: invoice.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));

        Assert.Equal(200, await ctrl.Webhook());
        Assert.Equal(112125, (await db.Invoices.AsNoTracking().SingleAsync(i => i.SubscriptionId == sub.Id && i.VippsChargeId == "chg_amount", TestContext.Current.CancellationToken)).AmountInOre);
    }

    [Fact]
    public async Task Webhook_ChargeCapturedWithoutAmount_InvoicesPriceTimesQuantity()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_fallback", quantity: 3);
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var invoice = new Mock<IInvoiceService>();
        var payload = new
        {
            agreementId = "agr_fallback", msn = "msn-prod", eventId = "evt-fallback",
            eventType = "recurring.charge-captured.v1", chargeId = "chg_fallback", occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db, settings: WebhookSettings(vat: true), invoice: invoice.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));

        await ctrl.Webhook();

        // 299.00 NOK three times is 897.00 NOK.
        Assert.Equal(89700, (await db.Invoices.AsNoTracking().SingleAsync(i => i.SubscriptionId == sub.Id && i.VippsChargeId == "chg_fallback", TestContext.Current.CancellationToken)).AmountInOre);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Webhook_WithoutMerchantNumber_IsApplied_AsRecurringEventsMayLeaveItOut(string? msn)
    {
        using var db = CreateDbContext();
        await db.Subscriptions.AddAsync(MoneySub("agr_nomsn", status: SubscriptionStatus.Pending), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new { agreementId = "agr_nomsn", msn, eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow };
        var ctrl = CreateWebhook(db, settings: WebhookSettings());
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));

        Assert.Equal(200, await ctrl.Webhook());
        Assert.Equal(SubscriptionStatus.Active, (await db.Subscriptions.AsNoTracking().FirstAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData("msn-other")]
    [InlineData("msn-test")]
    public async Task Webhook_OtherMerchantNumber_IsAcknowledgedButNotApplied(string msn)
    {
        using var db = CreateDbContext();
        await db.Subscriptions.AddAsync(MoneySub("agr_msn", status: SubscriptionStatus.Pending), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var payload = new { agreementId = "agr_msn", msn, eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow };
        var ctrl = CreateWebhook(db, settings: WebhookSettings());
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));

        Assert.Equal(200, await ctrl.Webhook());
        Assert.Equal(1, await db.ProcessedWebhookEvents.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SubscriptionStatus.Pending, (await db.Subscriptions.AsNoTracking().FirstAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Webhook_ChargeCaptured_InvoicesTheCapturedAmountOverTheChargeAmount()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_captured");
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var invoice = new Mock<IInvoiceService>();
        var payload = new
        {
            agreementId = "agr_captured", eventType = "recurring.charge-captured.v1", chargeId = "chg_captured",
            amount = 50000, amountCaptured = 37375, occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db, settings: WebhookSettings(vat: true), invoice: invoice.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));

        await ctrl.Webhook();

        Assert.Equal(37375, (await db.Invoices.AsNoTracking().SingleAsync(i => i.SubscriptionId == sub.Id && i.VippsChargeId == "chg_captured", TestContext.Current.CancellationToken)).AmountInOre);
    }

    [Fact]
    public async Task Webhook_TwoChargesAtTheSameMoment_AreBothHandled()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_two");
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var invoice = new Mock<IInvoiceService>();
        var occurred = DateTime.UtcNow;
        foreach (var chargeId in new[] { "chg_a", "chg_b" })
        {
            var payload = new { agreementId = "agr_two", eventType = "recurring.charge-captured.v1", chargeId, amountCaptured = 37375, occurred };
            var ctrl = CreateWebhook(db, settings: WebhookSettings(vat: true), invoice: invoice.Object);
            SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));
            await ctrl.Webhook();
        }

        Assert.Equal(37375, (await db.Invoices.AsNoTracking().SingleAsync(i => i.SubscriptionId == sub.Id && i.VippsChargeId == "chg_a", TestContext.Current.CancellationToken)).AmountInOre);
        Assert.Equal(37375, (await db.Invoices.AsNoTracking().SingleAsync(i => i.SubscriptionId == sub.Id && i.VippsChargeId == "chg_b", TestContext.Current.CancellationToken)).AmountInOre);
    }

    private static AppSettings BothEnvironmentsSettings() => new()
    {
        Id = 1,
        VippsSubscriptionWebhookId = "wh-live", VippsSubscriptionWebhookSecret = "live-secret",
        VippsTestSubscriptionWebhookId = "wh-test", VippsTestSubscriptionWebhookSecret = "test-secret"
    };

    private static string ActivatedEvent(string agreementId, string msn, string eventId) => JsonSerializer.Serialize(new
    {
        agreementId, msn, eventId,
        eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
    });

    [Fact]
    public async Task Webhook_TestSubscription_NeedsTheTestMerchantNumber()
    {
        using var db = CreateDbContext();
        await db.Subscriptions.AddAsync(MoneySub("agr_test", isTest: true, status: SubscriptionStatus.Pending), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateWebhook(db, settings: BothEnvironmentsSettings());
        SetupValidWebhookRequest(ctrl, ActivatedEvent("agr_test", "msn-test", "evt-test"));
        ctrl.SignedWith = "test-secret";

        Assert.Equal(200, await ctrl.Webhook());
        Assert.Equal(SubscriptionStatus.Active, (await db.Subscriptions.AsNoTracking().FirstAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData(true, "live-secret", "msn-test")]
    [InlineData(false, "test-secret", "msn-prod")]
    // The merchant number fits the environment that signed, so only the subscription's environment refuses it.
    [InlineData(true, "live-secret", "msn-prod")]
    [InlineData(false, "test-secret", "msn-test")]
    public async Task Webhook_SignedByTheOtherEnvironment_IsAcknowledgedButNotApplied(bool subIsTest, string signedWith, string msn)
    {
        using var db = CreateDbContext();
        await db.Subscriptions.AddAsync(MoneySub("agr_env", isTest: subIsTest, status: SubscriptionStatus.Pending), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateWebhook(db, settings: BothEnvironmentsSettings());
        SetupValidWebhookRequest(ctrl, ActivatedEvent("agr_env", msn, "evt-env"));
        ctrl.SignedWith = signedWith;

        Assert.Equal(200, await ctrl.Webhook());
        Assert.Equal(SubscriptionStatus.Pending, (await db.Subscriptions.AsNoTracking().FirstAsync(TestContext.Current.CancellationToken)).Status);
        Assert.Equal(signedWith == "test-secret" ? "test:evt-env" : "evt-env", await db.ProcessedWebhookEvents.Select(e => e.Id).SingleAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Webhook_SameEventIdInBothEnvironments_IsHandledInEach()
    {
        // A test event must not mark the production event with the same id as handled.
        using var db = CreateDbContext();
        await db.Subscriptions.AddRangeAsync([
            MoneySub("agr_live", status: SubscriptionStatus.Pending),
            MoneySub("agr_test", isTest: true, status: SubscriptionStatus.Pending)], TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var fromTest = CreateWebhook(db, settings: BothEnvironmentsSettings());
        SetupValidWebhookRequest(fromTest, ActivatedEvent("agr_test", "msn-test", "evt-shared"));
        fromTest.SignedWith = "test-secret";
        Assert.Equal(200, await fromTest.Webhook());

        var fromLive = CreateWebhook(db, settings: BothEnvironmentsSettings());
        SetupValidWebhookRequest(fromLive, ActivatedEvent("agr_live", "msn-prod", "evt-shared"));
        fromLive.SignedWith = "live-secret";
        Assert.Equal(200, await fromLive.Webhook());

        var subs = await db.Subscriptions.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(subs, x => Assert.Equal(SubscriptionStatus.Active, x.Status));
        var keys = await db.ProcessedWebhookEvents.Select(e => e.Id).OrderBy(id => id).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["evt-shared", "test:evt-shared"], keys);
    }

    [Fact]
    public async Task Webhook_FailedSave_IsNotMarkedProcessed_AndTheRedeliveryIsApplied()
    {
        var (failing, healthy) = FailingSaveInterceptor.Contexts();
        using (failing)
        using (healthy)
        {
            await healthy.Subscriptions.AddAsync(MoneySub("agr_retry", status: SubscriptionStatus.Pending), TestContext.Current.CancellationToken);
            await healthy.SaveChangesAsync(TestContext.Current.CancellationToken);

            var body = JsonSerializer.Serialize(new
            {
                agreementId = "agr_retry", msn = "msn-prod", eventId = "evt-retry",
                eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
            });

            var first = CreateWebhook(failing, settings: WebhookSettings());
            SetupValidWebhookRequest(first, body);
            Assert.Equal(500, await first.Webhook());
            Assert.Equal(0, await healthy.ProcessedWebhookEvents.CountAsync(TestContext.Current.CancellationToken));

            var redelivery = CreateWebhook(healthy, settings: WebhookSettings());
            SetupValidWebhookRequest(redelivery, body);
            Assert.Equal(200, await redelivery.Webhook());

            Assert.Equal(1, await healthy.ProcessedWebhookEvents.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(SubscriptionStatus.Active, (await healthy.Subscriptions.AsNoTracking().FirstAsync(TestContext.Current.CancellationToken)).Status);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Initiate_TakesTheEnvironmentFromTheAgreement(bool createdInTest)
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "agr_env", VippsConfirmationUrl = "https://vipps.no/confirm", IsTest = createdInTest });

        // The settings say the opposite, as right after an admin switches test mode.
        var ctrl = CreateController(db, vipps: vipps, settings: new AppSettings { Id = 1, VippsTestMode = !createdInTest });
        await ctrl.InitiateSubscription(new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        Assert.Equal(createdInTest, (await db.Subscriptions.AsNoTracking().FirstAsync(TestContext.Current.CancellationToken)).IsTest);
    }

    private static DateTime Utc(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    private static string ChargeEvent(string agreementId, string eventType, string chargeId, DateTime occurred, string eventId) =>
        JsonSerializer.Serialize(new { agreementId, msn = "msn-prod", eventId, eventType, chargeId, chargeType = "RECURRING", amount = 29900, amountCaptured = 29900, occurred });

    private static async Task<int> SendChargeEventAsync(ApplicationDbContext db, string body,
        Mock<IVippsService>? vipps = null, ISubscriptionEmailService? subEmail = null)
    {
        var ctrl = CreateWebhook(db, vipps: vipps, settings: WebhookSettings(), subEmail: subEmail);
        SetupValidWebhookRequest(ctrl, body);
        return await ctrl.Webhook();
    }

    private static async Task<Subscription> ChargingSubAsync(ApplicationDbContext db, DateTime start, DateTime next, int failedAttempts = 0)
    {
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_charge");
        sub.StartDate = start;
        sub.NextChargeDate = next;
        sub.FailedChargeAttempts = failedAttempts;
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return sub;
    }

    [Fact]
    public async Task Webhook_ScheduledChargeCapturedLate_NextChargeKeepsTheBillingDay()
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due, failedAttempts: 1);

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeCaptured, SubscriptionCharges.Key(sub.Id, due, 1), Utc(2026, 3, 10), "evt-late");
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        var saved = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Utc(2026, 4, 5), saved.NextChargeDate);
        Assert.Equal(0, saved.FailedChargeAttempts);
    }

    [Fact]
    public async Task Webhook_OlderChargeCapturedAgain_DoesNotMoveBillingBack()
    {
        using var db = CreateDbContext();
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: Utc(2026, 5, 5));

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeCaptured, SubscriptionCharges.Key(sub.Id, Utc(2026, 3, 5), 0), Utc(2026, 3, 5), "evt-old");
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        Assert.Equal(Utc(2026, 5, 5), (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).NextChargeDate);
    }

    [Fact]
    public async Task Webhook_ChargeOfAnotherSubscription_DoesNotMoveBilling()
    {
        using var db = CreateDbContext();
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: Utc(2026, 3, 5));

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeCaptured, SubscriptionCharges.Key(sub.Id + 1, Utc(2026, 3, 5), 0), Utc(2026, 3, 5), "evt-other");
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        Assert.Equal(Utc(2026, 3, 5), (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).NextChargeDate);
    }

    [Fact]
    public async Task Webhook_InitialChargeCaptured_StartsBillingOnce()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_initial");
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(200, await SendChargeEventAsync(db, ChargeEvent("agr_initial", VippsEvents.ChargeCaptured, "vipps-initial-id", Utc(2026, 1, 31), "evt-initial")));
        Assert.Equal(Utc(2026, 2, 28), (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).NextChargeDate);

        // A redelivery with a new event id, months later, leaves billing alone.
        Assert.Equal(200, await SendChargeEventAsync(db, ChargeEvent("agr_initial", VippsEvents.ChargeCaptured, "vipps-initial-id", Utc(2026, 6, 1), "evt-initial-2")));
        Assert.Equal(Utc(2026, 2, 28), (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).NextChargeDate);
    }

    [Fact]
    public async Task Webhook_CurrentAttemptFails_IsCountedAndTheCustomerTold()
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due);
        var email = new Mock<ISubscriptionEmailService>();
        var vipps = MockVipps();

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeFailed, SubscriptionCharges.Key(sub.Id, due, 0), Utc(2026, 3, 10), "evt-fail-1");
        Assert.Equal(200, await SendChargeEventAsync(db, body, vipps, email.Object));

        var saved = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, saved.FailedChargeAttempts);
        Assert.Equal(SubscriptionStatus.Active, saved.Status);
        Assert.Equal(due, saved.NextChargeDate);
        Assert.Equal(SubscriptionChargeNotice.ChargeFailed, saved.ChargeNotice);
        vipps.Verify(v => v.CancelAgreementAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Webhook_FailureOfAnotherAttempt_IsNotCounted(int attemptInKey)
    {
        // One attempt has failed, so attempt 1 is current. Attempt 0 failing again, or an attempt 2
        // that was never posted, is not counted.
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due, failedAttempts: 1);
        var email = new Mock<ISubscriptionEmailService>();

        var key = SubscriptionCharges.Key(sub.Id, due, attemptInKey);
        Assert.Equal(200, await SendChargeEventAsync(db, ChargeEvent("agr_charge", VippsEvents.ChargeFailed, key, Utc(2026, 3, 10), "evt-stale"), subEmail: email.Object));

        var saved = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((1, SubscriptionChargeNotice.None), (saved.FailedChargeAttempts, saved.ChargeNotice));
    }

    [Fact]
    public async Task Webhook_FailureOfAnotherSubscriptionsCharge_IsNotCounted()
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due);

        var key = SubscriptionCharges.Key(sub.Id + 1, due, 0);
        Assert.Equal(200, await SendChargeEventAsync(db, ChargeEvent("agr_charge", VippsEvents.ChargeFailed, key, Utc(2026, 3, 10), "evt-other-sub")));

        Assert.Equal(0, (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).FailedChargeAttempts);
    }

    [Theory]
    [InlineData("charge_amount_too_high", "charge_amount_too_high")]
    [InlineData("user_action_required", "user_action_required")]
    [InlineData(null, null)]
    [InlineData("a_reason_longer_than_fifty_characters_is_not_stored_at_all", null)]
    public async Task Webhook_CountedFailure_StoresTheVippsFailureReason(string? sent, string? stored)
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due);

        var body = JsonSerializer.Serialize(new
        {
            agreementId = "agr_charge", msn = "msn-prod", eventId = "evt-reason", eventType = VippsEvents.ChargeFailed,
            chargeId = SubscriptionCharges.Key(sub.Id, due, 0), occurred = Utc(2026, 3, 10), failureReason = sent
        });
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        Assert.Equal(stored, (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).LastChargeFailureReason);
    }

    [Fact]
    public async Task Webhook_Capture_ClearsTheLastFailureReason()
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due, failedAttempts: 1);
        sub.LastChargeFailureReason = SubscriptionCharges.AmountTooHigh;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeCaptured, SubscriptionCharges.Key(sub.Id, due, 1), Utc(2026, 3, 12), "evt-clear");
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        Assert.Null((await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).LastChargeFailureReason);
    }

    [Fact]
    public async Task Webhook_Capture_ClearsTheEmailTheFailureOwed()
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due, failedAttempts: 1);
        sub.ChargeNotice = SubscriptionChargeNotice.ChargeFailed;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeCaptured, SubscriptionCharges.Key(sub.Id, due, 1), Utc(2026, 3, 12), "evt-clear-notice");
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        Assert.Equal(SubscriptionChargeNotice.None, (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).ChargeNotice);
    }

    [Fact]
    public async Task Webhook_FailureOfAnOldPeriod_IsNotCounted()
    {
        using var db = CreateDbContext();
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: Utc(2026, 4, 5));

        var key = SubscriptionCharges.Key(sub.Id, Utc(2026, 3, 5), 0);
        Assert.Equal(200, await SendChargeEventAsync(db, ChargeEvent("agr_charge", VippsEvents.ChargeFailed, key, Utc(2026, 3, 10), "evt-old-period")));

        Assert.Equal(0, (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).FailedChargeAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Webhook_LastAttemptFails_StopsTheAgreementInItsEnvironment(bool isTest)
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due, failedAttempts: SubscriptionCharges.MaxAttempts - 1);
        sub.IsTest = isTest;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var email = new Mock<ISubscriptionEmailService>();
        var vipps = MockVipps();

        var body = JsonSerializer.Serialize(new
        {
            agreementId = "agr_charge", msn = isTest ? "msn-test" : "msn-prod", eventId = "evt-final", eventType = VippsEvents.ChargeFailed,
            chargeId = SubscriptionCharges.Key(sub.Id, due, SubscriptionCharges.MaxAttempts - 1), occurred = Utc(2026, 3, 20)
        });
        var ctrl = CreateWebhook(db, vipps: vipps, subEmail: email.Object, settings: new AppSettings
        {
            Id = 1, VippsSubscriptionWebhookSecret = "live-secret", VippsTestSubscriptionWebhookSecret = "test-secret"
        });
        SetupValidWebhookRequest(ctrl, body);
        ctrl.SignedWith = isTest ? "test-secret" : "live-secret";
        Assert.Equal(200, await ctrl.Webhook());

        vipps.Verify(v => v.CancelAgreementAsync("agr_charge", $"cancel-{sub.Id}", isTest), Times.Once);
        var saved = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Stopped, saved.Status);
        Assert.Equal(SubscriptionCharges.MaxAttempts, saved.FailedChargeAttempts);
        Assert.Equal(SubscriptionChargeNotice.StoppedForNonPayment, saved.ChargeNotice);
    }

    [Fact]
    public async Task Webhook_LastAttemptFails_AndTheCancelFails_TheFailureIsSavedForTheScheduler()
    {
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 5);
        var sub = await ChargingSubAsync(db, start: Utc(2026, 1, 5), next: due, failedAttempts: SubscriptionCharges.MaxAttempts - 1);
        var vipps = MockVipps();
        vipps.Setup(v => v.CancelAgreementAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()))
            .ThrowsAsync(new HttpRequestException("down"));
        var email = new Mock<ISubscriptionEmailService>();

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeFailed, SubscriptionCharges.Key(sub.Id, due, SubscriptionCharges.MaxAttempts - 1), Utc(2026, 3, 20), "evt-final");
        Assert.Equal(200, await SendChargeEventAsync(db, body, vipps, email.Object));

        var saved = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Active, saved.Status);
        Assert.Equal(SubscriptionCharges.MaxAttempts, saved.FailedChargeAttempts);
        Assert.Equal(1, await db.ProcessedWebhookEvents.CountAsync(TestContext.Current.CancellationToken));
        // The scheduler stops it and sends the stop email, so this failure owes the usual one.
        Assert.Equal(SubscriptionChargeNotice.ChargeFailed, saved.ChargeNotice);
    }

    [Fact]
    public async Task Webhook_StartedJustAfterMidnightInNorway_IsBilledOnTheNorwegianDay()
    {
        // 23:30 UTC on 31 January is 00:30 on 1 February in Norway.
        using var db = CreateDbContext();
        var due = Utc(2026, 3, 1);
        var sub = await ChargingSubAsync(db, start: new DateTime(2026, 1, 31, 23, 30, 0, DateTimeKind.Utc), next: due);

        var body = ChargeEvent("agr_charge", VippsEvents.ChargeCaptured, SubscriptionCharges.Key(sub.Id, due, 0), Utc(2026, 3, 1), "evt-oslo");
        Assert.Equal(200, await SendChargeEventAsync(db, body));

        Assert.Equal(Utc(2026, 4, 1), (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).NextChargeDate);
    }

    [Fact]
    public async Task CancelById_AddOnCancelFails_NothingMoreIsStopped()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var primary = new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_primary", Status = SubscriptionStatus.Active };
        var addOn = new Subscription { UserId = "user-1", ProductId = 2, VippsAgreementId = "agr_addon", Status = SubscriptionStatus.Active };
        await db.Subscriptions.AddRangeAsync([primary, addOn], TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CancelAgreementAsync("agr_addon", It.IsAny<string>(), It.IsAny<bool?>()))
            .ThrowsAsync(new HttpRequestException("down"));
        var ctrl = CreateController(db, vipps: vipps);

        var result = await ctrl.CancelSubscription(primary.Id);

        Assert.Equal(502, Assert.IsType<ObjectResult>(result).StatusCode);
        vipps.Verify(v => v.CancelAgreementAsync("agr_primary", It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
        var subs = await db.Subscriptions.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(subs, x => Assert.Equal(SubscriptionStatus.Active, x.Status));
    }

    [Fact]
    public async Task CancelById_PrimaryCancelFails_CancelledAddOnsStayStopped()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var primary = new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_primary", Status = SubscriptionStatus.Active };
        var addOn = new Subscription { UserId = "user-1", ProductId = 2, VippsAgreementId = "agr_addon", Status = SubscriptionStatus.Active };
        await db.Subscriptions.AddRangeAsync([primary, addOn], TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var vipps = MockVipps();
        vipps.Setup(v => v.CancelAgreementAsync("agr_primary", It.IsAny<string>(), It.IsAny<bool?>()))
            .ThrowsAsync(new HttpRequestException("down"));
        var ctrl = CreateController(db, vipps: vipps);

        Assert.Equal(502, Assert.IsType<ObjectResult>(await ctrl.CancelSubscription(primary.Id)).StatusCode);

        var saved = await db.Subscriptions.AsNoTracking().ToDictionaryAsync(x => x.VippsAgreementId, x => x.Status, TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Active, saved["agr_primary"]);
        Assert.Equal(SubscriptionStatus.Stopped, saved["agr_addon"]);
    }

    [Fact]
    public async Task Initiate_TotalAboveTheVippsAgreementLimit_IsRefusedBeforeVipps()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), new Product
        {
            Id = 2, Name = "Big add-on", PriceInOre = 40_001, Interval = BillingInterval.Monthly, Type = ProductType.AddOn, IsActive = true
        });
        await db.Subscriptions.AddAsync(new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_p", Status = SubscriptionStatus.Active }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();
        var ctrl = CreateController(db, vipps: vipps);

        var result = await ctrl.InitiateSubscription(new InitiateSubscriptionDto
        {
            ProductId = 2, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true, Quantity = 50
        });

        Assert.IsType<BadRequestObjectResult>(result);
        vipps.Verify(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        Assert.Equal(1, await db.Subscriptions.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Initiate_TotalExactlyAtTheVippsAgreementLimit_IsAllowed()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), new Product
        {
            Id = 2, Name = "Big add-on", PriceInOre = 40_000, Interval = BillingInterval.Monthly, Type = ProductType.AddOn, IsActive = true
        });
        await db.Subscriptions.AddAsync(new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_p", Status = SubscriptionStatus.Active }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "agr_big", VippsConfirmationUrl = "https://landing.vipps.no/x" });
        var ctrl = CreateController(db, vipps: vipps);

        var result = await ctrl.InitiateSubscription(new InitiateSubscriptionDto
        {
            ProductId = 2, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true, Quantity = 50
        });

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task UpdateQuantity_TotalAboveTheVippsAgreementLimit_IsRefusedBeforeVipps()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), new Product
        {
            Id = 2, Name = "Big add-on", PriceInOre = 40_001, Interval = BillingInterval.Monthly, Type = ProductType.AddOn, IsActive = true
        });
        var sub = new Subscription { UserId = "user-1", ProductId = 2, UnitPriceInOre = 40_001, VippsAgreementId = "agr_big", Status = SubscriptionStatus.Active, Quantity = 1 };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();
        var ctrl = CreateController(db, vipps: vipps);

        Assert.IsType<BadRequestObjectResult>(await ctrl.UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 50 }));

        vipps.Verify(v => v.UpdateAgreementMaxAmountAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
        Assert.Equal(1, (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).Quantity);
    }

    [Fact]
    public async Task Initiate_SavesTheProductsPriceAsTheAgreedPrice()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "agr_new", VippsConfirmationUrl = "https://vipps.no/c" });

        await CreateController(db, vipps: vipps).InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        Assert.Equal(29900, (await db.Subscriptions.SingleAsync(TestContext.Current.CancellationToken)).UnitPriceInOre);
    }

    [Fact]
    public async Task UpdateQuantity_Increase_DuringANotifiedPriceIncrease_SetsTheCeilingAtTheNewPrice()
    {
        using var db = CreateDbContext();
        await db.Products.AddRangeAsync(MakePrimaryProduct(), MakeAddOnProduct());
        var sub = new Subscription { UserId = "user-1", ProductId = 2, UnitPriceInOre = 4900, VippsAgreementId = "addon_agr", Status = SubscriptionStatus.Active, Quantity = 1 };
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        var change = new PriceChange { ProductId = 2, OldPriceInOre = 4900, NewPriceInOre = 5900, EffectiveFrom = DateTime.UtcNow.AddDays(20) };
        db.PriceChangeNotices.Add(new PriceChangeNotice { PriceChange = change, Subscription = sub, NotifiedAt = DateTime.UtcNow.AddDays(-10), EffectiveFrom = change.EffectiveFrom });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();

        Assert.IsType<OkObjectResult>(await CreateController(db, vipps: vipps).UpdateSubscriptionQuantity(sub.Id, new UpdateSubscriptionQuantityDto { Quantity = 2 }));

        vipps.Verify(v => v.UpdateAgreementMaxAmountAsync("addon_agr", 5900 * 2, It.IsAny<string>(), It.IsAny<bool?>()), Times.Once);
    }

    [Theory]
    [InlineData(-1, 3 * 39900)]
    [InlineData(1, 3 * 29900)]
    public async Task Webhook_ChargeCapturedWithoutAmount_InvoicesTheNotifiedPriceOnceInEffect(int effectiveInDays, int expected)
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        var sub = MoneySub("agr_fallback", quantity: 3);
        await db.Subscriptions.AddAsync(sub, TestContext.Current.CancellationToken);
        var change = new PriceChange { ProductId = 1, OldPriceInOre = 29900, NewPriceInOre = 39900, EffectiveFrom = DateTime.UtcNow.Date.AddDays(effectiveInDays) };
        db.PriceChangeNotices.Add(new PriceChangeNotice { PriceChange = change, Subscription = sub, NotifiedAt = DateTime.UtcNow.AddDays(-30), EffectiveFrom = change.EffectiveFrom });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var invoice = new Mock<IInvoiceService>();
        var payload = new
        {
            agreementId = "agr_fallback", msn = "msn-prod", eventId = "evt-fallback-notice",
            eventType = "recurring.charge-captured.v1", chargeId = "chg_fallback", occurred = DateTime.UtcNow
        };
        var ctrl = CreateWebhook(db, settings: WebhookSettings(vat: true), invoice: invoice.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(payload));

        await ctrl.Webhook();

        Assert.Equal(expected, (await db.Invoices.AsNoTracking().SingleAsync(i => i.SubscriptionId == sub.Id && i.VippsChargeId == "chg_fallback", TestContext.Current.CancellationToken)).AmountInOre);
    }

    [Fact]
    public async Task GetAll_ShowsEachSubscriptionsAgreedPrice_NotTheProductsCurrentOne()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.Users.AddAsync(new User { Id = "user-1", UserName = "u1", Email = "u1@example.com", FirstName = "U", LastName = "One" }, TestContext.Current.CancellationToken);
        await db.Subscriptions.AddAsync(new Subscription { UserId = "user-1", ProductId = 1, UnitPriceInOre = 19900, VippsAgreementId = "agr_old", Status = SubscriptionStatus.Active }, TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(await CreateController(db).GetAllSubscriptions());

        Assert.Equal(19900, Assert.Single(Assert.IsType<List<AdminSubscriptionResponseDto>>(ok.Value)).PriceInOre);
    }

    [Fact]
    public async Task GetAll_ShowsAWaitingAgreementStopAndWhetherThereIsAnAgreement()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.Users.AddAsync(new User { Id = "user-1", UserName = "u1", Email = "u1@example.com", FirstName = "U", LastName = "One" }, TestContext.Current.CancellationToken);
        var requested = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
        await db.Subscriptions.AddRangeAsync([
            new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_1", Status = SubscriptionStatus.Active, AgreementStopRequestedAt = requested, CreatedAt = requested },
            new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "", Status = SubscriptionStatus.Pending, CreatedAt = requested.AddDays(-1) },
        ]);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(await CreateController(db).GetAllSubscriptions());
        var rows = Assert.IsType<List<AdminSubscriptionResponseDto>>(ok.Value);

        Assert.Equal(requested, rows[0].AgreementStopRequestedAt);
        Assert.True(rows[0].HasVippsAgreement);
        Assert.Null(rows[1].AgreementStopRequestedAt);
        Assert.False(rows[1].HasVippsAgreement);
    }

    [Fact]
    public async Task Initiate_ForADeletedAccount_IsRefusedBeforeAnAgreementIsMade()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        db.Users.Add(new User { Id = "user-1", UserName = "u", Email = "u@x", FirstName = "F", LastName = "L", IsDeleted = true });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();

        var result = await CreateController(db, vipps: vipps).InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        var denied = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, denied.StatusCode);
        Assert.Contains("accountDeleted", JsonSerializer.Serialize(denied.Value));
        Assert.Empty(db.Subscriptions);
        vipps.Verify(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Initiate_WhenTheAccountIsDeletedAsTheSubscriptionIsSaved_IsRefused_OnPostgres() =>
        await DeleteDuringSaveInterceptor<Subscription>.RunAsync("user-1",
            async seed =>
            {
                seed.Products.Add(MakePrimaryProduct());
                seed.Users.Add(new User { Id = "user-1", UserName = "u", Email = "u@x", FirstName = "F", LastName = "L" });
                await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
            },
            async (db, check) =>
            {
                var vipps = MockVipps();

                var result = await CreateController(db, vipps: vipps).InitiateSubscription(
                    new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

                var denied = Assert.IsType<ObjectResult>(result);
                Assert.Equal(403, denied.StatusCode);
                Assert.Contains("accountDeleted", JsonSerializer.Serialize(denied.Value));
                Assert.Empty(check.Subscriptions);
                vipps.Verify(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
            }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Initiate_AccountDeletedWhileTheAgreementIsCreated_StopsTheAgreement()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        db.Users.Add(new User { Id = "user-1", UserName = "u", Email = "u@x", FirstName = "F", LastName = "L" });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .Callback(() =>
            {
                db.Users.Single().IsDeleted = true;
                db.SaveChanges();
            })
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "agr_new", VippsConfirmationUrl = "https://vipps.no/confirm/agr_new" });

        var result = await CreateController(db, vipps: vipps).InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

        var denied = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, denied.StatusCode);
        Assert.Contains("accountDeleted", JsonSerializer.Serialize(denied.Value));
        vipps.Verify(v => v.CancelAgreementAsync("agr_new", It.IsAny<string>(), It.IsAny<bool?>()), Times.Once);
        var sub = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Stopped, sub.Status);
        Assert.Null(sub.AgreementStopRequestedAt);
    }

    [Fact]
    public async Task Webhook_ActivatedForAPendingSubscriptionOfADeletedAccount_StopsIt_AndTellsTheAdmins()
    {
        using var db = CreateDbContext();
        db.Users.Add(new User { Id = "user-1", UserName = "u", Email = "u@x", FirstName = "F", LastName = "L", IsDeleted = true });
        var sub = new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_gone", Status = SubscriptionStatus.Pending };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var notifier = await AdminNotifierAsync(db);
        var subEmail = new Mock<ISubscriptionEmailService>();
        var vipps = MockVipps();
        vipps.Setup(v => v.GetAgreementAsync("agr_gone", It.IsAny<bool?>())).ReturnsAsync(new VippsAgreement { Id = "agr_gone", Status = "ACTIVE" });

        var ctrl = CreateWebhook(db, vipps: vipps, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" },
            subEmail: subEmail.Object, notifier: notifier.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_gone", msn = "msn-prod", eventId = "evt-gone",
            eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
        }));
        Assert.Equal(200, await ctrl.Webhook());
        await SendAdminAlertsAsync(db, vipps, notifier);

        var updated = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Stopped, updated.Status);
        Assert.NotNull(updated.AgreementStopRequestedAt);
        Assert.Null(updated.StartDate);
        notifier.Verify(n => n.NotifyUserAsync("admin-1", "Vipps event for a stopped subscription",
            It.Is<string>(m => m.Contains("whose account is deleted") && m.Contains("initial charge")), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static Mock<IVippsService> CreateThrows(params Exception?[] answers)
    {
        var vipps = MockVipps();
        var setup = vipps.SetupSequence(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()));
        foreach (var answer in answers)
            setup = answer == null
                ? setup.ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "agr_new", VippsConfirmationUrl = "https://vipps.no/confirm/agr_new" })
                : setup.ThrowsAsync(answer);
        return vipps;
    }

    private Task<IActionResult> InitiateAsync(ApplicationDbContext db, Mock<IVippsService> vipps) =>
        CreateController(db, vipps: vipps).InitiateSubscription(
            new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

    [Fact]
    public async Task Initiate_ACreateWhoseAnswerWasLost_IsSentAgainWithTheSameKey()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = CreateThrows(new HttpRequestException("connection reset"), null);

        var result = await InitiateAsync(db, vipps);

        Assert.IsType<OkObjectResult>(result);
        var sub = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("agr_new", sub.VippsAgreementId);
        vipps.Verify(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<int>(), It.IsAny<int>(), $"sub-{sub.Id}"), Times.Exactly(2));
    }

    [Fact]
    public async Task Initiate_ACreateThatFailsTwiceAfterVippsMayHaveAnswered_KeepsTheSubscriptionStoppedAndMarked()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = CreateThrows(new VippsApiException("bad gateway", null, System.Net.HttpStatusCode.BadGateway),
            new TaskCanceledException("timeout"));

        var result = await InitiateAsync(db, vipps);

        Assert.Equal(502, Assert.IsType<ObjectResult>(result).StatusCode);
        var sub = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Stopped, sub.Status);
        Assert.NotNull(sub.AgreementStopRequestedAt);
        Assert.Equal(string.Empty, sub.VippsAgreementId);
    }

    [Theory]
    [InlineData(false, System.Net.HttpStatusCode.BadRequest)]
    [InlineData(false, System.Net.HttpStatusCode.Unauthorized)]
    [InlineData(false, System.Net.HttpStatusCode.Forbidden)]
    [InlineData(true, System.Net.HttpStatusCode.Unauthorized)]
    public async Task Initiate_ACreateVippsRefused_RemovesTheSubscription_WithoutSendingItAgain(bool tokenFailure, System.Net.HttpStatusCode status)
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        HttpRequestException refusal = tokenFailure
            ? new VippsAccessTokenException("no token", null, status)
            : new VippsApiException("refused", null, status);
        var vipps = CreateThrows(refusal);

        var result = await InitiateAsync(db, vipps);

        Assert.Equal(502, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Empty(db.Subscriptions);
        vipps.Verify(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Webhook_AChargeCapturedFromADeletedAccount_TellsTheAdminsToCheckARefund()
    {
        using var db = CreateDbContext();
        db.Users.Add(new User { Id = "user-1", UserName = "u", Email = "u@x", FirstName = "F", LastName = "L", IsDeleted = true });
        db.Products.Add(new Product { Id = 61, Name = "Garge Basic", PriceInOre = 5900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true });
        var sub = new Subscription { UserId = "user-1", ProductId = 61, VippsAgreementId = "agr_gone", Status = SubscriptionStatus.Active };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var notifier = await AdminNotifierAsync(db);
        var vipps = MockVipps();

        var ctrl = CreateWebhook(db, vipps: vipps, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" }, notifier: notifier.Object);
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_gone", msn = "msn-prod", eventId = "evt-capture", eventType = "recurring.charge-captured.v1",
            occurred = DateTime.UtcNow, chargeId = "chr-1", amount = 5900, amountCaptured = 5900
        }));
        Assert.Equal(200, await ctrl.Webhook());
        await SendAdminAlertsAsync(db, vipps, notifier);

        notifier.Verify(n => n.NotifyUserAsync("admin-1", "Vipps event for a stopped subscription",
            It.Is<string>(m => m.Contains($"subscription #{sub.Id}, whose account is deleted") && m.Contains("Check whether it has to be refunded")),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        vipps.Verify(v => v.RefundChargeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
    }

    [Theory]
    [InlineData("recurring.agreement-stopped.v1", SubscriptionStatus.Stopped)]
    [InlineData("recurring.agreement-rejected.v1", SubscriptionStatus.Stopped)]
    [InlineData("recurring.agreement-expired.v1", SubscriptionStatus.Expired)]
    public async Task Webhook_AnAgreementThatEnded_ClearsTheStopWaitingOnIt(string eventType, SubscriptionStatus expected)
    {
        // A stop done in the Vipps portal releases the subscription and the account it holds.
        using var db = CreateDbContext();
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_ended", Status = SubscriptionStatus.Stopped,
            AgreementStopRequestedAt = DateTime.UtcNow.AddDays(-10), AgreementStopAlertedAt = DateTime.UtcNow.AddDays(-7)
        };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId = "agr_ended", msn = "msn-prod", eventId = $"evt-{eventType}", eventType, occurred = DateTime.UtcNow
        }));
        Assert.Equal(200, await ctrl.Webhook());

        var updated = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected, updated.Status);
        Assert.Null(updated.AgreementStopRequestedAt);
        Assert.Null(updated.AgreementStopAlertedAt);
    }

    // Fails the saves that store an agreement id, the way a dropped database connection would.
    private sealed class FailingAgreementIdSave(int failures) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int _failuresLeft = failures;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var storesAnId = eventData.Context!.ChangeTracker.Entries<Subscription>()
                .Any(e => e.State == EntityState.Modified && e.Property(s => s.VippsAgreementId).IsModified);
            if (storesAnId && _failuresLeft > 0)
            {
                _failuresLeft--;
                throw new DbUpdateException("Simulated database failure");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    [InlineData(5, false)]
    public async Task Initiate_ASaveOfTheAgreementIdThatFails_IsTriedAgain_ThenTheAgreementIsStopped(int failures, bool saved)
    {
        var name = Guid.NewGuid().ToString();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(new FailingAgreementIdSave(failures)).Options);
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var vipps = CreateThrows([null]);

        var result = await InitiateAsync(db, vipps);

        using var check = CreateDbContext(name);
        var sub = await check.Subscriptions.SingleAsync(TestContext.Current.CancellationToken);
        if (saved)
        {
            Assert.IsType<OkObjectResult>(result);
            Assert.Equal("agr_new", sub.VippsAgreementId);
            Assert.Null(sub.AgreementStopRequestedAt);
            vipps.Verify(v => v.CancelAgreementAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
        }
        else
        {
            Assert.Equal(502, Assert.IsType<ObjectResult>(result).StatusCode);
            vipps.Verify(v => v.CancelAgreementAsync("agr_new", It.IsAny<string>(), It.IsAny<bool?>()), Times.Once);
            if (failures == 3)
            {
                // The write as stopped goes through on its second try, so the row no longer holds the user.
                Assert.Equal("agr_new", sub.VippsAgreementId);
                Assert.Equal(SubscriptionStatus.Stopped, sub.Status);
                Assert.Null(sub.AgreementStopRequestedAt);
            }
            else
            {
                // The row keeps the mark it was made with, so the charge scheduler reports the agreement.
                Assert.Equal(string.Empty, sub.VippsAgreementId);
                Assert.NotNull(sub.AgreementStopRequestedAt);
            }
        }
    }

    [Fact]
    public async Task Initiate_AMarkIsSetUntilTheAgreementIdIsSaved()
    {
        using var db = CreateDbContext();
        await db.Products.AddAsync(MakePrimaryProduct(), TestContext.Current.CancellationToken);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        DateTime? markWhileCreating = null;
        var vipps = MockVipps();
        vipps.Setup(v => v.CreateAgreementAsync(It.IsAny<Product>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()))
            .Callback(() => markWhileCreating = db.Subscriptions.AsNoTracking().Single().AgreementStopRequestedAt)
            .ReturnsAsync(new VippsCreateAgreementResponse { AgreementId = "agr_new", VippsConfirmationUrl = "https://vipps.no/confirm/agr_new" });

        Assert.IsType<OkObjectResult>(await InitiateAsync(db, vipps));

        Assert.NotNull(markWhileCreating);
        Assert.Null((await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).AgreementStopRequestedAt);
    }

    [Fact]
    public async Task Initiate_TwoCreatesWithNoKnownOutcome_StillLetTheNextSubscriptionBeSaved_OnPostgres()
    {
        // The in-memory provider ignores unique indexes, so this runs on Postgres. Set GARGE_TEST_POSTGRES to a
        // connection string to run it. It works in a database of its own and drops it afterwards.
        var connectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrEmpty(connectionString), "GARGE_TEST_POSTGRES is not set.");
        var ct = TestContext.Current.CancellationToken;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString) { Database = "garge_test_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync(ct);
        try
        {
            foreach (var id in new[] { "user-1", "user-2", "user-3" })
                db.Users.Add(new User { Id = id, UserName = id, Email = $"{id}@x", FirstName = "F", LastName = "L" });
            db.Products.Add(MakePrimaryProduct());
            await db.SaveChangesAsync(ct);
            var lost = () => new VippsApiException("bad gateway", null, System.Net.HttpStatusCode.BadGateway);

            foreach (var userId in new[] { "user-1", "user-2" })
            {
                var failing = CreateThrows(lost(), lost());
                var failed = await CreateController(db, userId, vipps: failing).InitiateSubscription(
                    new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });
                Assert.Equal(502, Assert.IsType<ObjectResult>(failed).StatusCode);
            }
            var result = await CreateController(db, "user-3", vipps: CreateThrows([null])).InitiateSubscription(
                new InitiateSubscriptionDto { ProductId = 1, PhoneNumber = "4791234567", ConsentToWaiveWithdrawal = true });

            Assert.IsType<OkObjectResult>(result);
            var rows = await db.Subscriptions.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
            Assert.Equal(["", "", "agr_new"], rows.Select(s => s.VippsAgreementId));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    [Fact]
    public async Task Migration_GoingBackWithSeveralEmptyAgreementIds_FailsBeforeChangingTheIndex_OnPostgres()
    {
        var connectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrEmpty(connectionString), "GARGE_TEST_POSTGRES is not set.");
        var ct = TestContext.Current.CancellationToken;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString) { Database = "garge_test_" + Guid.NewGuid().ToString("N") };
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options);
        await db.Database.MigrateAsync(ct);
        try
        {
            db.Users.Add(new User { Id = "user-1", UserName = "user-1", Email = "u@x", FirstName = "F", LastName = "L" });
            db.Products.Add(MakePrimaryProduct());
            db.Subscriptions.AddRange(
                new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "", Status = SubscriptionStatus.Stopped },
                new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "", Status = SubscriptionStatus.Stopped });
            await db.SaveChangesAsync(ct);
            var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);

            // The unique index would fail by itself. The check says why, before the index is dropped.
            var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => migrator.MigrateAsync("20261220143158_SubscriptionAgreementStopAlerted", cancellationToken: ct));
            Assert.Contains("no Vipps agreement id", refused.MessageText);
            Assert.Contains("20261220150000_SubscriptionAgreementIdIndexSkipsEmpty", await db.Database.GetAppliedMigrationsAsync(ct));

            // The later migrations are already undone, so the row is removed without loading columns they added.
            var first = await db.Subscriptions.MinAsync(s => s.Id, ct);
            await db.Subscriptions.Where(s => s.Id == first).ExecuteDeleteAsync(ct);
            await migrator.MigrateAsync("20261220143158_SubscriptionAgreementStopAlerted", cancellationToken: ct);
            Assert.DoesNotContain("20261220150000_SubscriptionAgreementIdIndexSkipsEmpty", await db.Database.GetAppliedMigrationsAsync(ct));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Webhook_WithoutAnAgreementId_IsRejected_AndMatchesNoSubscriptionWaitingForItsId(string? agreementId)
    {
        using var db = CreateDbContext();
        var waiting = new Subscription
        {
            UserId = "user-1", ProductId = 1, VippsAgreementId = string.Empty, Status = SubscriptionStatus.Pending, AgreementStopRequestedAt = DateTime.UtcNow
        };
        db.Subscriptions.Add(waiting);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ctrl = CreateWebhook(db, settings: new AppSettings { Id = 1, VippsSubscriptionWebhookSecret = "secret" });
        SetupValidWebhookRequest(ctrl, JsonSerializer.Serialize(new
        {
            agreementId, msn = "msn-prod", eventId = "evt-noid", eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow
        }));
        await ctrl.Webhook();

        var after = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SubscriptionStatus.Pending, after.Status);
        Assert.Null(after.StartDate);
    }
}
