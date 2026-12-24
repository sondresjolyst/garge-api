using garge_api.Models;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace garge_api.Tests;

public class DeletedUserPurgeServiceTests
{
    private static ApplicationDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static User AddDeletedUser(ApplicationDbContext db, string id, bool deleted = true)
    {
        var user = new User
        {
            Id = id, UserName = id, Email = $"{id}@x", FirstName = "Deleted", LastName = "User",
            IsDeleted = deleted, DeletedAt = deleted ? DateTime.UtcNow.AddYears(-6) : null,
        };
        db.Users.Add(user);
        db.UserProfiles.Add(new UserProfile { Id = id, User = user });
        return user;
    }

    private static void AddOrderWithInvoice(ApplicationDbContext db, string userId, DateTime invoiceIssuedAt)
    {
        var order = new Order { UserId = userId, TotalInOre = 1000, Status = OrderStatus.Paid };
        db.Orders.Add(order);
        db.SaveChanges();
        db.OrderItems.Add(new OrderItem
        {
            OrderId = order.Id, ShopItemId = 1, Quantity = 1,
            PriceAtPurchaseInOre = 1000, UnitPriceExclVatInOre = 800, VatPercentage = 25,
        });
        db.Invoices.Add(new Invoice { OrderId = order.Id, AmountInOre = 1000, IssuedAt = invoiceIssuedAt, PdfData = [1] });
        db.SaveChanges();
    }

    [Fact]
    public async Task Purge_LastInvoicePast5Years_RemovesUserAndWholeTrail()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        AddOrderWithInvoice(db, "u1", DateTime.UtcNow.AddYears(-6));
        db.Subscriptions.Add(new Subscription
        {
            UserId = "u1", ProductId = 1, VippsAgreementId = "agr-u1", Quantity = 1,
            Status = SubscriptionStatus.Stopped, ConsentIp = "203.0.113.7", BillingAddress = "Somewhere 1",
        });
        await db.SaveChangesAsync(Ct);

        var purged = await DeletedUserPurgeService.PurgeAsync(db, Ct);

        Assert.Equal(1, purged);
        Assert.False(await db.Users.AnyAsync(u => u.Id == "u1", Ct));
        Assert.Empty(db.Orders);
        Assert.Empty(db.OrderItems);
        Assert.Empty(db.Invoices);
        Assert.Empty(db.Subscriptions);
        Assert.Empty(db.UserProfiles);
    }

    [Fact]
    public async Task Purge_InvoiceWithinRetention_KeepsUser()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        AddOrderWithInvoice(db, "u1", DateTime.UtcNow); // invoiced this year
        await db.SaveChangesAsync(Ct);

        var purged = await DeletedUserPurgeService.PurgeAsync(db, Ct);

        Assert.Equal(0, purged);
        Assert.True(await db.Users.AnyAsync(u => u.Id == "u1", Ct));
        Assert.Single(db.Invoices);
    }

    [Fact]
    public async Task Purge_NoInvoices_RemovesImmediately()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        await db.SaveChangesAsync(Ct);

        var purged = await DeletedUserPurgeService.PurgeAsync(db, Ct);

        Assert.Equal(1, purged);
        Assert.False(await db.Users.AnyAsync(u => u.Id == "u1", Ct));
        Assert.Empty(db.UserProfiles);
    }

    [Fact]
    public async Task Purge_AgreementStillToBeStopped_KeepsUserUntilItIsStopped()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        var sub = new Subscription
        {
            UserId = "u1", ProductId = 1, VippsAgreementId = "agr-u1", Quantity = 1,
            Status = SubscriptionStatus.Stopped, AgreementStopRequestedAt = DateTime.UtcNow,
        };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(Ct);

        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct));
        Assert.Single(db.Subscriptions);

        sub.AgreementStopRequestedAt = null;
        await db.SaveChangesAsync(Ct);
        Assert.Equal(1, await DeletedUserPurgeService.PurgeAsync(db, Ct));
        Assert.Empty(db.Subscriptions);
    }

    [Theory]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.Pending)]
    public async Task Purge_OpenSubscription_IsHeldUntilTheSchedulerHasStoppedItsAgreement(SubscriptionStatus status)
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        var sub = new Subscription { UserId = "u1", ProductId = 1, VippsAgreementId = "agr-u1", Quantity = 1, Status = status };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(Ct);
        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct));

        await SubscriptionAgreementStops.StopOpenOfDeletedAccountsAsync(db, Ct);
        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct));
        Assert.Single(db.Subscriptions);

        var vipps = new Mock<IVippsService>();
        await SubscriptionAgreementStops.StopAsync(db, vipps.Object, LiveOnly(), await SubscriptionAgreementStops.PendingAsync(db, Ct),
            NullLogger.Instance, Ct);
        vipps.Verify(v => v.CancelAgreementAsync("agr-u1", It.IsAny<string>(), false), Times.Once);
        Assert.Equal(1, await DeletedUserPurgeService.PurgeAsync(db, Ct));
        Assert.Empty(db.Subscriptions);
    }

    private static VippsSettings LiveOnly() => new()
    {
        BaseUrl = "https://api.vipps.no", ClientId = "id", ClientSecret = "s", SubscriptionKey = "k", MerchantSerialNumber = "m",
    };

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 400)]
    [InlineData(true, 2000)]
    public async Task Purge_AMark_HoldsTheUserAndTheAgreementId_HoweverOld(bool isTest, int daysMarked)
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        db.Subscriptions.Add(new Subscription
        {
            UserId = "u1", ProductId = 1, VippsAgreementId = "agr-u1", Quantity = 1, IsTest = isTest,
            Status = SubscriptionStatus.Stopped, AgreementStopRequestedAt = DateTime.UtcNow.AddDays(-daysMarked),
        });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct));
        var kept = await db.Subscriptions.SingleAsync(Ct);
        Assert.Equal("agr-u1", kept.VippsAgreementId);
        Assert.Equal(isTest, kept.IsTest);
    }

    [Fact]
    public async Task Purge_ActiveUser_Untouched()
    {
        using var db = NewDb();
        AddDeletedUser(db, "active", deleted: false);
        AddOrderWithInvoice(db, "active", DateTime.UtcNow.AddYears(-6)); // old invoice, but not deleted
        await db.SaveChangesAsync(Ct);

        var purged = await DeletedUserPurgeService.PurgeAsync(db, Ct);

        Assert.Equal(0, purged);
        Assert.True(await db.Users.AnyAsync(u => u.Id == "active", Ct));
    }

    [Fact]
    public async Task Purge_OtherUsersData_NotTouched()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");                                   // eligible (no invoices)
        AddDeletedUser(db, "u2", deleted: false);                  // active, has a recent order
        AddOrderWithInvoice(db, "u2", DateTime.UtcNow);
        await db.SaveChangesAsync(Ct);

        var purged = await DeletedUserPurgeService.PurgeAsync(db, Ct);

        Assert.Equal(1, purged);
        Assert.True(await db.Users.AnyAsync(u => u.Id == "u2", Ct));
        Assert.Single(db.Orders);
        Assert.Single(db.Invoices);
    }

    [Theory]
    [InlineData(0, false, true)]    // no invoices -> eligible
    [InlineData(-6, true, true)]    // last invoice 6 years ago -> eligible
    [InlineData(0, true, false)]    // invoice this year -> not yet
    [InlineData(-5, true, false)]   // 5 years ago -> still within window (kept through year+5)
    public void IsRetentionExpired_AnchorsOnLastInvoiceYearPlusFive(int yearsAgo, bool hasInvoice, bool expected)
    {
        var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var dates = hasInvoice ? new[] { now.AddYears(yearsAgo) } : System.Array.Empty<DateTime>();

        Assert.Equal(expected, DeletedUserPurgeService.IsRetentionExpired(dates, now));
    }

    [Fact]
    public async Task Sweep_ClearsTheAddressOfADeletedAccountsOrderOnceItIsFinished()
    {
        using var db = NewDb();
        AddDeletedUser(db, "gone");
        AddDeletedUser(db, "live", deleted: false);
        var open = new Order { UserId = "gone", TotalInOre = 1000, Status = OrderStatus.Reserved, ShippingAddress = "Storgata 1, 0155 Oslo" };
        var otherOpen = new Order { UserId = "gone", TotalInOre = 1000, Status = OrderStatus.Pending, ShippingAddress = "Storgata 1, 0155 Oslo" };
        var live = new Order { UserId = "live", TotalInOre = 1000, Status = OrderStatus.Paid, ShippedAt = DateTime.UtcNow, ShippingAddress = "Kirkegata 2, 0153 Oslo" };
        db.Orders.AddRange(open, otherOpen, live);
        await db.SaveChangesAsync(Ct);

        // Captured after the account was deleted, which ships it.
        open.Status = OrderStatus.Paid;
        open.ShippedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await DeletedAccountErasure.SweepAsync(db, DateTime.UtcNow, Ct));

        db.ChangeTracker.Clear();
        Assert.Null((await db.Orders.SingleAsync(o => o.Id == open.Id, Ct)).ShippingAddress);
        Assert.Equal("Storgata 1, 0155 Oslo", (await db.Orders.SingleAsync(o => o.Id == otherOpen.Id, Ct)).ShippingAddress);
        Assert.Equal("Kirkegata 2, 0153 Oslo", (await db.Orders.SingleAsync(o => o.Id == live.Id, Ct)).ShippingAddress);
    }

    [Fact]
    public void IsRetentionExpired_CountsTheYearOfTheNorwegianDate()
    {
        // 31 Dec 23:30 UTC is already 1 January in Norway, so the document belongs to 2021.
        DateTime[] dates = [new DateTime(2020, 12, 31, 23, 30, 0, DateTimeKind.Utc)];

        Assert.False(DeletedUserPurgeService.IsRetentionExpired(dates, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)));
        // 1 January 2027 00:30 in Norway.
        Assert.True(DeletedUserPurgeService.IsRetentionExpired(dates, new DateTime(2026, 12, 31, 23, 30, 0, DateTimeKind.Utc)));
    }

    private static Subscription BuyerSub(string id, string userId, SubscriptionStatus status, DateTime? stopRequestedAt,
        string? buyerAddress = "Storgata 1, 0155 Oslo")
    {
        return new Subscription
        {
            UserId = userId,
            ProductId = 1,
            VippsAgreementId = id,
            Status = status,
            AgreementStopRequestedAt = stopRequestedAt,
            BillingAddress = "Written late 1",
            ConsentIp = "203.0.113.7",
            BuyerName = "Kari Nordmann",
            BuyerAddress = buyerAddress,
        };
    }

    [Fact]
    public async Task Sweep_ClearsLateBillingWrites_KeepingTheAddressAsTheBuyersWhileAChargeCanCome()
    {
        using var db = NewDb();
        AddDeletedUser(db, "gone");
        AddDeletedUser(db, "live", deleted: false);
        var now = DateTime.UtcNow;
        // The stopping one was deleted before the buyer was kept, so only the late write has the address.
        db.Subscriptions.AddRange(
            BuyerSub("agr-stopping", "gone", SubscriptionStatus.Stopped, now, buyerAddress: null),
            BuyerSub("agr-ended", "gone", SubscriptionStatus.Stopped, null),
            BuyerSub("agr-live", "live", SubscriptionStatus.Stopped, null));
        await db.SaveChangesAsync(Ct);

        await DeletedAccountErasure.SweepAsync(db, now, Ct);

        db.ChangeTracker.Clear();
        var rows = await db.Subscriptions.OrderBy(s => s.VippsAgreementId).ToListAsync(Ct);
        Assert.Equal(("agr-ended", null, null, "Kari Nordmann", "Storgata 1, 0155 Oslo", now + DeletedAccountErasure.BuyerGrace),
            (rows[0].VippsAgreementId, rows[0].BillingAddress, rows[0].ConsentIp, rows[0].BuyerName, rows[0].BuyerAddress, rows[0].BuyerKeptUntil));
        Assert.Equal(("agr-live", "Written late 1", "203.0.113.7", (DateTime?)null),
            (rows[1].VippsAgreementId, rows[1].BillingAddress, rows[1].ConsentIp, rows[1].BuyerKeptUntil));
        Assert.Equal(("agr-stopping", null, null, "Kari Nordmann", "Written late 1", (DateTime?)null),
            (rows[2].VippsAgreementId, rows[2].BillingAddress, rows[2].ConsentIp, rows[2].BuyerName, rows[2].BuyerAddress, rows[2].BuyerKeptUntil));
    }

    [Fact]
    public async Task Sweep_KeepsTheBuyerOfAnEndedSubscriptionForTheGrace_ThenClearsIt()
    {
        using var db = NewDb();
        AddDeletedUser(db, "gone");
        var ended = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var sub = BuyerSub("agr-ended", "gone", SubscriptionStatus.Stopped, null);
        sub.BuyerKeptUntil = ended + DeletedAccountErasure.BuyerGrace;
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(Ct);

        await DeletedAccountErasure.SweepAsync(db, ended + DeletedAccountErasure.BuyerGrace - TimeSpan.FromMinutes(1), Ct);
        Assert.Equal(("Kari Nordmann", "Storgata 1, 0155 Oslo"), (sub.BuyerName, sub.BuyerAddress));

        await DeletedAccountErasure.SweepAsync(db, ended + DeletedAccountErasure.BuyerGrace, Ct);
        db.ChangeTracker.Clear();
        var swept = await db.Subscriptions.SingleAsync(Ct);
        Assert.Equal((null, null, (DateTime?)null), (swept.BuyerName, swept.BuyerAddress, swept.BuyerKeptUntil));
    }
}
