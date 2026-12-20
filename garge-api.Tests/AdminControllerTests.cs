using MapsterMapper;
using garge_api.Controllers;
using garge_api.Dtos.Admin;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using garge_api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SjolystInnovation.AppKit.AdminStats;
using Xunit;

namespace garge_api.Tests;

public class AdminControllerTests : ControllerTestBase
{
    private AdminController CreateAdminController(ApplicationDbContext db, bool isAdmin = true)
    {
        MockMapper.Setup(m => m.Map<AppSettingsDto>(It.IsAny<AppSettings>()))
            .Returns((AppSettings s) => new AppSettingsDto { CookieBannerEnabled = s.CookieBannerEnabled });

        MockMapper.Setup(m => m.Map<UpdateAppSettingsDto, AppSettings>(
                It.IsAny<UpdateAppSettingsDto>(), It.IsAny<AppSettings>()))
            .Returns<UpdateAppSettingsDto, AppSettings>((src, dst) =>
            {
                if (src.CookieBannerEnabled.HasValue) dst.CookieBannerEnabled = src.CookieBannerEnabled.Value;
                if (src.VatEnabled.HasValue) dst.VatEnabled = src.VatEnabled.Value;
                return dst;
            });

        var controller = new AdminController(
            MockUserManager.Object,
            db,
            NullLogger<AdminController>.Instance,
            MockMapper.Object);
        controller.ControllerContext = MakeControllerContext(isAdmin: isAdmin);
        return controller;
    }

    [Fact]
    public async Task GetSecuritySettings_NoRowInDb_ReturnsDefaultThreshold()
    {
        var db = CreateDbContext();

        var ok = Assert.IsType<OkObjectResult>(await CreateAdminController(db).GetSecuritySettings());
        var dto = Assert.IsType<SecuritySettingsDto>(ok.Value);

        Assert.Equal(garge_api.Constants.SecurityMode.DefaultThresholdMinutes, dto.AlertThresholdMinutes);
        Assert.Equal(garge_api.Constants.SecurityMode.MinThresholdMinutes, dto.MinAlertThresholdMinutes);
        Assert.Equal(garge_api.Constants.SecurityMode.MaxThresholdMinutes, dto.MaxAlertThresholdMinutes);
    }

    [Fact]
    public async Task UpdateSecuritySettings_PersistsThreshold()
    {
        var db = CreateDbContext();

        var ok = Assert.IsType<OkObjectResult>(
            await CreateAdminController(db).UpdateSecuritySettings(new UpdateSecuritySettingsDto { AlertThresholdMinutes = 45 }));

        Assert.Equal(45, Assert.IsType<SecuritySettingsDto>(ok.Value).AlertThresholdMinutes);
        Assert.Equal(45, (await db.AppSettings.FindAsync(1))!.SecurityAlertThresholdMinutes);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(181)]
    public async Task UpdateSecuritySettings_OutOfRange_Returns400(int minutes)
    {
        var db = CreateDbContext();

        var result = await CreateAdminController(db).UpdateSecuritySettings(new UpdateSecuritySettingsDto { AlertThresholdMinutes = minutes });

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(db.AppSettings);
    }

    [Fact]
    public async Task GetAppSettings_NoRowInDb_ReturnsDefaults()
    {
        var db = CreateDbContext();

        var result = await CreateAdminController(db).GetAppSettings();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AppSettingsDto>(ok.Value);
        Assert.True(dto.CookieBannerEnabled);
    }

    [Fact]
    public async Task GetAppSettings_RowExists_ReturnsStoredValue()
    {
        var db = CreateDbContext();
        db.AppSettings.Add(new AppSettings { Id = 1, CookieBannerEnabled = false });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetAppSettings();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AppSettingsDto>(ok.Value);
        Assert.False(dto.CookieBannerEnabled);
    }

    [Fact]
    public async Task UpdateAppSettings_TurningVatOn_StartsItNow()
    {
        var db = CreateDbContext();
        var before = DateTime.UtcNow;

        await CreateAdminController(db).UpdateAppSettings(new UpdateAppSettingsDto { VatEnabled = true });

        var settings = await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken);
        Assert.True(settings.VatEnabled);
        Assert.InRange(settings.VatRegisteredFrom!.Value, before, DateTime.UtcNow);
    }

    [Fact]
    public async Task UpdateAppSettings_ARegistrationDate_TurnsVatOnFromThatDate()
    {
        var db = CreateDbContext();
        var registered = new DateTime(2026, 9, 1, 12, 30, 0, DateTimeKind.Utc);

        await CreateAdminController(db).UpdateAppSettings(new UpdateAppSettingsDto { VatRegisteredFrom = registered });

        var settings = await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken);
        Assert.True(settings.VatEnabled);
        Assert.Equal(registered, settings.VatRegisteredFrom);
    }

    [Fact]
    public async Task UpdateAppSettings_APlainDate_MeansMidnightInNorway()
    {
        var db = CreateDbContext();

        await CreateAdminController(db).UpdateAppSettings(new UpdateAppSettingsDto { VatRegisteredFrom = new DateTime(2026, 9, 1) });

        // 1 September is summer time in Norway, two hours ahead of UTC.
        var from = (await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken)).VatRegisteredFrom!.Value;
        Assert.Equal(new DateTime(2026, 8, 31, 22, 0, 0, DateTimeKind.Utc), from);
        Assert.Equal(DateTimeKind.Utc, from.Kind);
    }

    [Fact]
    public async Task UpdateAppSettings_ChangingSomethingElse_KeepsTheRegistrationDate()
    {
        var db = CreateDbContext();
        var registered = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        db.AppSettings.Add(new AppSettings { Id = 1, VatEnabled = true, VatRegisteredFrom = registered });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await CreateAdminController(db).UpdateAppSettings(new UpdateAppSettingsDto { VatEnabled = true, CookieBannerEnabled = false });

        Assert.Equal(registered, (await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken)).VatRegisteredFrom);
    }

    [Fact]
    public async Task UpdateAppSettings_TurningVatOff_ClearsTheRegistrationDate()
    {
        var db = CreateDbContext();
        db.AppSettings.Add(new AppSettings { Id = 1, VatEnabled = true, VatRegisteredFrom = DateTime.UtcNow.AddDays(-3) });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await CreateAdminController(db).UpdateAppSettings(new UpdateAppSettingsDto { VatEnabled = false });

        var settings = await db.AppSettings.SingleAsync(TestContext.Current.CancellationToken);
        Assert.False(settings.VatEnabled);
        Assert.Null(settings.VatRegisteredFrom);
    }

    [Fact]
    public async Task UpdateAppSettings_NoExistingRow_CreatesRowAndReturnsUpdated()
    {
        var db = CreateDbContext();

        var result = await CreateAdminController(db).UpdateAppSettings(
            new UpdateAppSettingsDto { CookieBannerEnabled = false });

        var ok = Assert.IsType<OkObjectResult>(result);
        var returned = Assert.IsType<AppSettingsDto>(ok.Value);
        Assert.False(returned.CookieBannerEnabled);
        Assert.Equal(1, await db.AppSettings.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateAppSettings_ExistingRow_UpdatesInPlaceWithoutDuplicate()
    {
        var db = CreateDbContext();
        db.AppSettings.Add(new AppSettings { Id = 1, CookieBannerEnabled = true });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await CreateAdminController(db).UpdateAppSettings(
            new UpdateAppSettingsDto { CookieBannerEnabled = false });

        var settings = await db.AppSettings.FindAsync([1], TestContext.Current.CancellationToken);
        Assert.False(settings!.CookieBannerEnabled);
        Assert.Equal(1, await db.AppSettings.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateAppSettings_PartialUpdate_DoesNotWipeOtherFields()
    {
        var db = CreateDbContext();
        db.AppSettings.Add(new AppSettings
        {
            Id = 1,
            CookieBannerEnabled = true,
            CompanyName = "Garge AS",
            OrgNumber = "934 531 035",
            PublicEmail = "hello@garge.no",
            PostalCode = "0150",
            VippsShopWebhookSecret = "must-not-disappear"
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        MockMapper.Setup(m => m.Map<UpdateAppSettingsDto, AppSettings>(
                It.IsAny<UpdateAppSettingsDto>(), It.IsAny<AppSettings>()))
            .Returns<UpdateAppSettingsDto, AppSettings>((src, dst) =>
            {
                if (src.CookieBannerEnabled.HasValue) dst.CookieBannerEnabled = src.CookieBannerEnabled.Value;
                if (src.VatEnabled.HasValue) dst.VatEnabled = src.VatEnabled.Value;
                if (src.VippsTestMode.HasValue) dst.VippsTestMode = src.VippsTestMode.Value;
                return dst;
            });

        await CreateAdminController(db).UpdateAppSettings(
            new UpdateAppSettingsDto { CookieBannerEnabled = false });

        var settings = await db.AppSettings.FindAsync([1], TestContext.Current.CancellationToken);
        Assert.False(settings!.CookieBannerEnabled);
        Assert.Equal("Garge AS", settings.CompanyName);
        Assert.Equal("934 531 035", settings.OrgNumber);
        Assert.Equal("hello@garge.no", settings.PublicEmail);
        Assert.Equal("0150", settings.PostalCode);
        Assert.Equal("must-not-disappear", settings.VippsShopWebhookSecret);
    }

    [Fact]
    public async Task GetStats_PopulatesOrderStats()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);

        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Orders.AddRange(
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 50000, CreatedAt = DateTime.UtcNow },
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 30000, CreatedAt = DateTime.UtcNow },
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 12000, CreatedAt = monthStart.AddMonths(-2) },
            new Order { UserId = "u1", Status = OrderStatus.Reserved, TotalInOre = 9900, CreatedAt = DateTime.UtcNow },
            new Order { UserId = "u1", Status = OrderStatus.Failed, TotalInOre = 0, CreatedAt = DateTime.UtcNow },
            new Order { UserId = "u1", Status = OrderStatus.Cancelled, TotalInOre = 0, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AdminStatsDto>(ok.Value);
        Assert.Equal(5, dto.Orders.Today);                 // 5 created today (paid x2, reserved, failed, cancelled)
        Assert.Equal(1, dto.Orders.PendingCapture);
        Assert.Equal(2, dto.Orders.FailedOrCancelled);
        Assert.Equal(92000L, dto.Orders.TotalRevenueInOre); // 50000 + 30000 + 12000
        Assert.Equal(80000L, dto.Orders.MonthRevenueInOre); // 50000 + 30000 (12000 was 2 months ago)
    }

    [Fact]
    public async Task GetStats_PopulatesSubscriptionStats_AndComputesMrr()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);

        var monthly = new Product { Id = 1, Name = "Garge Basic", PriceInOre = 29900, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true };
        var yearly = new Product { Id = 2, Name = "Garge Yearly", PriceInOre = 299000, Interval = BillingInterval.Yearly, Type = ProductType.Primary, IsActive = true };
        db.Products.AddRange(monthly, yearly);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.Subscriptions.AddRange(
            new Subscription { UserId = "u1", ProductId = monthly.Id, UnitPriceInOre = 29900, VippsAgreementId = "agr-1", Status = SubscriptionStatus.Active },
            new Subscription { UserId = "u2", ProductId = monthly.Id, UnitPriceInOre = 29900, Quantity = 2, VippsAgreementId = "agr-2", Status = SubscriptionStatus.Active },
            new Subscription { UserId = "u3", ProductId = yearly.Id, UnitPriceInOre = 299000, VippsAgreementId = "agr-3", Status = SubscriptionStatus.Active },
            new Subscription { UserId = "u4", ProductId = monthly.Id, VippsAgreementId = "agr-4", Status = SubscriptionStatus.Pending });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AdminStatsDto>(ok.Value);
        Assert.Equal(3, dto.Subscriptions.Active);
        Assert.Equal(1, dto.Subscriptions.PendingConfirm);
        // 2 * 29900 (monthly) + 299000 / 12 (yearly normalized) = 59800 + 24916 = 84716
        Assert.Equal(29900L * 3 + 299000L / 12, dto.Subscriptions.MonthlyRecurringInOre);
    }

    [Fact]
    public async Task GetStats_DefaultExcludesTestData()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);

        db.Orders.AddRange(
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 1000, CreatedAt = DateTime.UtcNow, IsTest = false },
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 9999, CreatedAt = DateTime.UtcNow, IsTest = true });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AdminStatsDto>(ok.Value);
        Assert.Equal(1, dto.Orders.Today);
        Assert.Equal(1000L, dto.Orders.TotalRevenueInOre);
    }

    [Fact]
    public async Task GetStats_TestTrue_OnlyReturnsTestData()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);

        db.Orders.AddRange(
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 1000, CreatedAt = DateTime.UtcNow, IsTest = false },
            new Order { UserId = "u1", Status = OrderStatus.Paid, TotalInOre = 9999, CreatedAt = DateTime.UtcNow, IsTest = true });

        var product = new Product { Id = 1, Name = "P", PriceInOre = 5000, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true };
        db.Products.Add(product);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.Subscriptions.AddRange(
            new Subscription { UserId = "u1", ProductId = 1, UnitPriceInOre = 5000, VippsAgreementId = "live", Status = SubscriptionStatus.Active, IsTest = false },
            new Subscription { UserId = "u2", ProductId = 1, UnitPriceInOre = 5000, VippsAgreementId = "test", Status = SubscriptionStatus.Active, IsTest = true });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats(test: true);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AdminStatsDto>(ok.Value);
        Assert.Equal(1, dto.Orders.Today);
        Assert.Equal(9999L, dto.Orders.TotalRevenueInOre);
        Assert.Equal(1, dto.Subscriptions.Active);
        Assert.Equal(5000L, dto.Subscriptions.MonthlyRecurringInOre);
    }

    [Fact]
    public async Task GetStats_StoppedThisMonth_OnlyCountsCurrentMonth()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);

        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        var product = new Product { Id = 1, Name = "X", PriceInOre = 10000, Interval = BillingInterval.Monthly, Type = ProductType.Primary, IsActive = true };
        db.Products.Add(product);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.Subscriptions.AddRange(
            new Subscription { UserId = "u1", ProductId = 1, VippsAgreementId = "agr-old", Status = SubscriptionStatus.Stopped, UpdatedAt = monthStart.AddMonths(-1) },
            new Subscription { UserId = "u2", ProductId = 1, VippsAgreementId = "agr-new", Status = SubscriptionStatus.Stopped, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AdminStatsDto>(ok.Value);
        Assert.Equal(1, dto.Subscriptions.StoppedThisMonth);
    }

    private static User MakeUser(string id, DateTime createdAt, bool deleted = false, DateTime? deletedAt = null) => new()
    {
        Id = id, UserName = id, Email = $"{id}@test.com", FirstName = "Test", LastName = "User",
        CreatedAt = createdAt, IsDeleted = deleted, DeletedAt = deletedAt,
    };

    [Fact]
    public async Task GetStats_TotalUsers_ExcludesDeleted()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);
        db.Users.AddRange(
            MakeUser("u1", DateTime.UtcNow),
            MakeUser("u2", DateTime.UtcNow),
            MakeUser("u3", DateTime.UtcNow, deleted: true, deletedAt: DateTime.UtcNow));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats();

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<AdminStatsDto>(ok.Value);
        Assert.Equal(2, dto.TotalUsers);
    }

    [Fact]
    public async Task DeleteUser_DeletesThroughTheSharedDeleter()
    {
        using var db = CreateDbContext();
        var user = new User { Id = "u9", UserName = "u9", Email = "u9@test.com", FirstName = "F", LastName = "L" };
        MockUserManager.Setup(m => m.FindByIdAsync("u9")).ReturnsAsync(user);
        var deleter = new Mock<SjolystInnovation.AppKit.Auth.IAccountDeleter<User>>();

        var result = await CreateAdminController(db).DeleteUser("u9", deleter.Object);

        Assert.IsType<NoContentResult>(result);
        deleter.Verify(d => d.DeleteAsync(user, It.IsAny<CancellationToken>()), Times.Once);
        MockUserManager.Verify(m => m.DeleteAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task DeleteUser_MissingOrDeleted_ReturnsNotFound()
    {
        using var db = CreateDbContext();
        MockUserManager.Setup(m => m.FindByIdAsync("gone")).ReturnsAsync(new User { Id = "gone", FirstName = "F", LastName = "L", IsDeleted = true });
        var deleter = new Mock<SjolystInnovation.AppKit.Auth.IAccountDeleter<User>>();

        Assert.IsType<NotFoundObjectResult>(await CreateAdminController(db).DeleteUser("ghost", deleter.Object));
        Assert.IsType<NotFoundObjectResult>(await CreateAdminController(db).DeleteUser("gone", deleter.Object));
        deleter.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteUser_LastAdmin_ReturnsConflict()
    {
        using var db = CreateDbContext();
        var user = new User { Id = "u9", FirstName = "F", LastName = "L" };
        MockUserManager.Setup(m => m.FindByIdAsync("u9")).ReturnsAsync(user);
        var deleter = new Mock<SjolystInnovation.AppKit.Auth.IAccountDeleter<User>>();
        deleter.Setup(d => d.DeleteAsync(user, It.IsAny<CancellationToken>())).ThrowsAsync(new SjolystInnovation.AppKit.Auth.LastAdminException());

        var conflict = Assert.IsType<ConflictObjectResult>(await CreateAdminController(db).DeleteUser("u9", deleter.Object));
        var body = System.Text.Json.JsonSerializer.SerializeToElement(conflict.Value);
        Assert.Equal("lastAdmin", body.GetProperty("code").GetString());
        Assert.Equal(new SjolystInnovation.AppKit.Auth.LastAdminException().Message, body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task DeleteUser_ConcurrentChange_ReturnsConflictWithItsCode()
    {
        using var db = CreateDbContext();
        var user = new User { Id = "u9", FirstName = "F", LastName = "L" };
        MockUserManager.Setup(m => m.FindByIdAsync("u9")).ReturnsAsync(user);
        var deleter = new Mock<SjolystInnovation.AppKit.Auth.IAccountDeleter<User>>();
        var refused = new SjolystInnovation.AppKit.Auth.AccountChangeConflictException(new InvalidOperationException("serialization failure"));
        deleter.Setup(d => d.DeleteAsync(user, It.IsAny<CancellationToken>())).ThrowsAsync(refused);

        var conflict = Assert.IsType<ConflictObjectResult>(await CreateAdminController(db).DeleteUser("u9", deleter.Object));
        var body = System.Text.Json.JsonSerializer.SerializeToElement(conflict.Value);
        Assert.Equal("accountChangeConflict", body.GetProperty("code").GetString());
        Assert.Equal(refused.Message, body.GetProperty("message").GetString());
    }

    private static async Task<Subscription> AddMarkedSubAsync(ApplicationDbContext db, string agreementId,
        SubscriptionStatus status = SubscriptionStatus.Stopped)
    {
        var sub = new Subscription
        {
            UserId = "user-1", ProductId = 1, VippsAgreementId = agreementId, Status = status,
            AgreementStopRequestedAt = DateTime.UtcNow.AddDays(-5), AgreementStopAlertedAt = DateTime.UtcNow.AddDays(-2)
        };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return sub;
    }

    private static Mock<IVippsService> AgreementIs(string? status, Exception? error = null)
    {
        var vipps = new Mock<IVippsService>();
        var read = vipps.Setup(v => v.GetAgreementAsync("agr_marked", It.IsAny<bool?>()));
        if (error != null) read.ThrowsAsync(error);
        else read.ReturnsAsync(new VippsAgreement { Id = "agr_marked", Status = status! });
        return vipps;
    }

    [Theory]
    [InlineData("STOPPED", SubscriptionStatus.Active, SubscriptionStatus.Stopped)]
    [InlineData("EXPIRED", SubscriptionStatus.Pending, SubscriptionStatus.Expired)]
    [InlineData("EXPIRED", SubscriptionStatus.Stopped, SubscriptionStatus.Expired)]
    public async Task ClearAgreementStop_WhenVippsSaysTheAgreementEnded_ClearsTheMark_AndFollowsTheAgreement(string status,
        SubscriptionStatus before, SubscriptionStatus after)
    {
        using var db = CreateDbContext();
        var sub = await AddMarkedSubAsync(db, "agr_marked", before);

        var result = await CreateAdminController(db).ClearAgreementStop(sub.Id, new ClearAgreementStopDto(), AgreementIs(status).Object);

        Assert.IsType<NoContentResult>(result);
        var cleared = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Null(cleared.AgreementStopRequestedAt);
        Assert.Null(cleared.AgreementStopAlertedAt);
        Assert.Equal(after, cleared.Status);
    }

    [Theory]
    [InlineData("ACTIVE", false)]
    [InlineData("PENDING", false)]
    [InlineData(null, true)]
    public async Task ClearAgreementStop_WhenVippsDoesNotSayTheAgreementEnded_KeepsTheMark_EvenWhenConfirmed(string? status, bool readFails)
    {
        using var db = CreateDbContext();
        var sub = await AddMarkedSubAsync(db, "agr_marked");
        var vipps = AgreementIs(status, readFails ? new VippsApiException("not found", null, System.Net.HttpStatusCode.NotFound) : null);

        var result = await CreateAdminController(db).ClearAgreementStop(sub.Id, new ClearAgreementStopDto { ConfirmNoAgreementInVipps = true }, vipps.Object);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.NotNull((await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).AgreementStopRequestedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearAgreementStop_WithoutAnAgreementId_NeedsTheConfirmation(bool confirmed)
    {
        using var db = CreateDbContext();
        var sub = await AddMarkedSubAsync(db, "", SubscriptionStatus.Pending);
        var vipps = new Mock<IVippsService>();

        var result = await CreateAdminController(db).ClearAgreementStop(sub.Id, new ClearAgreementStopDto { ConfirmNoAgreementInVipps = confirmed }, vipps.Object);

        var after = await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        if (confirmed)
        {
            Assert.IsType<NoContentResult>(result);
            Assert.Null(after.AgreementStopRequestedAt);
            Assert.Equal(SubscriptionStatus.Stopped, after.Status);
        }
        else
        {
            Assert.IsType<BadRequestObjectResult>(result);
            Assert.NotNull(after.AgreementStopRequestedAt);
            Assert.Equal(SubscriptionStatus.Pending, after.Status);
        }
        vipps.Verify(v => v.GetAgreementAsync(It.IsAny<string>(), It.IsAny<bool?>()), Times.Never);
    }

    [Fact]
    public async Task ClearAgreementStop_WithNoStopWaiting_IsRefused()
    {
        using var db = CreateDbContext();
        var sub = new Subscription { UserId = "user-1", ProductId = 1, VippsAgreementId = "agr_marked", Status = SubscriptionStatus.Active };
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).ClearAgreementStop(sub.Id, new ClearAgreementStopDto(), AgreementIs("STOPPED").Object);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(SubscriptionStatus.Active, (await db.Subscriptions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task GetStats_ActiveAutomations_CountsEnabledRulesThatCanRun()
    {
        var db = CreateDbContext();
        MockUserManager.Setup(m => m.Users).Returns(db.Users);
        db.Switches.Add(new garge_api.Models.Switch.Switch { Id = 10, Name = "sock", Type = "socket", Role = "switch" });
        db.DiscoveredDevices.Add(new garge_api.Models.Mqtt.DiscoveredDevice { DiscoveredBy = "gw", Target = "sock", Type = "socket", Timestamp = DateTime.UtcNow });
        db.Sensors.Add(new garge_api.Models.Sensor.Sensor { Id = 1, Name = "v", Type = "voltage", Role = "sensor", RegistrationCode = "rc", DefaultName = "Battery", ParentName = "gw" });
        db.Sensors.Add(new garge_api.Models.Sensor.Sensor { Id = 2, Name = "v2", Type = "voltage", Role = "sensor", RegistrationCode = "rc2", DefaultName = "Battery", ParentName = "gw2" });
        db.UserSensors.Add(new garge_api.Models.Sensor.UserSensor { UserId = "u1", SensorId = 1, IsOwner = true });
        db.UserSensors.Add(new garge_api.Models.Sensor.UserSensor { UserId = "u2", SensorId = 2, IsOwner = true });
        garge_api.Models.Automation.AutomationRule Rule(int sensorId, bool enabled) => new()
        {
            TargetType = "socket", TargetId = 10, SensorType = "voltage", SensorId = sensorId,
            Condition = "<", Threshold = 12.4, Action = "on", IsEnabled = enabled
        };
        db.AutomationRules.AddRange(Rule(1, true), Rule(1, false), Rule(2, true));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await CreateAdminController(db).GetStats();

        var dto = Assert.IsType<AdminStatsDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(1, dto.ActiveAutomations);
    }
}
