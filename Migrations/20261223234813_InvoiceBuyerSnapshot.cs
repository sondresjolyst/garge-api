using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace garge_api.Migrations;

/// <summary>
/// Keeps the buyer on every invoice and credit note, and on orders and subscriptions a deleted account can still be
/// invoiced for. Fills in the buyer on every invoice and credit note from the accounts, orders and subscriptions as they
/// are now. A deleted account's name and email were already replaced, so only its addresses are kept. Then the data the
/// account deletion now erases goes for the accounts deleted before: pairing tokens, profiles, the consent IP and
/// billing address of subscriptions, and the shipping address of finished orders. A subscription's billing address is kept
/// as the buyer's address first, for a charge that may still be captured. The name is already gone for those accounts. Down drops the columns and cannot
/// bring the erased data back.
/// </summary>
public partial class InvoiceBuyerSnapshot : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "BuyerAddress",
            table: "Subscriptions",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "BuyerKeptUntil",
            table: "Subscriptions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BuyerName",
            table: "Subscriptions",
            type: "character varying(101)",
            maxLength: 101,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BuyerName",
            table: "Orders",
            type: "character varying(101)",
            maxLength: 101,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BuyerAddress",
            table: "Invoices",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BuyerEmail",
            table: "Invoices",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BuyerName",
            table: "Invoices",
            type: "character varying(101)",
            maxLength: 101,
            nullable: true);

        // Raw SQL, since a data migration cannot use the DbContext. The backfill takes the account data as it is when the
        // migration runs, which for an invoice issued long ago may differ from what it showed. Order statuses are kept as
        // literals so the migration does not change with the app code: 2 Failed, 3 Refunded, 5 Cancelled for orders, and
        // 0 Pending, 1 Active for subscriptions. A subscription that has ended keeps the address for the same 30 days of
        // grace the daily sweep gives.
        migrationBuilder.Sql("""
            UPDATE "Invoices" i
            SET "BuyerName" = CASE WHEN u."IsDeleted" THEN NULL ELSE u."FirstName" || ' ' || u."LastName" END,
                "BuyerEmail" = CASE WHEN u."IsDeleted" THEN NULL ELSE u."Email" END,
                "BuyerAddress" = o."ShippingAddress"
            FROM "Orders" o
            JOIN "AspNetUsers" u ON u."Id" = o."UserId"
            WHERE i."OrderId" = o."Id";

            UPDATE "Invoices" i
            SET "BuyerName" = CASE WHEN u."IsDeleted" THEN NULL ELSE u."FirstName" || ' ' || u."LastName" END,
                "BuyerEmail" = CASE WHEN u."IsDeleted" THEN NULL ELSE u."Email" END,
                "BuyerAddress" = s."BillingAddress"
            FROM "Subscriptions" s
            JOIN "AspNetUsers" u ON u."Id" = s."UserId"
            WHERE i."SubscriptionId" = s."Id";

            UPDATE "Invoices" r
            SET "BuyerName" = o."BuyerName", "BuyerEmail" = o."BuyerEmail", "BuyerAddress" = o."BuyerAddress"
            FROM "Invoices" o
            WHERE r."ReplacesInvoiceId" = o."Id";

            UPDATE "Invoices" c
            SET "BuyerName" = o."BuyerName", "BuyerEmail" = o."BuyerEmail", "BuyerAddress" = o."BuyerAddress"
            FROM "Invoices" o
            WHERE c."CreditsInvoiceId" = o."Id";

            DELETE FROM "PairingTokens" t
            USING "AspNetUsers" u
            WHERE u."Id" = t."UserId" AND u."IsDeleted";

            DELETE FROM "UserProfiles" p
            USING "AspNetUsers" u
            WHERE u."Id" = p."Id" AND u."IsDeleted";

            UPDATE "Subscriptions" s
            SET "BuyerAddress" = s."BillingAddress",
                "BuyerKeptUntil" = CASE WHEN s."Status" IN (0, 1) OR s."AgreementStopRequestedAt" IS NOT NULL
                    THEN NULL ELSE now() + interval '30 days' END
            FROM "AspNetUsers" u
            WHERE u."Id" = s."UserId" AND u."IsDeleted" AND s."BillingAddress" IS NOT NULL;

            UPDATE "Subscriptions" s
            SET "ConsentIp" = NULL, "BillingAddress" = NULL
            FROM "AspNetUsers" u
            WHERE u."Id" = s."UserId" AND u."IsDeleted";

            UPDATE "Orders" o
            SET "ShippingAddress" = NULL
            FROM "AspNetUsers" u
            WHERE u."Id" = o."UserId" AND u."IsDeleted"
              AND (o."ShippedAt" IS NOT NULL OR o."Status" IN (2, 3, 5));
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "BuyerAddress",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "BuyerKeptUntil",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "BuyerName",
            table: "Subscriptions");

        migrationBuilder.DropColumn(
            name: "BuyerName",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "BuyerAddress",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "BuyerEmail",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "BuyerName",
            table: "Invoices");
    }
}
