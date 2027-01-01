using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using garge_api.Helpers;
using garge_api.Models;
using Xunit;

namespace garge_api.Tests;

public class MigrationSafetyTests
{
    // Every migration that shipped before deploys kept the old pod running. A migration not listed here
    // is checked, even when a late branch gives it an older timestamp.
    private static readonly HashSet<string> MigrationsBeforeRollingUpdates =
    [
        "20250216082129_UpdateDataBase",
        "20250216085212_RemovePhotoUrl",
        "20250216095054_AddSensorAndSensorDataTables",
        "20250216111838_UpdateSensorIdGeneration",
        "20250216114313_AddUniqueConstraintToSensorName",
        "20250216121914_UpdateSensorDataValueToJson",
        "20250317195634_AddEmailVerificationCodeToApplicationUser",
        "20250420120848_AddSwitchTable",
        "20250420142603_AddSwitchDataTable",
        "20250420154733_AddWebhookSubscriptionsTable",
        "20250624120014_SensorRegistrationCode",
        "20250624135832_RefreshToken",
        "20250624151317_ResetPassword",
        "20250625105712_CustomSensorName",
        "20250625111920_DefaultName",
        "20250626080118_UserSpecificCustomName",
        "20250730204431_mqtt",
        "20250801194420_AddUniqueConstraintToEMQXMqttAcl",
        "20250801200638_AddUniqueIndexToEMQXMqttUser",
        "20250803061311_UpdateDiscoveredDeviceUniqueIndex",
        "20250803061420_addDiscoveredDevice",
        "20250803071117_addSensorParentName",
        "20250809130416_AddAutomationRule",
        "20260326153548_AddBatteryHealth",
        "20260326185555_AddLastChargedAtToBatteryHealth",
        "20260330130000_AddSensorDataCompositeIndex",
        "20260408134000_ReattachBatteryHealthToVoltageSensor",
        "20260408190000_MergeStaleTypeSwitchRows",
        "20260408192000_AddUniqueSwitchNameAndDeduplicateSocket",
        "20260408193000_FixAutomationRuleTargetIdsAfterSwitchMerge",
        "20260409181827_AddGroups",
        "20260410154020_AddAutomationIsEnabledAndLastTriggered",
        "20260410160738_AddUserProfilePriceZone",
        "20260410174343_BackfillPriceZoneDefault",
        "20260410181921_RepairAutomationRulesSchema",
        "20260411085822_AddSwitchCustomNamesAndGroupSwitches",
        "20260411090703_FixPendingModelSnapshot",
        "20260411114035_MigrateToUserSensors",
        "20260411120121_CleanupSwitchRoles",
        "20260411121227_AddUserSwitches",
        "20260411121302_CheckPending",
        "20260414143352_AddElectricityPriceConditionAndStoredPrices",
        "20260414150302_AddElectricityPriceResolution",
        "20260414160611_AddAutomationTimerFields",
        "20260419174727_DeduplicateAndNormalizeElectricityPrices",
        "20260419180841_FixElectricityPriceNormalization",
        "20260419185052_CleanupBadElectricityPriceRows",
        "20260426194359_AddSensorActivity",
        "20260427143229_AddOdometerToSensorActivity",
        "20260427161221_AddCreatedAt",
        "20260427164549_AddSensorPhoto",
        "20260427195427_MergeAdminAndSensorPhoto",
        "20260428120000_FixCreatedAtMinValues",
        "20260501211440_AddWebhookSubscriptionSecret",
        "20260503080856_AddPushNotifications",
        "20260503090714_FixOfflineThresholdDefault",
        "20260503154745_AddAppSettings",
        "20260504155920_AddSubscriptionsAndShop",
        "20260504180843_AddSubscriptionConsent",
        "20260504181813_AddVippsWebhookSettings",
        "20260504191540_AddInvoicesAndCompanySettings",
        "20260505133116_AddVippsTestMode",
        "20260505152231_AddProductType",
        "20260505154916_AddUserSensorIsOwner",
        "20260506150516_AddProcessedWebhookEventsAndDataProtection",
        "20260506170855_AddVippsConfirmationUrl",
        "20260507154303_IncreaseVippsConfirmationUrlLength",
        "20260507194536_VippsConfirmationUrlToText",
        "20260507201522_InvoiceForOrderOrSubscription",
        "20260508161155_AddSubscriptionBillingAddress",
        "20260508192043_GdprComplianceSchema",
        "20260510084602_DropWebhookSubscriptions",
        "20260514061004_AddShopItemPhoto",
        "20260514063653_ExpandDescriptionLength",
        "20260514072604_AddSubscriptionQuantity",
        "20260514185631_AddBatteryHealthV2",
        "20260516193425_DropLegacyBatteryHealthFields",
        "20260517091613_CleanupLegacyBatteryHealthRows",
        "20260517161858_MakeDailyDropPctNullable",
        "20260520171339_AddSensorOwnershipPeriod",
        "20260520172615_AddSwitchOwnershipPeriod",
        "20260520175425_AddAnonymizedTelemetry",
        "20260520182743_AddSuspendedAtToUserDevices",
        "20260521150140_AddDataRetentionOptOut",
        "20260523060059_AddDailyStatSnapshot",
        "20260523065028_AddUserSensorSharePermission",
        "20260523071802_AddUserSwitchSharePermission",
        "20260523082723_DropSensorCalibrationOffset",
        "20260629140340_AddUserSensorVoltageThresholds",
        "20260727092348_AddPairingTokens",
        "20260926055643_UpdateCompanyLegalNameToAS",
        "20260927090000_AddGargeSecurity",
        "20260927090100_AddPipelineHealth",
        "20260927090200_GlobalSecurityAlertThreshold",
        "20260928141912_AddSensorSecurityCapability",
        "20261003084030_AddDeviceControllerLeases",
        "20261010084504_AddVippsTestWebhookRegistrations",
        "20261010102626_AddSubscriptionChargeAttempts",
        "20261010111337_VatInclusivePrices",
        "20261010130233_VatThreshold",
        "20261011082805_SensorDataCoveringIndexes",
        "20261011140855_AddPriceChanges",
        "20261011152340_InvoiceEmailedAt",
        "20261011170933_OrderCapturedAmount",
        "20261012143942_EmailVerificationAttempts",
        "20261012173720_VatRegisteredFrom",
        "20261012182136_RefundCreditNotes",
        "20261017062716_SplitCompanyAddress",
        "20261017070629_AddLegalPages",
        "20261020141914_LegalPageRevisions",
        "20261025131838_OutsideSalesMonths",
        "20261025132340_TermsVersionLength",
        "20261025195049_SubscriptionAgreementStops",
        "20261103184825_BatteryChargeHistory",
        "20261103204747_BatteryHealthReadingFacts",
        "20261104183729_BatteryChargeBaselineNullable",
        "20261115101256_PairingTokenProvisionedAt",
        "20261220143158_SubscriptionAgreementStopAlerted",
        "20261220150000_SubscriptionAgreementIdIndexSkipsEmpty",
        "20261220203235_SharePeriodsAndFirstClaim",
        "20261221000418_DeclareSwitchesNameIndex",
        "20261222095642_AppKitSignUp",
        "20261222223818_BackfillUserProfiles",
        "20261223234813_InvoiceBuyerSnapshot",
        "20261224124747_ShopWorkInBackground",
        "20261228104609_AddCompanyCountry",
        "20261231121333_AddConsentLogAndMarketingIds",
    ];

    // During a deploy the old pod still serves on the new schema, so a change it cannot read or write
    // breaks it. Such a change goes in two releases: expand first, then contract or backfill once no
    // running pod needs the old shape. Only that contract or backfill migration belongs here.
    private static readonly HashSet<string> AllowedContractMigrations = [];

    private static List<(string Id, Migration Migration)> Migrations() =>
        typeof(ApplicationDbContext).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Migration)) && !t.IsAbstract)
            .Select(t => (Id: t.GetCustomAttribute<MigrationAttribute>()?.Id, Type: t))
            .Where(m => m.Id is not null)
            .Select(m => (m.Id!, (Migration)Activator.CreateInstance(m.Type)!))
            .ToList();

    [Fact]
    public void Scan_FindsEveryMigrationBeforeRollingUpdates()
    {
        var ids = Migrations().Select(m => m.Id).ToHashSet();

        Assert.NotEmpty(MigrationsBeforeRollingUpdates);
        Assert.Subset(ids, MigrationsBeforeRollingUpdates);
    }

    [Fact]
    public void NewMigrations_KeepTheSchemaUsableForThePreviousRelease()
    {
        var offending = Migrations()
            .Where(m => !MigrationsBeforeRollingUpdates.Contains(m.Id) && !AllowedContractMigrations.Contains(m.Id))
            .SelectMany(m => m.Migration.UpOperations.Where(Breaks).Select(op => $"{m.Id}: {op.GetType().Name}"))
            .ToList();

        Assert.Empty(offending);
    }

    public static TheoryData<string, MigrationOperation, bool> Cases() => new()
    {
        { "drop table", new DropTableOperation { Name = "T" }, true },
        { "drop column", new DropColumnOperation { Name = "C", Table = "T" }, true },
        { "drop index", new DropIndexOperation { Name = "IX", Table = "T" }, true },
        { "drop primary key", new DropPrimaryKeyOperation { Name = "PK", Table = "T" }, true },
        { "drop unique constraint", new DropUniqueConstraintOperation { Name = "AK", Table = "T" }, true },
        { "rename table", new RenameTableOperation { Name = "T", NewName = "U" }, true },
        { "rename column", new RenameColumnOperation { Name = "C", Table = "T", NewName = "D" }, true },
        { "rename index", new RenameIndexOperation { Name = "IX", Table = "T", NewName = "IX2" }, true },
        { "add check constraint", new AddCheckConstraintOperation { Name = "CK", Table = "T", Sql = "x > 0" }, true },
        { "sql", new SqlOperation { Sql = "UPDATE t SET x = 1" }, true },
        { "non-transactional sql", new NonTransactionalSqlOperation { Statements = ["DROP INDEX CONCURRENTLY IF EXISTS \"IX\";"] }, true },
        { "not null add without default", new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(string), IsNullable = false }, true },
        { "not null add with default", new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(string), IsNullable = false, DefaultValue = "" }, false },
        { "not null add with default sql", new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(DateTime), IsNullable = false, DefaultValueSql = "now()" }, false },
        { "not null computed add", new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(string), IsNullable = false, ComputedColumnSql = "'x'" }, false },
        { "nullable add", new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(string), IsNullable = true }, false },
        { "alter to not null", Alter(old => old.IsNullable = true, alter => alter.IsNullable = false), true },
        { "alter removes default", Alter(old => old.DefaultValue = "", _ => { }), true },
        { "alter removes default sql", Alter(old => old.DefaultValueSql = "now()", _ => { }), true },
        { "alter changes column type", Alter(old => old.ColumnType = "text", alter => alter.ColumnType = "integer"), true },
        { "alter changes clr type", Alter(_ => { }, alter => alter.ClrType = typeof(int)), true },
        { "alter shrinks max length", Alter(old => old.MaxLength = 200, alter => alter.MaxLength = 100), true },
        { "alter grows max length", Alter(old => old.MaxLength = 100, alter => alter.MaxLength = 200), false },
        { "alter sets a column type the old column left unset", Alter(_ => { }, alter => alter.ColumnType = "text"), false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Breaks_FlagsOnlyChangesThePreviousReleaseCannotRunOn(string name, MigrationOperation operation, bool expected)
    {
        Assert.True(expected == Breaks(operation), name);
    }

    private static AlterColumnOperation Alter(Action<ColumnOperation> old, Action<AlterColumnOperation> alter)
    {
        var oldColumn = new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(string), IsNullable = false };
        old(oldColumn);
        var operation = new AlterColumnOperation
        {
            Name = "C",
            Table = "T",
            ClrType = typeof(string),
            IsNullable = oldColumn.IsNullable,
            OldColumn = oldColumn,
        };
        alter(operation);
        return operation;
    }

    private static bool Breaks(MigrationOperation operation) => operation switch
    {
        DropTableOperation or DropColumnOperation or RenameTableOperation or RenameColumnOperation
            or RenameIndexOperation or DropIndexOperation or DropPrimaryKeyOperation
            or DropUniqueConstraintOperation or AddCheckConstraintOperation or SqlOperation or NonTransactionalSqlOperation => true,
        AddColumnOperation add => !add.IsNullable && add.DefaultValue is null && add.DefaultValueSql is null && add.ComputedColumnSql is null,
        AlterColumnOperation alter => Narrows(alter, alter.OldColumn),
        _ => false
    };

    private static bool Narrows(AlterColumnOperation alter, ColumnOperation old) =>
        (old.IsNullable && !alter.IsNullable)
        || (!alter.IsNullable && old.DefaultValue is not null && alter.DefaultValue is null)
        || (!alter.IsNullable && old.DefaultValueSql is not null && alter.DefaultValueSql is null)
        || (old.ClrType is not null && alter.ClrType is not null && alter.ClrType != old.ClrType)
        || (old.ColumnType is not null && alter.ColumnType is not null && alter.ColumnType != old.ColumnType)
        || (alter.MaxLength is { } max && (old.MaxLength is not { } oldMax || max < oldMax));
}
