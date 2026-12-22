using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace garge_api.Tests;

/// <summary>
/// Applies every migration to an empty Postgres database with EF's non-transactional operation warning turned into an
/// error, so a migration that mixes a non-transactional statement with other operations fails here. Set
/// GARGE_TEST_POSTGRES to a connection string to run it. The test migrates a database of its own and drops it.
/// </summary>
public class MigrationTransactionWarningTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_EmptyDatabase_RaisesNoNonTransactionalOperationWarning()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(ConnectionString), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "garge_tx_warning_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connection)
            .ConfigureWarnings(w => w.Throw(RelationalEventId.NonTransactionalMigrationOperationWarning))
            .Options);
        try
        {
            await db.Database.MigrateAsync(Ct);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
