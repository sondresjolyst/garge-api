using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SjolystInnovation.AppKit.Pdf;
using Xunit;

namespace garge_api.Tests;

public class InvoiceServiceTests
{
    private static (InvoiceService svc, ApplicationDbContext db, Mock<IEmailService> email, Mock<IPdfRenderer> pdf) Create(
        Mock<IPdfRenderer>? pdfRenderer = null, Mock<IVippsService>? vipps = null, Func<ApplicationDbContext, IVatThresholdService>? vat = null,
        string? dbName = null)
    {
        var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(dbName ?? Guid.NewGuid().ToString()).Options);

        var serviceProvider = new Mock<IServiceProvider>();
        serviceProvider.Setup(sp => sp.GetService(typeof(ApplicationDbContext))).Returns(db);
        if (vipps != null)
            serviceProvider.Setup(sp => sp.GetService(typeof(IVippsService))).Returns(vipps.Object);
        if (vat != null)
            serviceProvider.Setup(sp => sp.GetService(typeof(IVatThresholdService))).Returns(vat(db));

        var scope = new Mock<IServiceScope>();
        scope.SetupGet(s => s.ServiceProvider).Returns(serviceProvider.Object);

        var scopeFactory = new Mock<IServiceScopeFactory>();
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()))
            .ReturnsAsync(true);
        var pdf = pdfRenderer ?? new Mock<IPdfRenderer>();
        if (pdfRenderer == null)
        {
            pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new byte[] { 1, 2, 3 });
        }

        var svc = new InvoiceService(scopeFactory.Object, email.Object, pdf.Object,
            NullLogger<InvoiceService>.Instance);
        return (svc, db, email, pdf);
    }

    private static async Task<Order> SeedPaidOrderAsync(ApplicationDbContext db)
    {
        await db.AppSettings.AddAsync(new AppSettings { Id = 1, CompanyName = "Garge" });
        await db.Users.AddAsync(new User
        {
            Id = "user-1", Email = "buyer@example.com", UserName = "buyer@example.com",
            FirstName = "Sondre", LastName = "Sjølyst"
        });
        var order = new Order
        {
            UserId = "user-1", TotalInOre = 50000, Status = OrderStatus.Paid
        };
        await db.Orders.AddAsync(order);
        await db.SaveChangesAsync();

        var item = new ShopItem { Id = 1, Name = "Garge Sensor", PriceInOre = 50000, IsActive = true };
        await db.ShopItems.AddAsync(item);
        await db.OrderItems.AddAsync(new OrderItem
        {
            OrderId = order.Id, ShopItemId = 1, Quantity = 1,
            PriceAtPurchaseInOre = 50000, UnitPriceExclVatInOre = 50000, VatPercentage = 0
        });
        await db.SaveChangesAsync();
        return order;
    }

    [Fact]
    public async Task GenerateAndStoreAsync_ExistingNonEmptyInvoice_ShortCircuits()
    {
        var (svc, db, email, pdf) = Create();
        var order = await SeedPaidOrderAsync(db);
        var existing = new Invoice { OrderId = order.Id, IssuedAt = DateTime.UtcNow.AddMinutes(-5), PdfData = [9, 9, 9] };
        db.Invoices.Add(existing);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var returnedId = await svc.GenerateAndStoreAsync(order.Id);

        Assert.Equal(existing.Id, returnedId);
        Assert.Single(db.Invoices);
        Assert.Equal(new byte[] { 9, 9, 9 }, db.Invoices.Single().PdfData);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_NoExistingInvoice_RendersAndEmails()
    {
        var (svc, db, email, pdf) = Create();
        var order = await SeedPaidOrderAsync(db);

        var id = await svc.GenerateAndStoreAsync(order.Id);

        var saved = await db.Invoices.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(id, saved.Id);
        Assert.Equal(new byte[] { 1, 2, 3 }, saved.PdfData);
        // The data export lists invoice amounts, so an order invoice stores the order total.
        Assert.Equal(order.TotalInOre, saved.AmountInOre);
        Assert.NotEqual(0, saved.AmountInOre);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        email.Verify(e => e.SendEmailAsync(
            "buyer@example.com",
            It.Is<string>(s => s.Contains($"#{id:D4}")),
            It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a.Count == 1)), Times.Once);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_RenderThrows_KeepsTheSaleForTheRetry()
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("chromium gone"));
        var (svc, db, email, _) = Create(pdf);
        var order = await SeedPaidOrderAsync(db);

        await Assert.ThrowsAsync<Exception>(() => svc.GenerateAndStoreAsync(order.Id));

        var kept = await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(order.TotalInOre, kept.AmountInOre);
        Assert.Empty(kept.PdfData);
        Assert.NotNull(kept.PdfAttemptedAt);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_PdfBeingMade_WithoutSkippingTheWait_ShortCircuits()
    {
        // Another caller started the PDF moments ago. Making it again would email twice.
        var (svc, db, email, pdf) = Create();
        var order = await SeedPaidOrderAsync(db);
        var inProgress = new Invoice { OrderId = order.Id, IssuedAt = DateTime.UtcNow, PdfData = [], PdfAttemptedAt = DateTime.UtcNow };
        db.Invoices.Add(inProgress);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var id = await svc.GenerateAndStoreAsync(order.Id);

        Assert.Equal(inProgress.Id, id);
        Assert.Single(db.Invoices);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_IssuedInvoice_SkippingTheWait_IsKeptAsItIs()
    {
        var (svc, db, email, pdf) = Create();
        var order = await SeedPaidOrderAsync(db);
        var issuedAt = DateTime.UtcNow.AddDays(-1);
        var existing = new Invoice { OrderId = order.Id, IssuedAt = issuedAt, PdfData = [9, 9, 9] };
        db.Invoices.Add(existing);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var id = await svc.GenerateAndStoreAsync(order.Id, skipRetryWait: true);

        Assert.Equal(existing.Id, id);
        var saved = await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 9, 9, 9 }, saved.PdfData);
        Assert.Equal(issuedAt, saved.IssuedAt);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_PdfBeingMade_SkippingTheWait_MakesItAndEmails()
    {
        // An admin makes a missing PDF at once instead of waiting for the retry job.
        var (svc, db, email, pdf) = Create();
        var order = await SeedPaidOrderAsync(db);
        var pending = new Invoice { OrderId = order.Id, IssuedAt = DateTime.UtcNow, PdfData = [], PdfAttemptedAt = DateTime.UtcNow };
        db.Invoices.Add(pending);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var id = await svc.GenerateAndStoreAsync(order.Id, skipRetryWait: true);

        Assert.Equal(pending.Id, id);
        Assert.Equal(new byte[] { 1, 2, 3 }, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).PdfData);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Once);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_PdfStoredByAnotherCallerWhileRendering_KeepsTheStoredOne()
    {
        // The retry job can store the PDF while an admin's render is still running.
        var dbName = Guid.NewGuid().ToString();
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken _) =>
            {
                await using var other = new ApplicationDbContext(
                    new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(dbName).Options);
                (await other.Invoices.SingleAsync()).PdfData = [7, 7, 7];
                await other.SaveChangesAsync();
                return new byte[] { 1, 2, 3 };
            });
        var (svc, db, email, _) = Create(pdf, dbName: dbName);
        var order = await SeedPaidOrderAsync(db);
        db.Invoices.Add(new Invoice { OrderId = order.Id, IssuedAt = DateTime.UtcNow, PdfData = [] });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id, skipRetryWait: true);

        Assert.Equal(new byte[] { 7, 7, 7 }, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).PdfData);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task GenerateAndStoreAsync_OrderMissing_Throws()
    {
        var (svc, _, _, _) = Create();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.GenerateAndStoreAsync(orderId: 99999));
    }

    private static async Task<garge_api.Models.Subscription.Subscription> SeedSubscriptionAsync(ApplicationDbContext db)
    {
        await db.AppSettings.AddAsync(new AppSettings { Id = 1, CompanyName = "Garge" });
        await db.Users.AddAsync(new User
        {
            Id = "user-sub", Email = "buyer@example.com", UserName = "buyer@example.com",
            FirstName = "Sondre", LastName = "Sjølyst"
        });
        var product = new garge_api.Models.Subscription.Product
        {
            Id = 9, Name = "Garge Basic", PriceInOre = 29900,
            Interval = garge_api.Models.Subscription.BillingInterval.Monthly,
            Type = garge_api.Models.Subscription.ProductType.Primary,
            IsActive = true,
        };
        await db.Products.AddAsync(product);
        var subscription = new garge_api.Models.Subscription.Subscription
        {
            UserId = "user-sub",
            ProductId = product.Id,
            VippsAgreementId = "agr-test",
            Status = garge_api.Models.Subscription.SubscriptionStatus.Active,
        };
        await db.Subscriptions.AddAsync(subscription);
        await db.SaveChangesAsync();
        return subscription;
    }

    [Fact]
    public async Task GenerateForSubscriptionChargeAsync_HappyPath_RendersAndEmails()
    {
        var (svc, db, email, pdf) = Create();
        var subscription = await SeedSubscriptionAsync(db);

        var id = await svc.GenerateForSubscriptionChargeAsync(
            subscription.Id, "charge-1", amountInOre: 29900, occurredAt: DateTime.UtcNow);

        var saved = await db.Invoices.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(id, saved.Id);
        Assert.Equal(subscription.Id, saved.SubscriptionId);
        Assert.Equal("charge-1", saved.VippsChargeId);
        Assert.Equal(29900, saved.AmountInOre);
        Assert.Null(saved.OrderId);
        Assert.Equal(new byte[] { 1, 2, 3 }, saved.PdfData);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        email.Verify(e => e.SendEmailAsync(
            "buyer@example.com",
            It.Is<string>(s => s.Contains($"#{id:D4}")),
            It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a.Count == 1)), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateForSubscriptionChargeAsync_MissingAddress_IsFetchedFromTheSubscriptionsEnvironment(bool isTest)
    {
        var vipps = new Mock<IVippsService>();
        vipps.Setup(v => v.GetAgreementAsync("agr-test", isTest))
            .ReturnsAsync(new VippsAgreement { Id = "agr-test", Sub = "sub-env" });
        vipps.Setup(v => v.GetUserInfoAsync("sub-env", isTest))
            .ReturnsAsync(new VippsUserInfo { Address = new VippsAddress { Formatted = "Storgata 1, 0155 Oslo" } });
        var (svc, db, _, _) = Create(vipps: vipps);
        var subscription = await SeedSubscriptionAsync(db);
        subscription.IsTest = isTest;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-env", 29900, DateTime.UtcNow);

        var saved = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Storgata 1, 0155 Oslo", saved.BillingAddress);
    }

    [Fact]
    public async Task GenerateForSubscriptionChargeAsync_DuplicateChargeId_ShortCircuits()
    {
        var (svc, db, email, pdf) = Create();
        var subscription = await SeedSubscriptionAsync(db);

        var first = await svc.GenerateForSubscriptionChargeAsync(
            subscription.Id, "charge-dup", 29900, DateTime.UtcNow);
        var second = await svc.GenerateForSubscriptionChargeAsync(
            subscription.Id, "charge-dup", 29900, DateTime.UtcNow);

        Assert.Equal(first, second);
        Assert.Single(db.Invoices);
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        email.Verify(e => e.SendEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Once);
    }

    [Fact]
    public async Task GenerateForSubscriptionChargeAsync_RenderFails_KeepsTheSaleForTheRetry()
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("chromium gone"));
        var (svc, db, _, _) = Create(pdf);
        var subscription = await SeedSubscriptionAsync(db);

        await Assert.ThrowsAsync<Exception>(() =>
            svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-fail", 29900, DateTime.UtcNow));

        var kept = await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("charge-fail", 29900), (kept.VippsChargeId, kept.AmountInOre));
        Assert.Empty(kept.PdfData);
    }

    [Fact]
    public async Task RetryMissingPdfs_MakesFailedPdfsAndEmailsThem_LeavesOnesBeingMade()
    {
        var (svc, db, email, pdf) = Create();
        var order = await SeedPaidOrderAsync(db);
        var failed = new Invoice { OrderId = order.Id, AmountInOre = order.TotalInOre, IssuedAt = DateTime.UtcNow.AddHours(-1), PdfData = [],
            PdfAttemptedAt = DateTime.UtcNow - InvoiceService.PdfRetryAfter - TimeSpan.FromMinutes(1) };
        db.Invoices.Add(failed);
        var subscription = new garge_api.Models.Subscription.Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr-r" };
        db.Subscriptions.Add(subscription);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.Invoices.Add(new Invoice { SubscriptionId = subscription.Id, VippsChargeId = "charge-busy", AmountInOre = 29900, IssuedAt = DateTime.UtcNow,
            PdfData = [], PdfAttemptedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, await svc.RetryMissingPdfsAsync());

        var made = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == failed.Id, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, made.PdfData);
        Assert.Equal(failed.IssuedAt, made.IssuedAt);
        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Once);
        Assert.Empty((await db.Invoices.AsNoTracking().SingleAsync(i => i.VippsChargeId == "charge-busy", TestContext.Current.CancellationToken)).PdfData);
    }

    private static (InvoiceService svc, ApplicationDbContext db, List<string> html) CreateCapturingHtml()
    {
        var html = new List<string>();
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Callback<string, CancellationToken>((h, _) => html.Add(h)).ReturnsAsync(new byte[] { 1 });
        var (svc, db, _, _) = Create(pdf);
        return (svc, db, html);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 25)]
    [InlineData(1, 25)]
    public async Task SubscriptionInvoice_TakesTheRateOfTheCaptureDate_NotOfToday(int minutesFromRegistration, int expected)
    {
        var (svc, db, _, _) = Create();
        var subscription = await SeedSubscriptionAsync(db);
        var registered = DateTime.UtcNow.AddDays(-2);
        var settings = await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken);
        settings.VatEnabled = true;
        settings.VatRegisteredFrom = registered;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        // The webhook is handled now, long after the capture.
        await svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-late", 29900, registered.AddMinutes(minutesFromRegistration));

        Assert.Equal(expected, (await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).VatPercentage);
    }

    [Fact]
    public async Task SubscriptionInvoice_WithVatOff_HasNoVat()
    {
        var (svc, db, _, _) = Create();
        var subscription = await SeedSubscriptionAsync(db);

        await svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-off", 29900, DateTime.UtcNow);

        Assert.Equal(0, (await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).VatPercentage);
    }

    [Fact]
    public async Task OrderInvoice_SoldBeforeVat_ShowsNoVatEvenAfterVatIsSwitchedOn()
    {
        var (svc, db, html) = CreateCapturingHtml();
        var order = await SeedPaidOrderAsync(db);
        (await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken)).VatEnabled = true;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id);

        Assert.DoesNotContain("excl. VAT", html.Single());
        Assert.Equal(0, (await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).VatPercentage);
    }

    [Fact]
    public async Task OrderInvoice_SoldWithVat_ShowsTheVatInsideThePrice()
    {
        var (svc, db, html) = CreateCapturingHtml();
        var order = await SeedPaidOrderAsync(db);
        var item = await db.OrderItems.SingleAsync(TestContext.Current.CancellationToken);
        item.UnitPriceExclVatInOre = 40000;
        item.VatPercentage = 25;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id);

        var page = html.Single();
        Assert.Contains("Subtotal excl. VAT</td><td class=\"r\">NOK " + MoneyFormat.Nok(40000), page);
        Assert.Contains("VAT 25%</td><td class=\"r\">NOK " + MoneyFormat.Nok(10000), page);
        Assert.Equal(25, (await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).VatPercentage);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 25)]
    public async Task SubscriptionInvoice_TakesTheVatOutOfTheCharge(bool vatEnabled, int vatPercent)
    {
        var (svc, db, html) = CreateCapturingHtml();
        var subscription = await SeedSubscriptionAsync(db);
        (await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken)).VatEnabled = vatEnabled;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-vat", 20000, DateTime.UtcNow);

        var invoice = await db.Invoices.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(20000, invoice.AmountInOre);
        Assert.Equal(vatPercent, invoice.VatPercentage);
        if (vatEnabled)
            Assert.Contains("VAT 25%</td><td class=\"r\">NOK " + MoneyFormat.Nok(4000), html.Single());
        else
            Assert.DoesNotContain("excl. VAT", html.Single());
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(25, false, true)]
    [InlineData(25, true, true)]
    [InlineData(0, false, false)]
    public async Task OrderInvoice_ShowsMvaOnlyWhenSoldWithVat(int lineVat, bool vatOnNow, bool expectMva)
    {
        var (svc, db, html) = CreateCapturingHtml();
        var order = await SeedPaidOrderAsync(db);
        var settings = await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken);
        settings.OrgNumber = "999 888 777";
        settings.VatEnabled = vatOnNow;
        var item = await db.OrderItems.SingleAsync(TestContext.Current.CancellationToken);
        item.VatPercentage = lineVat;
        item.UnitPriceExclVatInOre = lineVat > 0 ? 40000 : 50000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id);

        Assert.Equal(expectMva, html.Single().Contains("999 888 777 MVA"));
        Assert.Contains("999 888 777", html.Single());
    }

    [Fact]
    public async Task OrderInvoice_ShowsTheSellerAddressAsOneLine()
    {
        var (svc, db, html) = CreateCapturingHtml();
        var order = await SeedPaidOrderAsync(db);
        var settings = await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken);
        settings.PublicEmail = "post@garge.no";
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id);

        Assert.Contains(System.Web.HttpUtility.HtmlEncode("Mårvegen 21a, 4347 Lye"), html.Single());
        Assert.Contains("post@garge.no", html.Single());
    }

    [Fact]
    public async Task OrderInvoice_SplitsTheVatFromEachLineTotal()
    {
        // 3 x 49.02 kr = 147.06 kr. Split from the line total that is 117.65 kr plus 29.41 kr VAT.
        var (svc, db, html) = CreateCapturingHtml();
        var order = await SeedPaidOrderAsync(db);
        var item = await db.OrderItems.SingleAsync(TestContext.Current.CancellationToken);
        item.Quantity = 3;
        item.PriceAtPurchaseInOre = 4902;
        item.UnitPriceExclVatInOre = 3922;
        item.VatPercentage = 25;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id);

        Assert.Contains("Subtotal excl. VAT</td><td class=\"r\">NOK " + MoneyFormat.Nok(11765), html.Single());
        Assert.Contains("VAT 25%</td><td class=\"r\">NOK " + MoneyFormat.Nok(2941), html.Single());
    }

    private static VatThresholdService RealVat(ApplicationDbContext db)
    {
        var cache = new Mock<IAppSettingsCache>();
        cache.Setup(c => c.GetAsync()).ReturnsAsync(() => db.AppSettings.AsNoTracking().Single(x => x.Id == 1));
        return new VatThresholdService(db, new Mock<ISecurityNotifier>().Object, cache.Object, NullLogger<VatThresholdService>.Instance);
    }

    private static async Task<Invoice> OwedInvoiceAsync(ApplicationDbContext db)
    {
        var order = await SeedPaidOrderAsync(db);
        var invoice = new Invoice { OrderId = order.Id, AmountInOre = 5_100_000, IssuedAt = DateTime.UtcNow.AddDays(-2), EmailedAt = DateTime.UtcNow.AddDays(-2), PdfData = [1] };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice;
    }

    [Fact]
    public async Task MakingAMissingPdfAgain_KeepsTheInvoiceDate()
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.SetupSequence(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("chromium gone"))
            .ReturnsAsync(new byte[] { 1, 2, 3 });
        var (svc, db, _, _) = Create(pdf);
        var order = await SeedPaidOrderAsync(db);
        await Assert.ThrowsAsync<Exception>(() => svc.GenerateAndStoreAsync(order.Id));
        var issued = (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).IssuedAt;

        await Task.Delay(20, TestContext.Current.CancellationToken);
        await svc.GenerateAndStoreAsync(order.Id, skipRetryWait: true);

        Assert.Equal(new byte[] { 1, 2, 3 }, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).PdfData);

        Assert.Equal(issued, (await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).IssuedAt);
    }

    [Fact]
    public async Task NewInvoices_CheckTheVatThreshold_RegeneratedOnesDoNot()
    {
        var vat = new Mock<IVatThresholdService>();
        var (svc, db, _, _) = Create(vat: _ => vat.Object);
        var order = await SeedPaidOrderAsync(db);
        await svc.GenerateAndStoreAsync(order.Id);
        await svc.GenerateAndStoreAsync(order.Id, skipRetryWait: true);
        vat.Verify(v => v.CheckAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);

        var subVat = new Mock<IVatThresholdService>();
        var (subSvc, subDb, _, _) = Create(vat: _ => subVat.Object);
        var subscription = await SeedSubscriptionAsync(subDb);
        await subSvc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-check", 29900, DateTime.UtcNow);
        subVat.Verify(v => v.CheckAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AFailedThresholdCheck_DoesNotFailTheInvoice()
    {
        var vat = new Mock<IVatThresholdService>();
        vat.Setup(v => v.CheckAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        var (svc, db, _, _) = Create(vat: _ => vat.Object);
        var order = await SeedPaidOrderAsync(db);

        var id = await svc.GenerateAndStoreAsync(order.Id);

        Assert.True(id > 0);
    }

    private static (InvoiceService svc, ApplicationDbContext db, Mock<IEmailService> email, Dictionary<string, string> pages) CreateForCorrections(Mock<IPdfRenderer>? pdf = null)
    {
        var pages = new Dictionary<string, string>();
        if (pdf == null)
        {
            pdf = new Mock<IPdfRenderer>();
            pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, CancellationToken>((h, _) => pages[h.Contains("CREDIT NOTE") ? "credit" : h.Contains("Replaces invoice") ? "invoice" : "other"] = h)
                .ReturnsAsync((string h, CancellationToken _) => h.Contains("CREDIT NOTE") ? new byte[] { 2 } : new byte[] { 3 });
        }
        var (svc, db, email, _) = Create(pdf, vat: RealVat);
        return (svc, db, email, pages);
    }

    private static async Task TurnVatOnAsync(ApplicationDbContext db)
    {
        var settings = await db.AppSettings.SingleAsync();
        settings.VatEnabled = true;
        settings.OrgNumber = "999 888 777";
        await db.SaveChangesAsync();
    }

    private static async Task<(Invoice Sale, Order Order)> InvoicedOrderAsync(ApplicationDbContext db, int vatPercent = 0)
    {
        var order = await SeedPaidOrderAsync(db);
        var sale = new Invoice { OrderId = order.Id, AmountInOre = 50000, VatPercentage = vatPercent, IssuedAt = DateTime.UtcNow.AddDays(-1), EmailedAt = DateTime.UtcNow.AddDays(-1), PdfData = [1] };
        db.Invoices.Add(sale);
        await db.SaveChangesAsync();
        return (sale, order);
    }

    [Fact]
    public async Task RefundCredit_CreditsWhatWasPaidBackAndEmailsIt()
    {
        var (svc, db, email, _) = Create();
        var (sale, order) = await InvoicedOrderAsync(db, vatPercent: 25);
        order.RefundedInOre = 12500;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var noteId = await svc.CreditOrderRefundsAsync(order.Id);

        var note = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == noteId, TestContext.Current.CancellationToken);
        Assert.True(note.ForRefund);
        Assert.Equal(InvoiceKind.CreditNote, note.Kind);
        Assert.Equal((sale.Id, -12500, 25), (note.CreditsInvoiceId!.Value, note.AmountInOre, note.VatPercentage));
        Assert.Null(note.OrderId);
        Assert.NotEmpty(note.PdfData);
        Assert.NotNull(note.EmailedAt);
        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.Is<string>(t => t.Contains($"credit note #{note.Id:D4}")), It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a!.Single().FileName == $"credit-note-{note.Id:D4}.pdf")), Times.Once);
    }

    // A renderer that stores a PDF on the matching invoice through another context while it renders, as a second caller would.
    private static Mock<IPdfRenderer> RacingRenderer(string dbName, Func<Invoice, bool> raced, Func<string, bool> racedPage)
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string html, CancellationToken _) =>
            {
                if (!racedPage(html)) return new byte[] { 3 };
                await using var other = new ApplicationDbContext(
                    new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(dbName).Options);
                other.Invoices.AsEnumerable().Single(raced).PdfData = [9];
                await other.SaveChangesAsync();
                return new byte[] { 2 };
            });
        return pdf;
    }

    [Fact]
    public async Task RefundCredit_PdfStoredByAnotherCaller_IsEmailedOnceByTheRetry()
    {
        var dbName = Guid.NewGuid().ToString();
        var (svc, db, email, _) = Create(RacingRenderer(dbName, i => i.ForRefund, _ => true), dbName: dbName);
        var (_, order) = await InvoicedOrderAsync(db);
        order.RefundedInOre = 12500;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var noteId = await svc.CreditOrderRefundsAsync(order.Id);

        var note = await db.Invoices.SingleAsync(i => i.Id == noteId, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 9 }, note.PdfData);
        Assert.Null(note.EmailedAt);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);

        note.IssuedAt = DateTime.UtcNow.AddMinutes(-10);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.RetryMissingPdfsAsync(TestContext.Current.CancellationToken);

        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.Is<string>(t => t.Contains($"credit note #{noteId:D4}")), It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a!.Single().Content.SequenceEqual(new byte[] { 9 }))), Times.Once);
    }

    [Fact]
    public async Task RefundCredit_ShowsTheVatOfTheRefund()
    {
        var (svc, db, html) = CreateCapturingHtml();
        var (_, order) = await InvoicedOrderAsync(db, vatPercent: 25);
        order.RefundedInOre = 12500;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.CreditOrderRefundsAsync(order.Id);

        var page = html.Single();
        Assert.Contains("CREDIT NOTE", page);
        Assert.Contains("VAT 25%</td><td class=\"r\">NOK " + MoneyFormat.Nok(-2500), page);
        Assert.Contains("Total credited</td>", page);
    }

    [Fact]
    public async Task RefundCredit_CreditsOnlyWhatIsNew_AndNothingTwice()
    {
        var (svc, db, _, _) = Create();
        var (_, order) = await InvoicedOrderAsync(db);
        order.RefundedInOre = 10000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.CreditOrderRefundsAsync(order.Id);

        Assert.Null(await svc.CreditOrderRefundsAsync(order.Id));
        order.RefundedInOre = 50000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.CreditOrderRefundsAsync(order.Id);

        Assert.Equal([-10000, -40000], await db.Invoices.Where(i => i.ForRefund).OrderBy(i => i.Id).Select(i => i.AmountInOre).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RefundCredit_WithoutAnInvoiceYet_DoesNothing()
    {
        var (svc, db, _, _) = Create();
        var order = await SeedPaidOrderAsync(db);
        order.RefundedInOre = 10000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Null(await svc.CreditOrderRefundsAsync(order.Id));
        Assert.Empty(db.Invoices);
    }

    [Fact]
    public async Task RefundCredit_ForASubscriptionCharge_UsesTheChargesRefund()
    {
        var (svc, db, _, _) = Create();
        var subscription = await SeedSubscriptionAsync(db);
        var charge = new Invoice { SubscriptionId = subscription.Id, VippsChargeId = "chr-r", AmountInOre = 29900, RefundedInOre = 9900, IssuedAt = DateTime.UtcNow, EmailedAt = DateTime.UtcNow, PdfData = [1] };
        db.Invoices.Add(charge);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var noteId = await svc.CreditRefundsAsync(charge.Id);

        var note = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == noteId, TestContext.Current.CancellationToken);
        Assert.Equal((charge.Id, -9900), (note.CreditsInvoiceId!.Value, note.AmountInOre));
    }

    [Fact]
    public async Task RefundCredit_AfterAVatCorrection_CreditsTheNewInvoiceWithItsVat()
    {
        var (svc, db, _, _) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);
        await svc.GenerateVatCorrectionsAsync();
        var replacement = await db.Invoices.AsNoTracking().SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken);
        var order = await db.Orders.SingleAsync(o => o.Id == original.OrderId, TestContext.Current.CancellationToken);
        order.RefundedInOre = 100_000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.CreditOrderRefundsAsync(order.Id);

        var note = await db.Invoices.AsNoTracking().SingleAsync(i => i.ForRefund, TestContext.Current.CancellationToken);
        Assert.Equal((replacement.Id, -100_000, 25), (note.CreditsInvoiceId!.Value, note.AmountInOre, note.VatPercentage));
    }

    [Fact]
    public async Task RefundCredit_AfterAVatCorrection_CountsWhatWasCreditedOnTheNewInvoice()
    {
        var (svc, db, _, _) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);
        await svc.GenerateVatCorrectionsAsync();
        var order = await db.Orders.SingleAsync(o => o.Id == original.OrderId, TestContext.Current.CancellationToken);
        order.RefundedInOre = 10_000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.CreditOrderRefundsAsync(order.Id);

        order.RefundedInOre = 30_000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.CreditOrderRefundsAsync(order.Id);

        Assert.Equal([-10_000, -20_000], await db.Invoices.Where(i => i.ForRefund).OrderBy(i => i.Id).Select(i => i.AmountInOre).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RefundCredit_WhenLessIsRefundedThanCredited_CreditsNothing()
    {
        var (svc, db, _, _) = Create();
        var (_, order) = await InvoicedOrderAsync(db);
        order.RefundedInOre = 10000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.CreditOrderRefundsAsync(order.Id);
        order.RefundedInOre = 5000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Null(await svc.CreditOrderRefundsAsync(order.Id));
        Assert.Single(db.Invoices.Where(i => i.ForRefund));
    }

    [Fact]
    public async Task VatCorrection_AfterARefundWasCredited_CancelsOnlyWhatIsLeft()
    {
        var (svc, db, _, pages) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        var order = await db.Orders.SingleAsync(o => o.Id == original.OrderId, TestContext.Current.CancellationToken);
        order.RefundedInOre = 50_000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.CreditOrderRefundsAsync(order.Id);
        await TurnVatOnAsync(db);

        await svc.GenerateVatCorrectionsAsync();

        var correction = await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == original.Id && !i.ForRefund, TestContext.Current.CancellationToken);
        var replacement = await db.Invoices.AsNoTracking().SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken);
        Assert.Equal((-5_050_000, 5_050_000), (correction.AmountInOre, replacement.AmountInOre));
        Assert.Single(db.Invoices.Where(i => i.ForRefund));
        Assert.Contains($"#{correction.Id:D4}", pages["credit"]);
    }

    [Fact]
    public async Task RefundCredit_ThatBrevoRefused_IsSentAgainByTheRetryJob()
    {
        var (svc, db, email, _) = Create();
        var (_, order) = await InvoicedOrderAsync(db);
        order.RefundedInOre = 10000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()))
            .ReturnsAsync(false);
        var noteId = await svc.CreditOrderRefundsAsync(order.Id);
        var note = await db.Invoices.SingleAsync(i => i.Id == noteId, TestContext.Current.CancellationToken);
        Assert.Null(note.EmailedAt);

        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()))
            .ReturnsAsync(true);
        note.IssuedAt = DateTime.UtcNow.AddHours(-1);
        note.EmailAttemptedAt = note.IssuedAt;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.RetryMissingPdfsAsync();

        Assert.NotNull((await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == noteId, TestContext.Current.CancellationToken)).EmailedAt);
    }

    [Fact]
    public async Task RetryJob_CreditsARefundThatHasNoCreditNoteYet()
    {
        var (svc, db, _, _) = Create();
        var (sale, order) = await InvoicedOrderAsync(db);
        order.RefundedInOre = 20000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.RetryMissingPdfsAsync();

        var note = await db.Invoices.AsNoTracking().SingleAsync(i => i.ForRefund, TestContext.Current.CancellationToken);
        Assert.Equal((sale.Id, -20000), (note.CreditsInvoiceId!.Value, note.AmountInOre));
        await svc.RetryMissingPdfsAsync();
        Assert.Single(db.Invoices.Where(i => i.ForRefund));
    }

    [Fact]
    public async Task VatCorrections_WithVatOff_AreRefused()
    {
        var (svc, db, email, pages) = CreateForCorrections();
        await OwedInvoiceAsync(db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.GenerateVatCorrectionsAsync());
        Assert.Empty(pages);
        Assert.Equal(1, await db.Invoices.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task VatCorrection_PdfStoredByAnotherCaller_IsEmailedOnceByTheRetry()
    {
        var dbName = Guid.NewGuid().ToString();
        var (svc, db, email, _) = Create(
            RacingRenderer(dbName, i => i.CreditsInvoiceId != null && !i.ForRefund, h => h.Contains("CREDIT NOTE")), vat: RealVat, dbName: dbName);
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);

        Assert.Equal(1, await svc.GenerateVatCorrectionsAsync());

        var credit = await db.Invoices.SingleAsync(i => i.CreditsInvoiceId == original.Id, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 9 }, credit.PdfData);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.Is<string>(t => t.Contains("replaces invoice")), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);

        var stored = await db.Invoices.SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken);
        Assert.Null(stored.VatCorrectionEmailedAt);
        stored.VatCorrectedAt = DateTime.UtcNow.AddMinutes(-10);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.RetryMissingPdfsAsync(TestContext.Current.CancellationToken);

        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.Is<string>(t => t.Contains("replaces invoice")), It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a!.Count == 2 && a[0].Content.SequenceEqual(new byte[] { 9 }))), Times.Once);
    }

    [Fact]
    public async Task VatCorrections_MakeACreditNoteAndANewInvoiceWithVat_AndEmailBothOnce()
    {
        var (svc, db, email, pages) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);

        Assert.Equal(1, await svc.GenerateVatCorrectionsAsync());
        Assert.Equal(0, await svc.GenerateVatCorrectionsAsync());

        var credit = await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == original.Id, TestContext.Current.CancellationToken);
        var replacement = await db.Invoices.AsNoTracking().SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken);
        Assert.Equal((InvoiceKind.CreditNote, -5_100_000, 0), (credit.Kind, credit.AmountInOre, credit.VatPercentage));
        Assert.Equal((InvoiceKind.Invoice, 5_100_000, 25), (replacement.Kind, replacement.AmountInOre, replacement.VatPercentage));
        Assert.Equal(new byte[] { 2 }, credit.PdfData);
        Assert.Equal(new byte[] { 3 }, replacement.PdfData);
        Assert.Null(credit.OrderId);
        Assert.Null(replacement.OrderId);

        Assert.Contains($"Credit for invoice #{original.Id:D4}", pages["credit"]);
        Assert.Contains($"Invoice #{replacement.Id:D4} replaces it", pages["credit"]);
        var page = pages["invoice"];
        Assert.Contains($"#{replacement.Id:D4}", page);
        Assert.Contains($"Replaces invoice #{original.Id:D4}", page);
        Assert.Contains($"credited by credit note #{credit.Id:D4}", page);
        Assert.Contains("Garge Sensor", page);
        Assert.Contains("999 888 777 MVA", page);
        Assert.Contains("Subtotal excl. VAT</td><td class=\"r\">NOK " + MoneyFormat.Nok(4_080_000), page);
        Assert.Contains("VAT 25%</td><td class=\"r\">NOK " + MoneyFormat.Nok(1_020_000), page);
        Assert.Contains("nothing more to pay", page);

        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.Is<string>(t => t.Contains($"#{replacement.Id:D4}") && t.Contains($"#{original.Id:D4}")),
            It.IsAny<string>(), It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a.Count == 2)), Times.Once);
        var saved = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(saved.VatCorrectedAt);
        Assert.NotNull(saved.VatCorrectionEmailedAt);
        Assert.Equal(new byte[] { 1 }, saved.PdfData);
    }

    [Fact]
    public async Task VatCorrections_DoNotCountAsTurnover()
    {
        var (svc, db, _, _) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);
        var before = await RealVat(db).GetStatusAsync(DateTime.UtcNow);

        await svc.GenerateVatCorrectionsAsync();

        var after = await RealVat(db).GetStatusAsync(DateTime.UtcNow);
        Assert.Equal(before.TurnoverInOre, after.TurnoverInOre);
        var owed = Assert.Single(after.Owed);
        Assert.Equal(original.Id, owed.InvoiceId);
        Assert.NotNull(owed.CreditNoteId);
        Assert.NotNull(owed.ReplacementInvoiceId);
        Assert.NotNull(owed.CorrectedAt);
    }

    [Fact]
    public async Task VatCorrection_ForAPartlyRefundedSale_InvoicesWhatWasKept()
    {
        var (svc, db, _, pages) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        var order = await db.Orders.SingleAsync(o => o.Id == original.OrderId, TestContext.Current.CancellationToken);
        order.RefundedInOre = 50_000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await TurnVatOnAsync(db);

        await svc.GenerateVatCorrectionsAsync();

        // The correction swaps the whole 51 000 kr sale for an invoice with VAT, and the 500 kr refund that
        // had no credit note yet is credited against the new invoice, with its share of the VAT.
        var replacement = await db.Invoices.AsNoTracking().SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken);
        Assert.Equal(5_100_000, replacement.AmountInOre);
        Assert.Equal(-5_100_000, (await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == original.Id, TestContext.Current.CancellationToken)).AmountInOre);
        var refundNote = await db.Invoices.AsNoTracking().SingleAsync(i => i.ForRefund, TestContext.Current.CancellationToken);
        Assert.Equal((replacement.Id, -50_000, 25), (refundNote.CreditsInvoiceId!.Value, refundNote.AmountInOre, refundNote.VatPercentage));
        Assert.Contains("VAT 25%</td><td class=\"r\">NOK " + MoneyFormat.Nok(1_020_000), pages["invoice"]);
    }

    [Fact]
    public async Task VatCorrections_AreMadeInSaleOrder()
    {
        var (svc, db, _, _) = CreateForCorrections();
        var first = await OwedInvoiceAsync(db);
        var order2 = new Order { UserId = "user-1", TotalInOre = 10000, Status = OrderStatus.Paid };
        db.Orders.Add(order2);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var second = new Invoice { OrderId = order2.Id, AmountInOre = 10000, IssuedAt = DateTime.UtcNow.AddDays(-1), PdfData = [1] };
        db.Invoices.Add(second);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await TurnVatOnAsync(db);

        Assert.Equal(2, await svc.GenerateVatCorrectionsAsync());

        var firstCredit = (await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == first.Id, TestContext.Current.CancellationToken)).Id;
        var secondCredit = (await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == second.Id, TestContext.Current.CancellationToken)).Id;
        Assert.True(firstCredit < secondCredit);
    }

    [Fact]
    public async Task AVatCorrectionWhosePdfFailed_IsFinishedByTheRetryJob_AndEmailedOnce()
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.SetupSequence(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("chromium gone"))
            .ReturnsAsync(new byte[] { 2 })
            .ReturnsAsync(new byte[] { 3 });
        var (svc, db, email, _) = CreateForCorrections(pdf);
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);

        Assert.Equal(1, await svc.GenerateVatCorrectionsAsync());
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);

        var saved = await db.Invoices.SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken);
        saved.VatCorrectedAt = DateTime.UtcNow - InvoiceService.PdfRetryAfter - TimeSpan.FromMinutes(1);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await svc.RetryMissingPdfsAsync());
        Assert.Equal(0, await svc.RetryMissingPdfsAsync());

        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.IsAny<string>(), It.IsAny<string>(), It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a.Count == 2)), Times.Once);
        Assert.Equal(new byte[] { 2 }, (await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == original.Id, TestContext.Current.CancellationToken)).PdfData);
    }

    [Fact]
    public async Task AVatCorrectionWhoseNewInvoicePdfFailed_KeepsTheCreditNotePdf()
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.SetupSequence(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new byte[] { 2 })
            .ThrowsAsync(new Exception("chromium gone"))
            .ReturnsAsync(new byte[] { 3 });
        var (svc, db, email, _) = CreateForCorrections(pdf);
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);

        await svc.GenerateVatCorrectionsAsync();
        var saved = await db.Invoices.SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken);
        saved.VatCorrectedAt = DateTime.UtcNow - InvoiceService.PdfRetryAfter - TimeSpan.FromMinutes(1);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.RetryMissingPdfsAsync();

        Assert.Equal(new byte[] { 2 }, (await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == original.Id, TestContext.Current.CancellationToken)).PdfData);
        Assert.Equal(new byte[] { 3 }, (await db.Invoices.AsNoTracking().SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken)).PdfData);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Once);
    }

    private static void EmailAccepted(Mock<IEmailService> email, params bool[] results)
    {
        var setup = email.SetupSequence(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()));
        foreach (var r in results) setup = setup.ReturnsAsync(r);
    }

    private static async Task AgeAsync(ApplicationDbContext db, int invoiceId, TimeSpan by)
    {
        var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId, TestContext.Current.CancellationToken);
        invoice.IssuedAt -= by;
        invoice.EmailAttemptedAt -= by;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnOrderInvoiceEmailBrevoAccepted_IsRecorded()
    {
        var (svc, db, _, _) = Create();
        var order = await SeedPaidOrderAsync(db);

        await svc.GenerateAndStoreAsync(order.Id);

        Assert.NotNull((await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).EmailedAt);
    }

    [Fact]
    public async Task AnInvoiceEmailBrevoRefused_IsSentAgainByTheRetryJob_WithItsPdf_Once()
    {
        var (svc, db, email, pdf) = Create();
        EmailAccepted(email, false, true);
        var order = await SeedPaidOrderAsync(db);
        var id = await svc.GenerateAndStoreAsync(order.Id);
        Assert.Null((await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).EmailedAt);

        // Not before the retry delay, so a send in progress is not doubled.
        await svc.RetryMissingPdfsAsync();
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Once);

        await AgeAsync(db, id, InvoiceService.PdfRetryAfter + TimeSpan.FromMinutes(1));
        await svc.RetryMissingPdfsAsync();
        await svc.RetryMissingPdfsAsync();

        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.Is<string>(s => s.Contains($"#{id:D4}")), It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a.Single().Content.SequenceEqual(new byte[] { 1, 2, 3 }))), Times.Exactly(2));
        pdf.Verify(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.NotNull((await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).EmailedAt);
    }

    [Fact]
    public async Task ASubscriptionInvoiceEmailBrevoRefused_IsSentAgainByTheRetryJob()
    {
        var (svc, db, email, _) = Create();
        EmailAccepted(email, false, true);
        var subscription = await SeedSubscriptionAsync(db);
        var id = await svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-r", 29900, DateTime.UtcNow);
        await AgeAsync(db, id, InvoiceService.PdfRetryAfter + TimeSpan.FromMinutes(1));

        await svc.RetryMissingPdfsAsync();

        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.Is<string>(s => s.Contains($"#{id:D4}")), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Exactly(2));
        Assert.NotNull((await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).EmailedAt);
    }

    [Fact]
    public async Task TheRetryJob_GivesUpOnAnInvoiceEmailAfterSevenDays()
    {
        var (svc, db, email, _) = Create();
        EmailAccepted(email, false, true);
        var order = await SeedPaidOrderAsync(db);
        var id = await svc.GenerateAndStoreAsync(order.Id);
        await AgeAsync(db, id, InvoiceService.EmailRetryFor + TimeSpan.FromMinutes(1));

        await svc.RetryMissingPdfsAsync();

        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Once);
    }

    [Fact]
    public async Task TheRetryJob_SkipsAnInvoiceWhoseBuyerHasNoEmail()
    {
        var (svc, db, email, _) = Create();
        var order = await SeedPaidOrderAsync(db);
        (await db.Users.SingleAsync(TestContext.Current.CancellationToken)).Email = null;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var id = await svc.GenerateAndStoreAsync(order.Id);
        await AgeAsync(db, id, InvoiceService.PdfRetryAfter + TimeSpan.FromMinutes(1));

        await svc.RetryMissingPdfsAsync();

        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task AVatCorrectionEmailBrevoRefused_IsNotRecorded_AndTheRetryJobSendsIt()
    {
        var (svc, db, email, _) = CreateForCorrections();
        EmailAccepted(email, false, true);
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);

        Assert.Equal(1, await svc.GenerateVatCorrectionsAsync());
        var saved = await db.Invoices.SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken);
        Assert.Null(saved.VatCorrectionEmailedAt);

        saved.VatCorrectedAt = DateTime.UtcNow - InvoiceService.PdfRetryAfter - TimeSpan.FromMinutes(1);
        (await db.Invoices.SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken)).EmailAttemptedAt = saved.VatCorrectedAt;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.RetryMissingPdfsAsync();

        Assert.NotNull((await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken)).VatCorrectionEmailedAt);
        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.IsAny<string>(), It.IsAny<string>(), It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a.Count == 2)), Times.Exactly(2));
    }

    private const string BuyerAddress = "Storgata 1, 0155 Oslo";

    // The account deletion: garge's erasure of orders and subscriptions, then the scrub of the user.
    private static async Task DeleteAccountAsync(ApplicationDbContext db, string userId)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, TestContext.Current.CancellationToken);
        await DeletedAccountErasure.EraseAsync(db, user, DateTime.UtcNow, TestContext.Current.CancellationToken);
        (user.FirstName, user.LastName, user.Email, user.IsDeleted) = ("Deleted", "User", $"deleted-{userId}@deleted.invalid", true);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RefundCredit_ForADeletedAccount_IsMadeOutToTheBuyerOnTheSale_AndIsNotEmailed()
    {
        var (svc, db, email, pages) = CreateForCorrections();
        var order = await SeedPaidOrderAsync(db);
        order.ShippingAddress = BuyerAddress;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await svc.GenerateAndStoreAsync(order.Id);
        await DeleteAccountAsync(db, "user-1");
        order.RefundedInOre = 10000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var noteId = await svc.CreditOrderRefundsAsync(order.Id, TestContext.Current.CancellationToken);

        var page = pages["credit"];
        Assert.Contains(System.Web.HttpUtility.HtmlEncode("Sondre Sjølyst"), page);
        Assert.Contains("buyer@example.com", page);
        Assert.Contains(BuyerAddress, page);
        Assert.DoesNotContain("Deleted User", page);
        var note = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == noteId, TestContext.Current.CancellationToken);
        Assert.Equal(("Sondre Sjølyst", "buyer@example.com", BuyerAddress), (note.BuyerName, note.BuyerEmail, note.BuyerAddress));
        // Stored, not sent, and done, so the retry job leaves it.
        Assert.NotEmpty(note.PdfData);
        Assert.NotNull(note.EmailedAt);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.Is<string>(t => t.Contains("credit note")), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task RefundCredit_ForADeletedAccountsSaleFromBeforeTheBuyerWasKept_NamesNoOne()
    {
        var (svc, db, _, pages) = CreateForCorrections();
        var (sale, order) = await InvoicedOrderAsync(db);
        // The migration keeps only the address of a deleted account's sale.
        sale.BuyerAddress = BuyerAddress;
        order.ShippedAt = DateTime.UtcNow.AddDays(-1);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await DeleteAccountAsync(db, "user-1");
        order.RefundedInOre = 10000;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.CreditOrderRefundsAsync(order.Id, TestContext.Current.CancellationToken);

        var page = pages["credit"];
        Assert.Contains($"<strong>{InvoiceBuyer.UnknownName}</strong>", page);
        Assert.Contains(BuyerAddress, page);
        Assert.DoesNotContain("Deleted User", page);
        Assert.DoesNotContain("deleted.invalid", page);
    }

    [Fact]
    public async Task AnOrderInvoiceWhosePdfFailed_IsMadeOutToTheBuyerAfterTheAccountIsDeleted()
    {
        var html = new List<string>();
        var pdf = new Mock<IPdfRenderer>();
        var calls = 0;
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string h, CancellationToken _) =>
            {
                if (calls++ == 0) throw new Exception("chromium gone");
                html.Add(h);
                return Task.FromResult(new byte[] { 1 });
            });
        var (svc, db, _, _) = Create(pdf);
        var order = await SeedPaidOrderAsync(db);
        (order.ShippingAddress, order.ShippedAt) = (BuyerAddress, DateTime.UtcNow);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<Exception>(() => svc.GenerateAndStoreAsync(order.Id));
        await DeleteAccountAsync(db, "user-1");
        (await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).PdfAttemptedAt -= InvoiceService.PdfRetryAfter + TimeSpan.FromMinutes(1);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.RetryMissingPdfsAsync(TestContext.Current.CancellationToken);

        var page = html.Last();
        Assert.Contains(System.Web.HttpUtility.HtmlEncode("Sondre Sjølyst"), page);
        Assert.Contains($"Delivery address: {BuyerAddress}", page);
        Assert.DoesNotContain("Deleted User", page);
    }

    [Fact]
    public async Task ALateChargeForADeletedAccount_NamesTheBuyerKeptAtDeletion_AndFetchesNoAddress()
    {
        var vipps = new Mock<IVippsService>();
        vipps.Setup(v => v.GetAgreementAsync("agr-test", false)).ReturnsAsync(new VippsAgreement { Id = "agr-test", Sub = "sub-env" });
        vipps.Setup(v => v.GetUserInfoAsync("sub-env", false))
            .ReturnsAsync(new VippsUserInfo { Address = new VippsAddress { Formatted = BuyerAddress } });
        var (svc, db, email, _) = Create(vipps: vipps);
        var subscription = await SeedSubscriptionAsync(db);
        subscription.BillingAddress = BuyerAddress;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await DeleteAccountAsync(db, "user-sub");

        await svc.GenerateForSubscriptionChargeAsync(subscription.Id, "charge-late", 29900, DateTime.UtcNow);
        await AgeAsync(db, (await db.Invoices.SingleAsync(TestContext.Current.CancellationToken)).Id, InvoiceService.PdfRetryAfter + TimeSpan.FromMinutes(1));
        await svc.RetryMissingPdfsAsync(TestContext.Current.CancellationToken);

        Assert.Null((await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).BillingAddress);
        var invoice = await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("Sondre Sjølyst", null, BuyerAddress), (invoice.BuyerName, invoice.BuyerEmail, invoice.BuyerAddress));
        vipps.Verify(v => v.GetAgreementAsync(It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        Assert.NotEmpty(invoice.PdfData);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task AVatCorrectionForADeletedAccount_IsStoredAndNotEmailed()
    {
        var (svc, db, email, _) = CreateForCorrections();
        var original = await OwedInvoiceAsync(db);
        await TurnVatOnAsync(db);
        await DeleteAccountAsync(db, "user-1");

        Assert.Equal(1, await svc.GenerateVatCorrectionsAsync(TestContext.Current.CancellationToken));
        await svc.RetryMissingPdfsAsync(TestContext.Current.CancellationToken);

        var credit = await db.Invoices.AsNoTracking().SingleAsync(i => i.CreditsInvoiceId == original.Id, TestContext.Current.CancellationToken);
        var replacement = await db.Invoices.AsNoTracking().SingleAsync(i => i.ReplacesInvoiceId == original.Id, TestContext.Current.CancellationToken);
        Assert.NotEmpty(credit.PdfData);
        Assert.NotEmpty(replacement.PdfData);
        // Done, so the retry job leaves it.
        Assert.NotNull((await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == original.Id, TestContext.Current.CancellationToken)).VatCorrectionEmailedAt);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }

    [Fact]
    public async Task AnOrderOpenWhenTheAccountWasDeleted_IsInvoicedToTheBuyer_WhoGoesFromTheOrderOnceItIsFinished()
    {
        var (svc, db, email, _) = Create();
        var order = await SeedPaidOrderAsync(db);
        (order.Status, order.ShippingAddress) = (OrderStatus.Reserved, BuyerAddress);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await DeleteAccountAsync(db, "user-1");
        // Captured after the deletion, which ships it.
        (order.Status, order.ShippedAt) = (OrderStatus.Paid, DateTime.UtcNow);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await svc.GenerateAndStoreAsync(order.Id);
        await DeletedAccountErasure.SweepAsync(db, DateTime.UtcNow, TestContext.Current.CancellationToken);

        var invoice = await db.Invoices.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("Sondre Sjølyst", null, BuyerAddress), (invoice.BuyerName, invoice.BuyerEmail, invoice.BuyerAddress));
        var swept = await db.Orders.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((null, null), (swept.BuyerName, swept.ShippingAddress));
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    }
}
