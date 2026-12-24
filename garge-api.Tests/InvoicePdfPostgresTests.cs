using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using SjolystInnovation.AppKit.Pdf;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Stores invoice PDFs on Postgres, where the write is one conditional update. Set GARGE_TEST_POSTGRES to a
/// connection string to run it. Each test migrates a database of its own and drops it afterwards.
/// </summary>
public class InvoicePdfPostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RunAsync(Func<DbContextOptions<ApplicationDbContext>, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_invoice_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync(Ct);
        try
        {
            await test(options);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
        }
    }

    // The service gets a context of its own, as it does through its scope in the app.
    private static (InvoiceService Service, Mock<IEmailService> Email) Service(DbContextOptions<ApplicationDbContext> options, IPdfRenderer pdf)
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(p => p.GetService(typeof(ApplicationDbContext))).Returns(() => new ApplicationDbContext(options));
        var scope = new Mock<IServiceScope>();
        scope.SetupGet(s => s.ServiceProvider).Returns(provider.Object);
        var scopes = new Mock<IServiceScopeFactory>();
        scopes.Setup(f => f.CreateScope()).Returns(scope.Object);
        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<EmailAttachment>?>()))
            .ReturnsAsync(true);
        return (new InvoiceService(scopes.Object, email.Object, pdf, NullLogger<InvoiceService>.Instance), email);
    }

    private static async Task<int> SeedOrderAsync(DbContextOptions<ApplicationDbContext> options)
    {
        await using var db = new ApplicationDbContext(options);
        if (!await db.AppSettings.AnyAsync(Ct)) db.AppSettings.Add(new AppSettings { Id = 1, CompanyName = "Garge" });
        db.Users.Add(new User { Id = "buyer", UserName = "buyer", Email = "buyer@example.com", FirstName = "Ada", LastName = "Buyer" });
        db.ShopItems.Add(new ShopItem { Name = "Garge Sensor", PriceInOre = 50000, IsActive = true });
        await db.SaveChangesAsync(Ct);
        var order = new Order { UserId = "buyer", TotalInOre = 50000, Status = OrderStatus.Paid };
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        db.OrderItems.Add(new OrderItem
        {
            OrderId = order.Id, ShopItemId = (await db.ShopItems.SingleAsync(Ct)).Id, Quantity = 1,
            PriceAtPurchaseInOre = 50000, UnitPriceExclVatInOre = 50000, VatPercentage = 0
        });
        db.Invoices.Add(new Invoice { OrderId = order.Id, AmountInOre = 50000, IssuedAt = DateTime.UtcNow, PdfData = [] });
        await db.SaveChangesAsync(Ct);
        return order.Id;
    }

    private static async Task<Invoice> StoredAsync(DbContextOptions<ApplicationDbContext> options)
    {
        await using var db = new ApplicationDbContext(options);
        return await db.Invoices.AsNoTracking().SingleAsync(Ct);
    }

    [Fact]
    public Task AMissingPdf_IsStoredAndEmailed() => RunAsync(async options =>
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new byte[] { 1, 2, 3 });
        var (svc, email) = Service(options, pdf.Object);
        var orderId = await SeedOrderAsync(options);

        await svc.GenerateAndStoreAsync(orderId, skipRetryWait: true);

        var stored = await StoredAsync(options);
        Assert.Equal(new byte[] { 1, 2, 3 }, stored.PdfData);
        Assert.NotNull(stored.EmailedAt);
        email.Verify(e => e.SendEmailAsync("buyer@example.com", It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IReadOnlyList<EmailAttachment>?>(a => a != null && a[0].Content.SequenceEqual(new byte[] { 1, 2, 3 }))), Times.Once);
    });

    [Fact]
    public Task APdfStoredWhileRendering_IsNeverReplaced() => RunAsync(async options =>
    {
        var pdf = new Mock<IPdfRenderer>();
        pdf.Setup(p => p.RenderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken _) =>
            {
                // Another caller stores its PDF while this render runs.
                await using var other = new ApplicationDbContext(options);
                (await other.Invoices.SingleAsync(Ct)).PdfData = [7, 7, 7];
                await other.SaveChangesAsync(Ct);
                return new byte[] { 1, 2, 3 };
            });
        var (svc, email) = Service(options, pdf.Object);
        var orderId = await SeedOrderAsync(options);

        await svc.GenerateAndStoreAsync(orderId, skipRetryWait: true);

        Assert.Equal(new byte[] { 7, 7, 7 }, (await StoredAsync(options)).PdfData);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<EmailAttachment>?>()), Times.Never);
    });
}
