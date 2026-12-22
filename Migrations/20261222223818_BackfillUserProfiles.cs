using System.Globalization;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations;

/// <summary>
/// Gives every user without a profile row one with the defaults of a new user. Users an admin created had none. The
/// values come from <see cref="User.WithDefaultProfile"/>, so the defaults stay in one place. Down keeps the rows,
/// since they cannot be told apart from rows the users changed since.
/// </summary>
public partial class BackfillUserProfiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        var defaults = new User { FirstName = "", LastName = "" }.WithDefaultProfile().Profile!;
        // Raw SQL, since a data migration cannot use the DbContext. The values are written as SQL literals.
        migrationBuilder.Sql($"""
            INSERT INTO "UserProfiles" ("Id", "PriceZone", "PushNotificationsEnabled", "EmailNotificationsEnabled", "OfflineAlertThresholdHours")
            SELECT u."Id", '{defaults.PriceZone.Replace("'", "''")}', {Bool(defaults.PushNotificationsEnabled)}, {Bool(defaults.EmailNotificationsEnabled)},
                {defaults.OfflineAlertThresholdHours.ToString(CultureInfo.InvariantCulture)}
            FROM "AspNetUsers" u
            WHERE NOT EXISTS (SELECT 1 FROM "UserProfiles" p WHERE p."Id" = u."Id");
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }

    private static string Bool(bool value) => value ? "true" : "false";
}
