using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace garge_api.Tests;

/// <summary>
/// Deletes the account through a second connection just before the first save that adds a row of type T, the way an
/// account deletion committing at that moment would. Runs on Postgres, since only a real database saves the row and
/// the account change all or nothing.
/// </summary>
public sealed class DeleteDuringSaveInterceptor<T>(string connectionString, string userId) : SaveChangesInterceptor where T : class
{
    private bool _done;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (!_done && eventData.Context!.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Added))
        {
            _done = true;
            await using var other = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options);
            var user = await other.Users.SingleAsync(u => u.Id == userId, cancellationToken);
            (user.IsDeleted, user.FirstName, user.LastName, user.ConcurrencyStamp) = (true, "Deleted", "User", Guid.NewGuid().ToString());
            await other.SaveChangesAsync(cancellationToken);
        }
        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>
    /// Migrates a database of its own, lets <paramref name="seed"/> fill it, runs <paramref name="test"/> with a context
    /// that deletes the account during the save, and drops the database. Skipped without GARGE_TEST_POSTGRES.
    /// </summary>
    public static async Task RunAsync(string userId, Func<ApplicationDbContext, Task> seed,
        Func<ApplicationDbContext, ApplicationDbContext, Task> test, CancellationToken ct)
    {
        var server = Environment.GetEnvironmentVariable("GARGE_TEST_POSTGRES");
        Xunit.Assert.SkipWhen(string.IsNullOrEmpty(server), "GARGE_TEST_POSTGRES is not set.");
        var connection = new NpgsqlConnectionStringBuilder(server) { Database = "garge_sale_race_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        await using var plain = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        await plain.Database.MigrateAsync(ct);
        try
        {
            await seed(plain);
            await using var racing = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection)
                .AddInterceptors(new DeleteDuringSaveInterceptor<T>(connection, userId))
                .Options);
            plain.ChangeTracker.Clear();
            await test(racing, plain);
        }
        finally
        {
            await plain.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
