using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using SjolystInnovation.AppKit.Pdf;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace garge_api.Tests;

/// <summary>Records the emails sent. A gate set by a test holds the first send until the test opens it.</summary>
internal sealed class RecordingEmail : IEmailService
{
    private readonly object _lock = new();
    private readonly List<(string To, string Subject)> _sent = [];
    private TaskCompletionSource? _gate;
    private TaskCompletionSource? _held;

    public TaskCompletionSource FirstSendEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<(string To, string Subject)> Sent { get { lock (_lock) return _sent.ToList(); } }

    public void HoldFirstSend() => _gate = _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _held?.TrySetResult();

    public async Task<bool> SendEmailAsync(string email, string subject, string message, IReadOnlyList<EmailAttachment>? attachments = null)
    {
        lock (_lock) _sent.Add((email, subject));
        var gate = _gate;
        _gate = null;
        FirstSendEntered.TrySetResult();
        if (gate != null) await gate.Task;
        return true;
    }
}

/// <summary>Holds the first claim of an invoice email until the test releases it.</summary>
internal sealed class HoldInvoiceEmailClaim : DbCommandInterceptor
{
    private int _seen;

    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("UPDATE \"Invoices\"") && command.CommandText.Contains("\"EmailAttempts\"")
            && Interlocked.Increment(ref _seen) == 1)
        {
            Reached.TrySetResult();
            await Release.Task;
        }
        return result;
    }
}

public class ShopWorkTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly AppSettings WebhookSettings = new() { Id = 1, CompanyName = "Garge", VippsShopWebhookSecret = "secret", VippsSubscriptionWebhookSecret = "secret" };

    private static Mock<IPdfRenderer> Pdf()
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([1, 2, 3]);
        return pdf;
    }

    // The services the background work runs with in the app, over a database of their own per scope.
    private static ServiceProvider Services(DbContextOptions<ApplicationDbContext> options, IEmailService email, IPdfRenderer? pdf = null,
        ISecurityNotifier? notifier = null, IVippsService? vipps = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(notifier ?? new Mock<ISecurityNotifier>().Object);
        services.AddSingleton(vipps ?? new Mock<IVippsService>().Object);
        services.AddScoped(_ => new ApplicationDbContext(options));
        services.AddSingleton(email);
        services.AddSingleton(pdf ?? Pdf().Object);
        services.AddScoped<IOrderEmailService, OrderEmailService>();
        services.AddScoped<IInvoiceService, InvoiceService>();
        services.AddScoped<ISubscriptionEmailService, SubscriptionEmailService>();
        services.AddSingleton<ShopWork>();
        return services.BuildServiceProvider();
    }

    private static async Task RunAsync(Func<DbContextOptions<ApplicationDbContext>, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_work_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync(Ct);
        try
        {
            await test(options);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static async Task<int> SeedOrderAsync(ApplicationDbContext db, OrderStatus status, bool deleted = false,
        int attempts = 0, DateTime? attemptedAt = null, string reference = "garge-order-work")
    {
        if (!await db.AppSettings.AnyAsync(Ct)) db.AppSettings.Add(new AppSettings { Id = 1, CompanyName = "Garge" });
        if (!await db.Users.AnyAsync(u => u.Id == "buyer", Ct))
            db.Users.Add(new User { Id = "buyer", UserName = "buyer", Email = "buyer@example.com", FirstName = "Ada", LastName = "Buyer", IsDeleted = deleted });
        var item = await db.ShopItems.FirstOrDefaultAsync(Ct) ?? db.ShopItems.Add(new ShopItem { Name = "Garge Sensor", PriceInOre = 50000, IsActive = true }).Entity;
        await db.SaveChangesAsync(Ct);
        var order = new Order
        {
            UserId = "buyer", VippsOrderId = reference, TotalInOre = 50000, Status = status,
            ConfirmationAttempts = attempts, ConfirmationAttemptedAt = attemptedAt
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        db.OrderItems.Add(new OrderItem
        {
            OrderId = order.Id, ShopItemId = item.Id, Quantity = 1,
            PriceAtPurchaseInOre = 50000, UnitPriceExclVatInOre = 50000, VatPercentage = 0
        });
        await db.SaveChangesAsync(Ct);
        return order.Id;
    }

    private static string ShopEvent(string reference, string name, string psp) =>
        JsonSerializer.Serialize(new { reference, pspReference = psp, name, amount = new { value = 50000, currency = "NOK" }, msn = "msn-prod", success = true });

    private static VippsWebhookCall ShopWebhook(ApplicationDbContext db, string body, ShopWorkSignal signal, Action<IServiceCollection>? more = null)
    {
        var push = new Mock<IWebPushService>();
        push.Setup(p => p.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return new VippsWebhookCall(db, GargeVippsWebhooks.ShopSlot, WebhookSettings, services =>
        {
            services.AddSingleton(new Mock<IVippsService>().Object);
            services.AddSingleton(push.Object);
            services.AddSingleton(signal);
            more?.Invoke(services);
        }) { Body = body };
    }

    private static int Confirmations(RecordingEmail email) => email.Sent.Count(s => s.Subject.StartsWith("Order #"));

    private static int InvoiceEmails(RecordingEmail email) => email.Sent.Count(s => s.Subject.StartsWith("Invoice #"));

    [Fact]
    public async Task TheSubscriptionWebhook_WakesTheWork_ForTheActivationEmail()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Subscriptions.Add(new Subscription { UserId = "buyer", ProductId = 1, VippsAgreementId = "agr-wake", Status = SubscriptionStatus.Pending });
        await db.SaveChangesAsync(Ct);
        var signal = new ShopWorkSignal();
        var push = new Mock<IWebPushService>();
        push.Setup(p => p.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var call = new VippsWebhookCall(db, GargeVippsWebhooks.SubscriptionSlot, WebhookSettings, services =>
        {
            services.AddSingleton(new Mock<IVippsService>().Object);
            services.AddSingleton(push.Object);
            services.AddSingleton(new Mock<ISecurityNotifier>().Object);
            services.AddSingleton(signal);
        })
        {
            Body = JsonSerializer.Serialize(new { agreementId = "agr-wake", msn = "msn-prod", eventId = "evt-wake", eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow })
        };

        Assert.Equal(200, await call.Webhook());

        var woken = Stopwatch.StartNew();
        await signal.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(woken.Elapsed < TimeSpan.FromSeconds(3), "The webhook did not wake the background work.");
    }

    [Fact]
    public async Task TheShopWebhook_AnswersWithoutWaitingForTheConfirmationPdf_AndWakesTheWork()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var orderId = await SeedOrderAsync(db, OrderStatus.Pending);
        var pdfStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken ct) =>
            {
                pdfStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return Array.Empty<byte>();
            });
        var signal = new ShopWorkSignal();

        var call = ShopWebhook(db, ShopEvent("garge-order-work", "AUTHORIZED", "psp-slow"), signal, services =>
        {
            services.AddSingleton(pdf.Object);
            services.AddSingleton<IEmailService>(new RecordingEmail());
            services.AddSingleton<IOrderEmailService, OrderEmailService>();
            services.AddSingleton<IInvoiceService, InvoiceService>();
        });

        Assert.Equal(200, await call.Webhook().WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.False(pdfStarted.Task.IsCompleted);
        Assert.Equal(OrderStatus.Reserved, (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct)).Status);
        var woken = Stopwatch.StartNew();
        await signal.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(woken.Elapsed < TimeSpan.FromSeconds(3), "The webhook did not wake the background work.");
    }

    [Fact]
    public async Task AReservationAndItsCapture_SendOneConfirmation_AndOneInvoice() => await RunAsync(async options =>
    {
        await using var db = new ApplicationDbContext(options);
        var orderId = await SeedOrderAsync(db, OrderStatus.Pending);
        var email = new RecordingEmail();
        await using var services = Services(options, email);
        var work = services.GetRequiredService<ShopWork>();
        var signal = new ShopWorkSignal();

        Assert.Equal(200, await ShopWebhook(db, ShopEvent("garge-order-work", "AUTHORIZED", "psp-1"), signal).Webhook());
        await work.RunAsync(Ct);
        await work.RunAsync(Ct);
        // Vipps sends the reservation again, then the capture.
        Assert.Equal(200, await ShopWebhook(db, ShopEvent("garge-order-work", "AUTHORIZED", "psp-1"), signal).Webhook());
        Assert.Equal(200, await ShopWebhook(db, ShopEvent("garge-order-work", "CAPTURED", "psp-2"), signal).Webhook());
        await work.RunAsync(Ct);
        await work.RunAsync(Ct);

        Assert.Equal((1, 1), (Confirmations(email), InvoiceEmails(email)));
        var order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct);
        Assert.Equal((OrderStatus.Paid, 1), (order.Status, order.ConfirmationAttempts));
        Assert.NotNull(order.ConfirmationSentAt);
    });

    [Fact]
    public async Task TwoWorkers_TryingOneConfirmation_SendItOnce() => await RunAsync(async options =>
    {
        int orderId;
        await using (var db = new ApplicationDbContext(options)) orderId = await SeedOrderAsync(db, OrderStatus.Reserved);
        var email = new RecordingEmail();
        email.HoldFirstSend();
        await using var first = Services(options, email);
        await using var second = Services(options, email);

        var holding = Task.Run(() => first.CreateScope().ServiceProvider.GetRequiredService<IOrderEmailService>().TrySendOrderConfirmedAsync(orderId, 0, Ct), Ct);
        await email.FirstSendEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var other = await second.CreateScope().ServiceProvider.GetRequiredService<IOrderEmailService>().TrySendOrderConfirmedAsync(orderId, 0, Ct);
        email.Release();

        Assert.True(await holding);
        Assert.False(other);
        Assert.Equal(1, Confirmations(email));
    });

    [Fact]
    public async Task TwoWorkers_ResendingOneInvoiceEmail_SendItOnce() => await RunAsync(async options =>
    {
        await using (var db = new ApplicationDbContext(options))
        {
            var orderId = await SeedOrderAsync(db, OrderStatus.Paid);
            await db.Orders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.ConfirmationSentAt, DateTime.UtcNow), Ct);
            db.Invoices.Add(new Invoice { OrderId = orderId, AmountInOre = 50000, IssuedAt = DateTime.UtcNow.AddMinutes(-30), PdfData = [1, 2, 3] });
            await db.SaveChangesAsync(Ct);
        }
        var email = new RecordingEmail();
        email.HoldFirstSend();
        // The first worker has read the unsent invoice and waits before its claim, while the second claims and sends it.
        var claim = new HoldInvoiceEmailClaim();
        await using var first = Services(new DbContextOptionsBuilder<ApplicationDbContext>(options).AddInterceptors(claim).Options, email);
        await using var second = Services(options, email);

        var late = Task.Run(() => first.CreateScope().ServiceProvider.GetRequiredService<IInvoiceService>().RetryMissingPdfsAsync(Ct), Ct);
        await claim.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var sending = Task.Run(() => second.CreateScope().ServiceProvider.GetRequiredService<IInvoiceService>().RetryMissingPdfsAsync(Ct), Ct);
        await email.FirstSendEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        claim.Release.TrySetResult();
        await late.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        email.Release();
        await sending;

        Assert.Equal(1, InvoiceEmails(email));
    });

    [Fact]
    public async Task TheSweep_SendsTheConfirmationsACrashLeftUnsent_WhenTheyAreDue() => await RunAsync(async options =>
    {
        int neverTried, crashedInATry, triedJustNow;
        await using (var db = new ApplicationDbContext(options))
        {
            // Saved by the webhook, which stopped before its nudge, and one claimed by an instance that stopped while sending.
            neverTried = await SeedOrderAsync(db, OrderStatus.Reserved, reference: "r1");
            crashedInATry = await SeedOrderAsync(db, OrderStatus.Paid, attempts: 1, attemptedAt: DateTime.UtcNow.AddMinutes(-5), reference: "r2");
            triedJustNow = await SeedOrderAsync(db, OrderStatus.Reserved, attempts: 1, attemptedAt: DateTime.UtcNow, reference: "r3");
        }
        var email = new RecordingEmail();
        await using var services = Services(options, email);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Equal([$"Order #{neverTried}", $"Order #{crashedInATry}"],
            email.Sent.Where(s => s.Subject.StartsWith("Order #")).Select(s => s.Subject.Split(' ')[0] + " " + s.Subject.Split(' ')[1]).Order());
        await using var check = new ApplicationDbContext(options);
        Assert.Null((await check.Orders.SingleAsync(o => o.Id == triedJustNow, Ct)).ConfirmationSentAt);
    });

    [Fact]
    public async Task TheSweep_InvoicesAPaidOrderThatHasNoInvoice_Once() => await RunAsync(async options =>
    {
        int orderId;
        await using (var db = new ApplicationDbContext(options))
        {
            orderId = await SeedOrderAsync(db, OrderStatus.Paid);
            await db.Orders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.ConfirmationSentAt, DateTime.UtcNow), Ct);
        }
        var email = new RecordingEmail();
        await using var services = Services(options, email);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        await using var check = new ApplicationDbContext(options);
        var invoice = await check.Invoices.AsNoTracking().SingleAsync(i => i.OrderId == orderId, Ct);
        Assert.True(invoice.PdfData.Length > 0);
        Assert.NotNull(invoice.EmailedAt);
        Assert.Equal(1, InvoiceEmails(email));
    });

    [Fact]
    public async Task TheSweep_SendsNoConfirmationToADeletedAccount() => await RunAsync(async options =>
    {
        await using (var db = new ApplicationDbContext(options)) await SeedOrderAsync(db, OrderStatus.Reserved, deleted: true);
        var email = new RecordingEmail();
        await using var services = Services(options, email);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Empty(email.Sent);
    });

    private static async Task<int> SeedSubscriptionAsync(ApplicationDbContext db, SubscriptionStatus status, SubscriptionChargeNotice notice = SubscriptionChargeNotice.None)
    {
        if (!await db.AppSettings.AnyAsync(Ct)) db.AppSettings.Add(new AppSettings { Id = 1, CompanyName = "Garge" });
        db.Users.Add(new User { Id = "buyer", UserName = "buyer", Email = "buyer@example.com", FirstName = "Ada", LastName = "Buyer" });
        db.Products.Add(new Product { Id = 1, Name = "Garge Basic", PriceInOre = 29900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true });
        var sub = new Subscription { UserId = "buyer", ProductId = 1, VippsAgreementId = "agr-work", Status = status, ChargeNotice = notice, ActivationEmailedAt = notice == SubscriptionChargeNotice.None ? null : DateTime.UtcNow };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(Ct);
        return sub.Id;
    }

    [Fact]
    public async Task TheSweep_SendsTheActivationEmailOnce() => await RunAsync(async options =>
    {
        await using (var db = new ApplicationDbContext(options)) await SeedSubscriptionAsync(db, SubscriptionStatus.Active);
        var email = new RecordingEmail();
        await using var services = Services(options, email);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Single(email.Sent, s => s.Subject.StartsWith("Subscription confirmed"));
    });

    [Fact]
    public async Task TheSweep_SendsTheEmailACountedChargeFailureOwes_Once() => await RunAsync(async options =>
    {
        int subId;
        await using (var db = new ApplicationDbContext(options)) subId = await SeedSubscriptionAsync(db, SubscriptionStatus.Stopped, SubscriptionChargeNotice.StoppedForNonPayment);
        var email = new RecordingEmail();
        await using var services = Services(options, email);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Single(email.Sent);
        Assert.StartsWith("Subscription stopped", email.Sent[0].Subject);
        await using var check = new ApplicationDbContext(options);
        Assert.Equal(SubscriptionChargeNotice.None, (await check.Subscriptions.SingleAsync(s => s.Id == subId, Ct)).ChargeNotice);
    });

    private static async Task<Mock<ISecurityNotifier>> AdminAsync(ApplicationDbContext db)
    {
        db.Users.Add(new User { Id = "admin-1", UserName = "admin", Email = "admin@example.com", FirstName = "Ada", LastName = "Admin" });
        db.Roles.Add(new Microsoft.AspNetCore.Identity.IdentityRole { Id = "role-admin", Name = "Admin", NormalizedName = "ADMIN" });
        await db.SaveChangesAsync(Ct);
        db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<string> { UserId = "admin-1", RoleId = "role-admin" });
        await db.SaveChangesAsync(Ct);
        var notifier = new Mock<ISecurityNotifier>();
        notifier.Setup(n => n.NotifyUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return notifier;
    }

    [Fact]
    public async Task AConfirmationThatGaveUp_TellsTheAdminsOnce() => await RunAsync(async options =>
    {
        int orderId;
        Mock<ISecurityNotifier> notifier;
        await using (var db = new ApplicationDbContext(options))
        {
            orderId = await SeedOrderAsync(db, OrderStatus.Reserved, attempts: WorkRetry.MaxAttempts, attemptedAt: DateTime.UtcNow.AddHours(-7));
            notifier = await AdminAsync(db);
        }
        var email = new RecordingEmail();
        await using var services = Services(options, email, notifier: notifier.Object);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Empty(email.Sent);
        notifier.Verify(n => n.NotifyUserAsync("admin-1", It.IsAny<string>(), It.Is<string>(m => m.Contains($"order #{orderId}")),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    });

    [Fact]
    public async Task AnInvoicePdfThatKeptFailingForAWeek_TellsTheAdminsOnce_AndIsNotTriedAgain_TillAnAdminMakesIt() => await RunAsync(async options =>
    {
        int orderId, invoiceId;
        Mock<ISecurityNotifier> notifier;
        await using (var db = new ApplicationDbContext(options))
        {
            orderId = await SeedOrderAsync(db, OrderStatus.Paid);
            await db.Orders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.ConfirmationSentAt, DateTime.UtcNow), Ct);
            var invoice = new Invoice
            {
                OrderId = orderId, AmountInOre = 50000, IssuedAt = DateTime.UtcNow.AddDays(-8), PdfData = [],
                PdfAttempts = 40, PdfAttemptedAt = DateTime.UtcNow.AddHours(-7)
            };
            db.Invoices.Add(invoice);
            await db.SaveChangesAsync(Ct);
            invoiceId = invoice.Id;
            notifier = await AdminAsync(db);
        }
        var failing = new Mock<IPdfRenderer>();
        failing.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("render failed"));
        var email = new RecordingEmail();
        await using var services = Services(options, email, failing.Object, notifier.Object);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        failing.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        notifier.Verify(n => n.NotifyUserAsync("admin-1", It.IsAny<string>(), It.Is<string>(m => m.Contains($"PDF of invoice #{invoiceId:D4}")),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);

        // The regenerate in admin still makes it.
        await using var working = Services(options, email);
        await working.CreateScope().ServiceProvider.GetRequiredService<IInvoiceService>().GenerateAndStoreAsync(orderId, skipRetryWait: true);
        await using var check = new ApplicationDbContext(options);
        Assert.True((await check.Invoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId, Ct)).PdfData.Length > 0);
    });

    [Fact]
    public async Task AnInvoiceEmail_IsStillTriedLongAfterItsTriesRanOut_WithinTheWeek() => await RunAsync(async options =>
    {
        await using (var db = new ApplicationDbContext(options))
        {
            var orderId = await SeedOrderAsync(db, OrderStatus.Paid);
            await db.Orders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.ConfirmationSentAt, DateTime.UtcNow), Ct);
            db.Invoices.Add(new Invoice
            {
                OrderId = orderId, AmountInOre = 50000, IssuedAt = DateTime.UtcNow.AddDays(-2), PdfData = [1, 2, 3],
                EmailAttempts = WorkRetry.MaxAttempts, EmailAttemptedAt = DateTime.UtcNow.AddHours(-7)
            });
            await db.SaveChangesAsync(Ct);
        }
        var email = new RecordingEmail();
        await using var services = Services(options, email);

        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Equal(1, InvoiceEmails(email));
    });

    [Fact]
    public async Task AStoppedSubscriptionsActivation_SendsNoActivationEmail_AndTellsTheAdminsOnce() => await RunAsync(async options =>
    {
        await using var db = new ApplicationDbContext(options);
        await SeedSubscriptionAsync(db, SubscriptionStatus.Stopped);
        var notifier = await AdminAsync(db);
        var vipps = new Mock<IVippsService>();
        vipps.Setup(v => v.GetAgreementAsync("agr-work", It.IsAny<bool?>())).ReturnsAsync(new VippsAgreement { Id = "agr-work", Status = "ACTIVE" });
        var push = new Mock<IWebPushService>();
        push.Setup(p => p.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var call = new VippsWebhookCall(db, GargeVippsWebhooks.SubscriptionSlot, WebhookSettings, services =>
        {
            services.AddSingleton(vipps.Object);
            services.AddSingleton(push.Object);
        })
        {
            Body = JsonSerializer.Serialize(new { agreementId = "agr-work", msn = "msn-prod", eventId = "evt-stopped", eventType = "recurring.agreement-activated.v1", occurred = DateTime.UtcNow })
        };
        var email = new RecordingEmail();
        await using var services = Services(options, email, notifier: notifier.Object, vipps: vipps.Object);

        Assert.Equal(200, await call.Webhook());
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Empty(email.Sent);
        notifier.Verify(n => n.NotifyUserAsync("admin-1", "Vipps event for a stopped subscription", It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    });

    [Fact]
    public async Task AFailureCountedWhileTheLastOneIsEmailed_GetsItsOwnEmail() => await RunAsync(async options =>
    {
        int subId;
        await using (var db = new ApplicationDbContext(options))
        {
            subId = await SeedSubscriptionAsync(db, SubscriptionStatus.Active);
            var sub = await db.Subscriptions.SingleAsync(Ct);
            sub.ActivationEmailedAt = DateTime.UtcNow;
            SubscriptionChargeNotices.Owe(db, sub, SubscriptionChargeNotice.ChargeFailed);
            await db.SaveChangesAsync(Ct);
        }
        var email = new RecordingEmail();
        email.HoldFirstSend();
        await using var services = Services(options, email);

        var sending = Task.Run(() => services.GetRequiredService<ShopWork>().RunAsync(Ct), Ct);
        await email.FirstSendEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        // The webhook counts the next failure while the first email is out, with the notice values it loaded.
        await using (var webhook = new ApplicationDbContext(options))
        {
            var sub = await webhook.Subscriptions.SingleAsync(s => s.Id == subId, Ct);
            SubscriptionChargeNotices.Owe(webhook, sub, SubscriptionChargeNotice.ChargeFailed);
            await webhook.SaveChangesAsync(Ct);
        }
        email.Release();
        await sending;
        await services.GetRequiredService<ShopWork>().RunAsync(Ct);

        Assert.Equal(2, email.Sent.Count(s => s.Subject.Contains("payment failed")));
    });

    [Fact]
    public async Task TheMigration_MarksWhatTheWebhookAlreadySent_AndLeavesPendingOrdersAndSubscriptionsToTheWork()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_work_mig_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261223234813_InvoiceBuyerSnapshot", cancellationToken: Ct);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                    "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "FirstName", "LastName",
                    "EmailVerificationAttempts", "PasswordResetAttempts", "CreatedAt", "IsDeleted")
                VALUES ('u', 'u', 'U', 'kari@example.com', 'KARI@EXAMPLE.COM', true, false, false, true, 0, 'Kari', 'Nordmann', 0, 0, now(), false);
                INSERT INTO "Products" ("Id", "Name", "PriceInOre", "Interval", "IsActive", "CreatedAt") VALUES (1, 'Garge Basic', 4900, 0, true, now());
                INSERT INTO "Orders" ("Id", "UserId", "Status", "TotalInOre", "CreatedAt", "UpdatedAt")
                VALUES (1, 'u', 0, 9900, now(), now()), (2, 'u', 4, 9900, now(), now()), (3, 'u', 1, 9900, now(), now());
                INSERT INTO "Subscriptions" ("Id", "UserId", "ProductId", "VippsAgreementId", "Status", "CreatedAt", "UpdatedAt")
                VALUES (1, 'u', 1, 'agr-pending', 0, now(), now()), (2, 'u', 1, 'agr-active', 1, now(), now());
                """, Ct);

            await migrator.MigrateAsync("20261224124747_ShopWorkInBackground", cancellationToken: Ct);

            Assert.Equal([1], await db.Orders.AsNoTracking().Where(o => o.ConfirmationSentAt == null).Select(o => o.Id).ToListAsync(Ct));
            Assert.Equal([1], await db.Subscriptions.AsNoTracking().Where(s => s.ActivationEmailedAt == null).Select(s => s.Id).ToListAsync(Ct));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
