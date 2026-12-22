using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the AppKitSignUp migration on Postgres over users with and without accepted terms, then back down. Set
/// GARGE_TEST_POSTGRES to a connection string to run it. The test migrates a database of its own and drops it.
/// </summary>
public class SignUpMigrationTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Before = "20261221000418_DeclareSwitchesNameIndex";
    private const string SignUp = "20261222095642_AppKitSignUp";

    [Fact]
    public async Task Up_CopiesTheTermsIntoConsentRows_AndDropsTheColumns_AndDownCopiesTheLatestBack()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_signup_mig_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before, cancellationToken: Ct);
        try
        {
            await using var sql = new NpgsqlConnection(connection);
            await sql.OpenAsync(Ct);
            await ExecuteAsync(sql, """
                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                    "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "FirstName", "LastName",
                    "EmailVerificationAttempts", "PasswordResetAttempts", "CreatedAt", "IsDeleted",
                    "TermsAcceptedAt", "TermsVersion", "TermsAcceptedIp")
                VALUES
                    ('with', 'with', 'WITH', 'w@example.com', 'W@EXAMPLE.COM', true, false, false, true, 0, 'W', 'W', 0, 0, now(), false,
                     '2026-05-01 10:00:00+00', '2026-04-01T08:00:00.000000Z', '203.0.113.0'),
                    ('without', 'without', 'WITHOUT', 'o@example.com', 'O@EXAMPLE.COM', true, false, false, true, 0, 'O', 'O', 0, 0, now(), false,
                     NULL, NULL, NULL),
                    ('deleted', 'deleted', 'DELETED', 'd@example.com', 'D@EXAMPLE.COM', false, false, false, true, 0, 'Deleted', 'User', 0, 0, now(), true,
                     '2026-03-01 10:00:00+00', 'v-old', '192.0.2.0'),
                    ('noversion', 'noversion', 'NOVERSION', 'n@example.com', 'N@EXAMPLE.COM', true, false, false, true, 0, 'N', 'N', 0, 0, now(), false,
                     '2026-02-01 10:00:00+00', NULL, NULL);
                """);

            await migrator.MigrateAsync(SignUp, cancellationToken: Ct);

            var rows = await RowsAsync(sql, """
                SELECT "UserId", "Document", "Version", COALESCE("Locale", '-'), to_char("AcceptedAt" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), "Source", COALESCE("Ip", '-')
                FROM "AccountConsents" ORDER BY "UserId", "Document";
                """);
            Assert.Equal(
            [
                "deleted|age|16|-|2026-03-01 10:00|migration|-",
                "deleted|terms|v-old|-|2026-03-01 10:00|migration|-",
                "noversion|age|16|en|2026-02-01 10:00|migration|-",
                "noversion|terms|unversioned|en|2026-02-01 10:00|migration|-",
                "with|age|16|en|2026-05-01 10:00|migration|203.0.113.0",
                "with|terms|2026-04-01T08:00:00.000000Z|en|2026-05-01 10:00|migration|203.0.113.0",
            ], rows);
            Assert.Empty(await RowsAsync(sql, """
                SELECT column_name FROM information_schema.columns
                WHERE table_name = 'AspNetUsers' AND column_name IN ('TermsAcceptedAt', 'TermsVersion', 'TermsAcceptedIp');
                """));
            Assert.Equal(["t"], await RowsAsync(sql, """
                SELECT CASE WHEN i.indisunique THEN 't' ELSE 'f' END FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = 'EmailIndex';
                """));

            // A later acceptance is the one Down keeps.
            await ExecuteAsync(sql, """
                INSERT INTO "AccountConsents" ("UserId", "Document", "Version", "Locale", "AcceptedAt", "Source", "Ip")
                VALUES ('with', 'terms', '2026-06-01T08:00:00.000000Z', 'en', '2026-06-02 10:00:00+00', 'reaccept', '198.51.100.0');
                """);

            await migrator.MigrateAsync(Before, cancellationToken: Ct);

            Assert.Equal(
            [
                "deleted|2026-03-01 10:00|v-old|-",
                "noversion|2026-02-01 10:00|-|-",
                "with|2026-06-02 10:00|2026-06-01T08:00:00.000000Z|198.51.100.0",
                "without|-|-|-",
            ], await RowsAsync(sql, """
                SELECT "Id", COALESCE(to_char("TermsAcceptedAt" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), '-'), COALESCE("TermsVersion", '-'), COALESCE("TermsAcceptedIp", '-')
                FROM "AspNetUsers" ORDER BY "Id";
                """));

            await migrator.MigrateAsync(SignUp, cancellationToken: Ct);
            Assert.Equal(6, (await RowsAsync(sql, """SELECT "Id" FROM "AccountConsents";""")).Count);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
        }
    }

    [Fact]
    public async Task Up_StopsWithAClearMessage_WhenTwoAccountsShareAnEmail()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_signup_dup_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before, cancellationToken: Ct);
        try
        {
            await using var sql = new NpgsqlConnection(connection);
            await sql.OpenAsync(Ct);
            await ExecuteAsync(sql, """
                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                    "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "FirstName", "LastName",
                    "EmailVerificationAttempts", "PasswordResetAttempts", "CreatedAt", "IsDeleted")
                VALUES
                    ('a', 'a', 'A', 'same@example.com', 'SAME@EXAMPLE.COM', true, false, false, true, 0, 'A', 'A', 0, 0, now(), false),
                    ('b', 'b', 'B', 'Same@example.com', 'SAME@EXAMPLE.COM', true, false, false, true, 0, 'B', 'B', 0, 0, now(), false);
                """);

            var e = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(SignUp, cancellationToken: Ct));

            Assert.Contains("one account per email", e.MessageText);
            Assert.Equal(["0"], await RowsAsync(sql, """SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222095642_AppKitSignUp';"""));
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
