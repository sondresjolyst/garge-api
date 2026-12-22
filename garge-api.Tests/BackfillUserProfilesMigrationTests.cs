using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Runs the BackfillUserProfiles migration on Postgres over users with and without a profile. Set GARGE_TEST_POSTGRES to a
/// connection string to run it. The test migrates a database of its own and drops it.
/// </summary>
public class BackfillUserProfilesMigrationTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Before = "20261222095642_AppKitSignUp";
    private const string Backfill = "20261222223818_BackfillUserProfiles";

    [Fact]
    public async Task Up_GivesUsersWithoutAProfileTheDefaults_AndKeepsExistingProfiles()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_profile_mig_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before, cancellationToken: Ct);
        try
        {
            await using var sql = new NpgsqlConnection(connection);
            await sql.OpenAsync(Ct);
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                    "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "FirstName", "LastName",
                    "EmailVerificationAttempts", "PasswordResetAttempts", "CreatedAt", "IsDeleted")
                VALUES
                    ('invited', 'invited', 'INVITED', 'i@example.com', 'I@EXAMPLE.COM', true, false, false, true, 0, 'I', 'I', 0, 0, now(), false),
                    ('signed-up', 'signed-up', 'SIGNED-UP', 's@example.com', 'S@EXAMPLE.COM', true, false, false, true, 0, 'S', 'S', 0, 0, now(), false);
                INSERT INTO "UserProfiles" ("Id", "PriceZone", "PushNotificationsEnabled", "EmailNotificationsEnabled", "OfflineAlertThresholdHours")
                VALUES ('signed-up', 'NO4', true, false, 12);
                """, sql))
                await insert.ExecuteNonQueryAsync(Ct);

            await migrator.MigrateAsync(Backfill, cancellationToken: Ct);

            var defaults = new User { FirstName = "", LastName = "" }.WithDefaultProfile().Profile!;
            Assert.Equal(
            [
                $"invited|{defaults.PriceZone}|{defaults.PushNotificationsEnabled}|{defaults.EmailNotificationsEnabled}|{defaults.OfflineAlertThresholdHours}",
                "signed-up|NO4|True|False|12",
            ], await RowsAsync(sql, """
                SELECT "Id", "PriceZone", "PushNotificationsEnabled", "EmailNotificationsEnabled", "OfflineAlertThresholdHours"
                FROM "UserProfiles" ORDER BY "Id";
                """));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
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
