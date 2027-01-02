using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace garge_api.Helpers
{
    /// <summary>
    /// Postgres advisory locks that let one instance at a time run a background job, such as while a deploy runs the
    /// old and the new instance side by side. They do nothing on the in-memory test provider.
    /// </summary>
    public sealed class JobLock : IAsyncDisposable
    {
        // Each job has its own key, apart from the startup seed key 0x6761726765_02 and the AppKit keys 0x4150_504B_4954_xxxx.
        internal const long UnclaimedHistoryKey = 0x6761726765_01;
        internal const long ChargeSchedulerKey = 0x6761726765_03;
        internal const long PriceChangeSweepKey = 0x6761726765_04;
        internal const long SensorChecksKey = 0x6761726765_05;
        internal const long ElectricityPriceFetchKey = 0x6761726765_06;
        internal const long ElectricityAveragesFetchKey = 0x6761726765_07;

        // The first half of the two-key locks taken for one sensor, which Postgres keeps apart from the one-key locks.
        internal const int BatteryHealthClass = 0x67617262;

        private readonly NpgsqlConnection? _connection;
        private readonly long _key;
        private readonly ILogger _logger;

        private JobLock(NpgsqlConnection? connection, long key, ILogger logger)
        {
            _connection = connection;
            _key = key;
            _logger = logger;
        }

        /// <summary>
        /// Takes the lock for <paramref name="key"/> when no other instance holds it, and keeps it until disposed.
        /// Returns null when another instance holds it.
        /// </summary>
        public static async Task<JobLock?> TryTakeAsync(ApplicationDbContext db, long key, ILogger logger, CancellationToken ct = default)
        {
            if (!db.Database.IsNpgsql())
                return new JobLock(null, key, logger);

            // The lock lives on a connection of its own outside the pool, so closing it always ends the session and
            // frees the lock, even when the unlock fails or the instance stops.
            // Server keepalives end the session, and free the lock, about a minute after the instance's node is gone.
            var builder = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Pooling = false };
            builder.Options = $"{builder.Options} -c tcp_keepalives_idle=30 -c tcp_keepalives_interval=10 -c tcp_keepalives_count=3".Trim();
            var connectionString = builder.ConnectionString;
            var connection = new NpgsqlConnection(connectionString);
            try
            {
                await connection.OpenAsync(ct);
                await using var tryLock = new NpgsqlCommand($"SELECT pg_try_advisory_lock({key})", connection);
                if ((bool)(await tryLock.ExecuteScalarAsync(ct))!)
                    return new JobLock(connection, key, logger);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
            await connection.DisposeAsync();
            return null;
        }

        /// <summary>
        /// Takes the lock for <paramref name="classKey"/> and <paramref name="objectKey"/> in the current transaction,
        /// waiting while another instance holds it. The lock ends with the transaction.
        /// </summary>
        public static async Task LockForTransactionAsync(ApplicationDbContext db, int classKey, int objectKey, CancellationToken ct = default)
        {
            if (!db.Database.IsNpgsql()) return;
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({classKey}, {objectKey})", ct);
        }

        public async ValueTask DisposeAsync()
        {
            if (_connection == null) return;
            try
            {
                await using var unlock = new NpgsqlCommand($"SELECT pg_advisory_unlock({_key})", _connection);
                await unlock.ExecuteScalarAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Releasing the job lock {Key} failed, closing its connection frees it", _key);
            }
            finally
            {
                await _connection.DisposeAsync();
            }
        }
    }
}
