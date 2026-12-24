using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations;

/// <summary>
/// Adds the sent markers and try counters the background work claims its emails by. Orders and subscriptions past
/// pending were confirmed by the webhook before, so they are marked sent and the work leaves them alone.
/// </summary>
public partial class ShopWorkInBackground : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ActivationEmailAttemptedAt",
            table: "Subscriptions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ActivationEmailAttempts",
            table: "Subscriptions",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "ActivationEmailedAt",
            table: "Subscriptions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ChargeNotice",
            table: "Subscriptions",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "ChargeNoticeAttemptedAt",
            table: "Subscriptions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ChargeNoticeAttempts",
            table: "Subscriptions",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "ConfirmationAttemptedAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ConfirmationAttempts",
            table: "Orders",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "ConfirmationSentAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "EmailAttemptedAt",
            table: "Invoices",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "EmailAttempts",
            table: "Invoices",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.Sql("""
            UPDATE "Orders" SET "ConfirmationSentAt" = "CreatedAt" WHERE "Status" <> 0;
            UPDATE "Subscriptions" SET "ActivationEmailedAt" = COALESCE("StartDate", "CreatedAt") WHERE "Status" <> 0;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ActivationEmailAttemptedAt",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "ActivationEmailAttempts",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "ActivationEmailedAt",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "ChargeNotice",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "ChargeNoticeAttemptedAt",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "ChargeNoticeAttempts",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "ConfirmationAttemptedAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ConfirmationAttempts",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ConfirmationSentAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "EmailAttemptedAt",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "EmailAttempts",
            table: "Invoices");
    }
}
