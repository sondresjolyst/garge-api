using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations;

/// <summary>
/// Gives every user without a profile row one with the defaults of a new user. Users an admin created had none. Down
/// keeps the rows, since they cannot be told apart from rows the users changed since.
/// </summary>
public partial class BackfillUserProfiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Raw SQL, since a data migration cannot use the DbContext. The values are the profile defaults when this migration
        // was written, kept as literals so the migration does not change with the app code.
        migrationBuilder.Sql("""
            INSERT INTO "UserProfiles" ("Id", "PriceZone", "PushNotificationsEnabled", "EmailNotificationsEnabled", "OfflineAlertThresholdHours")
            SELECT u."Id", 'NO2', false, true, 4
            FROM "AspNetUsers" u
            WHERE NOT EXISTS (SELECT 1 FROM "UserProfiles" p WHERE p."Id" = u."Id");
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
