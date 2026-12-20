using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations;

/// <inheritdoc />
public partial class SharePeriodsAndFirstClaim : Migration
{
    /// <summary>
    /// Marks the devices that have been claimed and the open periods that a share opened. A device counts as
    /// claimed when it has, or once had, an ownership period or a member, or has readings. Readings with no period
    /// or member left say nothing about whether someone owned them, so the next claim starts at claim time. An open period of a user who holds the device through a share today was opened
    /// by that share. A closed period cannot be told apart from an ended ownership, so it stays an owner's period.
    /// </summary>
    internal const string BackfillSql = """
            UPDATE "Sensors" s SET "HasBeenClaimed" = TRUE
            WHERE EXISTS (SELECT 1 FROM "SensorOwnershipPeriods" p WHERE p."SensorId" = s."Id")
               OR EXISTS (SELECT 1 FROM "UserSensors" us WHERE us."SensorId" = s."Id")
               OR EXISTS (SELECT 1 FROM "SensorData" d WHERE d."SensorId" = s."Id");
            UPDATE "Switches" w SET "HasBeenClaimed" = TRUE
            WHERE EXISTS (SELECT 1 FROM "SwitchOwnershipPeriods" p WHERE p."SwitchId" = w."Id")
               OR EXISTS (SELECT 1 FROM "UserSwitches" us WHERE us."SwitchId" = w."Id")
               OR EXISTS (SELECT 1 FROM "SwitchData" d WHERE d."SwitchId" = w."Id");
            UPDATE "SensorOwnershipPeriods" p SET "FromShare" = TRUE
            WHERE p."EndedAt" IS NULL
              AND EXISTS (SELECT 1 FROM "UserSensors" us
                          WHERE us."UserId" = p."UserId" AND us."SensorId" = p."SensorId" AND NOT us."IsOwner");
            UPDATE "SwitchOwnershipPeriods" p SET "FromShare" = TRUE
            WHERE p."EndedAt" IS NULL
              AND EXISTS (SELECT 1 FROM "UserSwitches" us
                          WHERE us."UserId" = p."UserId" AND us."SwitchId" = p."SwitchId" AND NOT us."IsOwner");
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "HasBeenClaimed",
            table: "Switches",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "FromShare",
            table: "SwitchOwnershipPeriods",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "HasBeenClaimed",
            table: "Sensors",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "FromShare",
            table: "SensorOwnershipPeriods",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.Sql(BackfillSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "HasBeenClaimed",
            table: "Switches");

        migrationBuilder.DropColumn(
            name: "FromShare",
            table: "SwitchOwnershipPeriods");

        migrationBuilder.DropColumn(
            name: "HasBeenClaimed",
            table: "Sensors");

        migrationBuilder.DropColumn(
            name: "FromShare",
            table: "SensorOwnershipPeriods");
    }
}
