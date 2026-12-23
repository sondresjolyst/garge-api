using garge_api.Models;
using garge_api.Models.Shop;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the deleted-user purge on Postgres over sales with refund credit notes and a VAT correction. Set
/// GARGE_TEST_POSTGRES to a connection string to run it. Each test migrates a database of its own and drops it.
/// </summary>
public class DeletedUserPurgePostgresTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTime Old = DateTime.UtcNow.AddYears(-7);

    private static async Task RunAsync(Func<ApplicationDbContext, Task> test)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_user_purge_" + Guid.NewGuid().ToString("N") };
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(builder.ConnectionString).Options);
        await db.Database.MigrateAsync(Ct);
        try
        {
            await test(db);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
            await db.DisposeAsync();
        }
    }

    // A deleted user with an order sold long ago. The sale got a VAT correction, and both the sale and the new invoice
    // got a refund credit note. The last credit note is issued at lastNote.
    private static async Task<List<int>> SeedAsync(ApplicationDbContext db, DateTime lastNote)
    {
        db.Users.Add(new User
        {
            Id = "gone",
            UserName = "deleted-gone",
            Email = "deleted-gone@deleted.invalid",
            FirstName = "Deleted",
            LastName = "User",
            IsDeleted = true,
            DeletedAt = Old,
        });
        var order = new Order { UserId = "gone", TotalInOre = 9900, Status = OrderStatus.Paid, ShippedAt = Old };
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        var sale = new Invoice { OrderId = order.Id, AmountInOre = 9900, IssuedAt = Old, PdfData = [1] };
        db.Invoices.Add(sale);
        await db.SaveChangesAsync(Ct);
        var refundOnSale = new Invoice { Kind = InvoiceKind.CreditNote, ForRefund = true, CreditsInvoiceId = sale.Id, AmountInOre = -1000, IssuedAt = Old, PdfData = [1] };
        var correction = new Invoice { Kind = InvoiceKind.CreditNote, CreditsInvoiceId = sale.Id, AmountInOre = -8900, IssuedAt = Old, PdfData = [1] };
        var replacement = new Invoice { Kind = InvoiceKind.Invoice, ReplacesInvoiceId = sale.Id, AmountInOre = 8900, VatPercentage = 25, IssuedAt = Old, PdfData = [1] };
        db.Invoices.AddRange(refundOnSale, correction, replacement);
        await db.SaveChangesAsync(Ct);
        var refundOnReplacement = new Invoice
        {
            Kind = InvoiceKind.CreditNote,
            ForRefund = true,
            CreditsInvoiceId = replacement.Id,
            AmountInOre = -500,
            VatPercentage = 25,
            IssuedAt = lastNote,
            PdfData = [1],
        };
        db.Invoices.Add(refundOnReplacement);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return [sale.Id, refundOnSale.Id, correction.Id, replacement.Id, refundOnReplacement.Id];
    }

    [Fact]
    public async Task Purge_TakesTheCreditNotesAndNewInvoicesAlong() => await RunAsync(async db =>
    {
        await SeedAsync(db, lastNote: Old);

        Assert.Equal(1, await DeletedUserPurgeService.PurgeAsync(db, Ct));

        Assert.Empty(db.Invoices);
        Assert.Empty(db.Orders);
        Assert.Empty(db.Users);
    });

    [Fact]
    public async Task Purge_KeepsTheUser_WhileALaterCreditNoteIsWithinRetention() => await RunAsync(async db =>
    {
        var ids = await SeedAsync(db, lastNote: DateTime.UtcNow.AddYears(-1));

        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct));

        Assert.Equal(ids.Order(), await db.Invoices.Select(i => i.Id).OrderBy(id => id).ToListAsync(Ct));
        Assert.Single(db.Users);
    });

    [Fact]
    public async Task OrphanedDocuments_AreDeletedOnceTheirOwnRetentionHasPassed() => await RunAsync(async db =>
    {
        // Left by an earlier purge that took only the sale: a credit note and a new invoice whose sale is gone, a
        // credit note of that new invoice, and a recent credit note still kept by its own retention.
        db.Invoices.AddRange(
            new Invoice { Id = 900, Kind = InvoiceKind.CreditNote, CreditsInvoiceId = 5000, AmountInOre = -100, IssuedAt = Old, PdfData = [1] },
            new Invoice { Id = 901, Kind = InvoiceKind.Invoice, ReplacesInvoiceId = 5000, AmountInOre = 100, IssuedAt = Old, PdfData = [1] },
            new Invoice { Id = 902, Kind = InvoiceKind.CreditNote, ForRefund = true, CreditsInvoiceId = 901, AmountInOre = -50, IssuedAt = Old, PdfData = [1] },
            new Invoice { Id = 903, Kind = InvoiceKind.CreditNote, ForRefund = true, CreditsInvoiceId = 5001, AmountInOre = -50, IssuedAt = DateTime.UtcNow.AddYears(-1), PdfData = [1] });
        db.Users.Add(new User { Id = "live", UserName = "live", Email = "live@example.com", FirstName = "Kari", LastName = "Nordmann" });
        var order = new Order { UserId = "live", TotalInOre = 100, Status = OrderStatus.Paid };
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);
        var sale = new Invoice { OrderId = order.Id, AmountInOre = 100, IssuedAt = Old, PdfData = [1] };
        db.Invoices.Add(sale);
        await db.SaveChangesAsync(Ct);
        db.Invoices.Add(new Invoice { Id = 904, Kind = InvoiceKind.CreditNote, ForRefund = true, CreditsInvoiceId = sale.Id, AmountInOre = -50, IssuedAt = Old, PdfData = [1] });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(3, await DeletedUserPurgeService.PurgeOrphanedDocumentsAsync(db, DateTime.UtcNow, Ct));

        Assert.Equal([sale.Id, 903, 904], await db.Invoices.Select(i => i.Id).OrderBy(id => id).ToListAsync(Ct));
    });
}
