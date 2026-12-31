using Mapster;
using garge_api.Dtos.Admin;
using garge_api.Dtos.Automation;
using garge_api.Dtos.Electricity;
using garge_api.Dtos.Group;
using garge_api.Dtos.Sensor;
using garge_api.Dtos.Shop;
using garge_api.Dtos.Subscription;
using garge_api.Dtos.Switch;
using garge_api.Dtos.User;
using garge_api.Models.Admin;
using garge_api.Models.Automation;
using garge_api.Models.Electricity;
using garge_api.Models.Group;
using garge_api.Models.Sensor;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using garge_api.Models.Switch;

public class MappingProfile : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        // Admin mappings
        config.NewConfig<AppSettings, AppSettingsDto>();
        config.NewConfig<UpdateAppSettingsDto, AppSettings>()
            .IgnoreNullValues(true);
        config.NewConfig<AppSettings, MarketingSettingsDto>();
        config.NewConfig<UpdateMarketingSettingsDto, AppSettings>()
            .Map(d => d.MetaPixelId, s => MarketingIds.Normalize(s.MetaPixelId))
            .Map(d => d.TikTokPixelId, s => MarketingIds.Normalize(s.TikTokPixelId))
            .Map(d => d.GoogleAnalyticsId, s => MarketingIds.Normalize(s.GoogleAnalyticsId));

        // Electricity mappings
        config.NewConfig<PriceResponse, PriceResponseDto>();
        config.NewConfig<AreaPrices, AreaPricesDto>();
        config.NewConfig<PriceEntry, PriceEntryDto>();

        // Sensor mappings
        config.NewConfig<CreateSensorDataDto, SensorData>();
        config.NewConfig<CreateSensorDto, Sensor>();
        config.NewConfig<Sensor, SensorDto>().TwoWays();
        config.NewConfig<UpdateSensorDto, Sensor>();
        config.NewConfig<SensorData, SensorDataDto>().TwoWays();
        config.NewConfig<BatteryHealth, BatteryHealthDto>();
        config.NewConfig<BatteryChargeEvent, BatteryChargeEventDto>();
        config.NewConfig<SensorActivity, SensorActivityDto>().TwoWays();
        config.NewConfig<CreateSensorActivityDto, SensorActivity>();
        config.NewConfig<UpdateSensorActivityDto, SensorActivity>();

        // Switch mappings
        config.NewConfig<Switch, SwitchDto>().TwoWays();
        config.NewConfig<CreateSwitchDto, Switch>();
        config.NewConfig<UpdateSwitchDto, Switch>();
        config.NewConfig<SwitchData, SwitchDataDto>().TwoWays();
        config.NewConfig<CreateSwitchDataDto, SwitchData>();

        // Automation mappings. All AutomationRuleDto members share the entity's names (the entity's
        // extra CreatedAt is simply not present on the DTO), so a default name-based map reproduces
        // the previous hand-written projection field-for-field.
        config.NewConfig<AutomationRule, AutomationRuleDto>();

        // Group mappings. Id/Name/Icon map by name; the sensor/switch id lists are flattened from
        // the join navigations, matching the previous manual projection.
        config.NewConfig<Group, GroupDto>()
            .Map(d => d.SensorIds, s => s.GroupSensors.Select(gs => gs.SensorId).ToList())
            .Map(d => d.SwitchIds, s => s.GroupSwitches.Select(gs => gs.SwitchId).ToList());

        // User mappings
        config.NewConfig<UserProfile, UserProfileDto>()
            .Map(d => d.FirstName, s => s.User.FirstName)
            .Map(d => d.LastName, s => s.User.LastName)
            .Map(d => d.Email, s => s.User.Email)
            .Map(d => d.PhoneNumber, s => s.User.PhoneNumber)
            .Map(d => d.EmailConfirmed, s => s.User.EmailConfirmed);

        // Subscription plan mappings
        config.NewConfig<Product, ProductResponseDto>()
            .Map(d => d.Interval, s => s.Interval.ToString())
            .Map(d => d.Type, s => s.Type.ToString());
        config.NewConfig<CreateProductDto, Product>();
        config.NewConfig<UpdateProductDto, Product>();

        config.NewConfig<garge_api.Models.Subscription.Subscription, SubscriptionResponseDto>()
            .Map(d => d.Status, s => s.Status.ToString())
            .Map(d => d.Interval, s => s.Product != null ? s.Product.Interval.ToString() : string.Empty)
            .Map(d => d.ProductName, s => s.Product != null ? s.Product.Name : string.Empty)
            .Map(d => d.ProductType, s => s.Product != null ? s.Product.Type.ToString() : string.Empty)
            .Map(d => d.PriceInOre, s => s.UnitPriceInOre)
            .Map(d => d.UpcomingPriceInOre, s => UpcomingNotice(s) != null ? UpcomingNotice(s)!.PriceChange!.NewPriceInOre : (int?)null)
            .Map(d => d.UpcomingPriceFrom, s => UpcomingNotice(s) != null ? UpcomingNotice(s)!.EffectiveFrom : null)
            .Map(d => d.Quantity, s => s.Quantity);

        // Shop mappings
        config.NewConfig<ShopItem, ShopItemResponseDto>();
        config.NewConfig<CreateShopItemDto, ShopItem>();
        config.NewConfig<UpdateShopItemDto, ShopItem>();

        config.NewConfig<Order, OrderResponseDto>()
            .Map(d => d.Status, s => s.Status.ToString())
            .Map(d => d.Items, s => s.OrderItems)
            .Map(d => d.HasInvoice, s => s.Invoice != null);

        config.NewConfig<OrderItem, OrderItemResponseDto>()
            .Map(d => d.ShopItemName, s => s.ShopItem != null ? s.ShopItem.Name : string.Empty);

        config.NewConfig<Invoice, InvoiceResponseDto>();

        config.NewConfig<Order, AdminOrderResponseDto>()
            .Map(d => d.Status, s => s.Status.ToString())
            .Map(d => d.Items, s => s.OrderItems)
            .Map(d => d.HasInvoice, s => s.Invoice != null)
            .Map(d => d.HasInvoicePdf, s => s.Invoice != null && s.Invoice.PdfData.Length > 0)
            .Map(d => d.UserEmail, s => s.User != null ? s.User.Email ?? string.Empty : string.Empty)
            .Map(d => d.UserName, s => s.User != null ? s.User.FirstName + " " + s.User.LastName : string.Empty);
    }

    // The notified increase still ahead of the subscriber, from the notices the query loaded.
    private static PriceChangeNotice? UpcomingNotice(garge_api.Models.Subscription.Subscription sub) =>
        sub.PriceChangeNotices
            .Where(n => n.AppliedAt == null && n.NotifiedAt != null && n.PriceChange is { CancelledAt: null })
            .OrderByDescending(n => n.EffectiveFrom)
            .FirstOrDefault();
}
