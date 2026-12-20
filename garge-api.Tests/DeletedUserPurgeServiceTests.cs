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

    private static Mock<ISecurityNotifier> Notifier(ApplicationDbContext db, bool reachesAnAdmin)
    {
        db.Roles.Add(new Microsoft.AspNetCore.Identity.IdentityRole { Id = "role-admin", Name = "Admin", NormalizedName = "ADMIN" });
        db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<string> { UserId = "admin-1", RoleId = "role-admin" });
        db.SaveChanges();
        var notifier = new Mock<ISecurityNotifier>();
        notifier.Setup(n => n.NotifyUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(reachesAnAdmin);
        return notifier;
    }

    private static void AddMarkedSub(ApplicationDbContext db, int daysMarked, bool isTest = false) =>
        db.Subscriptions.Add(new Subscription
        {
            UserId = "u1", ProductId = 1, VippsAgreementId = "agr-u1", Quantity = 1, IsTest = isTest,
            Status = SubscriptionStatus.Stopped, AgreementStopRequestedAt = DateTime.UtcNow.AddDays(-daysMarked),
        });

    [Theory]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 1)]
    [InlineData(false, false, 0)]
    public async Task Purge_AMarkOlderThan30Days_IsPurgedOnceTheAdminsAreToldWhichAgreementToStop(bool isTest, bool told, int expectedPurged)
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        AddMarkedSub(db, 31, isTest);
        await db.SaveChangesAsync(Ct);
        var notifier = Notifier(db, told);

        Assert.Equal(expectedPurged, await DeletedUserPurgeService.PurgeAsync(db, Ct, notifier.Object));
        Assert.Equal(1 - expectedPurged, db.Subscriptions.Count());
        notifier.Verify(n => n.NotifyUserAsync("admin-1", "A Vipps agreement must be stopped by hand", It.Is<string>(m => m.Contains("agr-u1")),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Purge_AYoungMark_HoldsTheUser_AndTellsNoOne()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        AddMarkedSub(db, 29, isTest: true);
        await db.SaveChangesAsync(Ct);
        var notifier = Notifier(db, true);

        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct, notifier.Object));
        notifier.Verify(n => n.NotifyUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Purge_AnOldMarkWithinRetention_TellsNoOne()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        AddOrderWithInvoice(db, "u1", DateTime.UtcNow);
        AddMarkedSub(db, 400);
        await db.SaveChangesAsync(Ct);
        var notifier = Notifier(db, true);

        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct, notifier.Object));
        notifier.Verify(n => n.NotifyUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Purge_WithoutANotifier_AnOldMarkStillHolds()
    {
        using var db = NewDb();
        AddDeletedUser(db, "u1");
        AddMarkedSub(db, 730, isTest: true);
        await db.SaveChangesAsync(Ct);
        // There are admins to tell, but no way to tell them.
        Notifier(db, true);

        Assert.Equal(0, await DeletedUserPurgeService.PurgeAsync(db, Ct));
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
}
