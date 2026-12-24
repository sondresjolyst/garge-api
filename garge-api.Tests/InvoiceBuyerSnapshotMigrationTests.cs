using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the InvoiceBuyerSnapshot migration on Postgres over a live and a deleted account. Set GARGE_TEST_POSTGRES to a
/// connection string to run it. The test migrates a database of its own and drops it.
/// </summary>
public class InvoiceBuyerSnapshotMigrationTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Before = "20261222223818_BackfillUserProfiles";
    private const string Snapshot = "20261223234813_InvoiceBuyerSnapshot";

    [Fact]
    public async Task Up_KeepsTheBuyerOnEveryDocument_AndErasesWhatADeletionNowErasesForAccountsDeletedBefore()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_buyer_mig_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before, cancellationToken: Ct);
        try
        {
            await using var sql = new NpgsqlConnection(connection);
            await sql.OpenAsync(Ct);
            // Orders: 1 live shipped, 2 deleted shipped, 3 deleted refunded, 4 deleted reserved, 5 deleted pending.
            // Invoices: 1 live order, 2 live charge, 3 deleted order, 4 deleted charge, 5 credits 2, 6 replaces 2,
            // 7 credits 6, 8 credits 3.
            await ExecuteAsync(sql, """
                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                    "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "FirstName", "LastName",
                    "EmailVerificationAttempts", "PasswordResetAttempts", "CreatedAt", "IsDeleted")
                VALUES
                    ('live', 'live', 'LIVE', 'kari@example.com', 'KARI@EXAMPLE.COM', true, false, false, true, 0, 'Kari', 'Nordmann', 0, 0, now(), false),
                    ('gone', 'deleted-gone', 'DELETED-GONE', 'deleted-gone@deleted.invalid', 'DELETED-GONE@DELETED.INVALID', false, false, false, true, 0, 'Deleted', 'User', 0, 0, now(), true);
                INSERT INTO "Products" ("Id", "Name", "PriceInOre", "Interval", "IsActive", "CreatedAt") VALUES (1, 'Garge Basic', 4900, 0, true, now());
                INSERT INTO "Subscriptions" ("Id", "UserId", "ProductId", "VippsAgreementId", "Status", "CreatedAt", "UpdatedAt", "ConsentAcceptedAt", "ConsentIp", "BillingAddress")
                VALUES
                    (1, 'live', 1, 'agr-live', 1, now(), now(), '2026-03-01 10:00:00+00', '203.0.113.7', 'Live billing 1'),
                    (2, 'gone', 1, 'agr-gone', 2, now(), now(), '2026-03-01 10:00:00+00', '198.51.100.9', 'Gone billing 2'),
                    (3, 'gone', 1, 'agr-gone-open', 1, now(), now(), '2026-03-01 10:00:00+00', '198.51.100.9', 'Gone billing 3');
                INSERT INTO "Orders" ("Id", "UserId", "Status", "TotalInOre", "CreatedAt", "UpdatedAt", "ShippedAt", "ShippingAddress")
                VALUES
                    (1, 'live', 1, 9900, now(), now(), now(), 'Live street 1'),
                    (2, 'gone', 1, 9900, now(), now(), now(), 'Gone street 2'),
                    (3, 'gone', 3, 9900, now(), now(), NULL, 'Gone street 3'),
                    (4, 'gone', 4, 9900, now(), now(), NULL, 'Gone street 4'),
                    (5, 'gone', 0, 9900, now(), now(), NULL, 'Gone street 5');
                INSERT INTO "Invoices" ("Id", "OrderId", "SubscriptionId", "CreditsInvoiceId", "ReplacesInvoiceId", "Kind", "AmountInOre", "IssuedAt", "PdfData")
                VALUES
                    (1, 1, NULL, NULL, NULL, 0, 9900, now(), '\x01'),
                    (2, NULL, 1, NULL, NULL, 0, 4900, now(), '\x01'),
                    (3, 2, NULL, NULL, NULL, 0, 9900, now(), '\x01'),
                    (4, NULL, 2, NULL, NULL, 0, 4900, now(), '\x01'),
                    (5, NULL, NULL, 2, NULL, 1, -4900, now(), '\x01'),
                    (6, NULL, NULL, NULL, 2, 0, 4900, now(), '\x01'),
                    (7, NULL, NULL, 6, NULL, 1, -1000, now(), '\x01'),
                    (8, NULL, NULL, 3, NULL, 1, -9900, now(), '\x01');
                INSERT INTO "PairingTokens" ("Id", "Token", "UserId", "CreatedAt", "ExpiresAt", "ConsumedAt")
                VALUES (1, 'LIVE00000001', 'live', now(), now(), NULL), (2, 'GONE00000001', 'gone', now(), now(), NULL), (3, 'GONE00000002', 'gone', now(), now(), now());
                INSERT INTO "UserProfiles" ("Id") VALUES ('live'), ('gone');
                """);

            await migrator.MigrateAsync(Snapshot, cancellationToken: Ct);

            Assert.Equal(
            [
                "1|Kari Nordmann|kari@example.com|Live street 1",
                "2|Kari Nordmann|kari@example.com|Live billing 1",
                "3|-|-|Gone street 2",
                "4|-|-|Gone billing 2",
                "5|Kari Nordmann|kari@example.com|Live billing 1",
                "6|Kari Nordmann|kari@example.com|Live billing 1",
                "7|Kari Nordmann|kari@example.com|Live billing 1",
                "8|-|-|Gone street 2",
            ], await RowsAsync(sql, """
                SELECT "Id", COALESCE("BuyerName", '-'), COALESCE("BuyerEmail", '-'), COALESCE("BuyerAddress", '-') FROM "Invoices" ORDER BY "Id";
                """));
            Assert.Equal(["1|Live street 1", "2|-", "3|-", "4|Gone street 4", "5|Gone street 5"], await RowsAsync(sql, """
                SELECT "Id", COALESCE("ShippingAddress", '-') FROM "Orders" ORDER BY "Id";
                """));
            // A deleted account's billing address is kept as the buyer's: for 30 days on an ended subscription, and while
            // a charge can come on an open one.
            Assert.Equal(
            [
                "1|203.0.113.7|Live billing 1|2026-03-01|-|-",
                "2|-|-|2026-03-01|Gone billing 2|30 days",
                "3|-|-|2026-03-01|Gone billing 3|-",
            ], await RowsAsync(sql, """
                SELECT "Id", COALESCE("ConsentIp", '-'), COALESCE("BillingAddress", '-'), to_char("ConsentAcceptedAt" AT TIME ZONE 'UTC', 'YYYY-MM-DD'),
                    COALESCE("BuyerAddress", '-'),
                    CASE WHEN "BuyerKeptUntil" IS NULL THEN '-' WHEN "BuyerKeptUntil" BETWEEN now() + interval '29 days' AND now() + interval '31 days' THEN '30 days' ELSE 'wrong' END
                FROM "Subscriptions" ORDER BY "Id";
                """));
            Assert.Equal(["live"], await RowsAsync(sql, """SELECT "UserId" FROM "PairingTokens";"""));
            Assert.Equal(["live"], await RowsAsync(sql, """SELECT "Id" FROM "UserProfiles";"""));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> RowsAsync(NpgsqlConnection connection, string sql)
    {
        var rows = new List<string>();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i).ToString())));
        return rows;
    }
}
