using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace garge_api.Services
{
    /// <summary>
    /// Anonymizes the history of devices people no longer own. After an unclaim the user's ownership period stays,
    /// so a user who claims the device again sees their full history. Once the last of their owner periods on a
    /// device has been closed for longer than <see cref="SuspendedSensorPurgeService.Retention"/>, the readings only
    /// those periods cover move to the anonymized store and the periods go, the same way account deletion does it.
    /// Closed share periods older than the same limit are deleted, since they hold no readings of their own.
    /// </summary>
    public class UnclaimedHistoryAnonymizationService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

        /// <summary>Postgres advisory lock key, so two pods never run the job at the same time.</summary>
        internal const long LockKey = 0x6761726765_01;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<UnclaimedHistoryAnonymizationService> _logger;

        public UnclaimedHistoryAnonymizationService(IServiceScopeFactory scopeFactory, ILogger<UnclaimedHistoryAnonymizationService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (TaskCanceledException) { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var anonymizer = scope.ServiceProvider.GetRequiredService<IAnonymizationService>();
                    var removed = await RunOnceAsync(db, anonymizer, _logger, SuspendedSensorPurgeService.Retention, DateTime.UtcNow, stoppingToken);
                    if (removed > 0)
                        _logger.LogInformation("Removed {Count} ownership periods closed for more than {Days} days", removed, SuspendedSensorPurgeService.Retention.TotalDays);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Anonymizing the history of removed devices failed");
                }

                try { await Task.Delay(Interval, stoppingToken); }
                catch (TaskCanceledException) { break; }
            }
        }

        /// <summary>
        /// Runs <see cref="AnonymizeExpiredAsync"/> while holding a Postgres advisory lock. When another instance
        /// holds it, the run is skipped and 0 is returned.
        /// </summary>
        internal static async Task<int> RunOnceAsync(ApplicationDbContext db, IAnonymizationService anonymizer, ILogger logger,
            TimeSpan retention, DateTime now, CancellationToken ct = default)
        {
            if (!db.Database.IsNpgsql())
                return await AnonymizeExpiredAsync(db, anonymizer, logger, retention, now, ct);

            // The lock lives on a connection of its own outside the pool, so closing it always ends the session and
            // frees the lock, even when the unlock fails.
            var lockConnectionString = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Pooling = false }.ConnectionString;
            await using var lockConnection = new NpgsqlConnection(lockConnectionString);
            await lockConnection.OpenAsync(ct);
            await using (var tryLock = new NpgsqlCommand($"SELECT pg_try_advisory_lock({LockKey})", lockConnection))
            {
                if (!(bool)(await tryLock.ExecuteScalarAsync(ct))!)
                {
                    logger.LogInformation("Skipped anonymizing the history of removed devices, another instance is running it");
                    return 0;
                }
            }
            try
            {
                return await AnonymizeExpiredAsync(db, anonymizer, logger, retention, now, ct);
            }
            finally
            {
                try
                {
                    await using var unlock = new NpgsqlCommand($"SELECT pg_advisory_unlock({LockKey})", lockConnection);
                    await unlock.ExecuteScalarAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Releasing the anonymization lock failed, closing its connection frees it");
                }
            }
        }

        // The clock runs from the user's latest removal of the device. A user who claims it again and removes it later
        // keeps the whole history for another six months. A period ended exactly at the cutoff stays.
        private static IQueryable<SensorOwnershipPeriod> DueSensorPeriods(ApplicationDbContext db, DateTime cutoff) =>
            db.SensorOwnershipPeriods.Where(p => !p.FromShare
                && !db.SensorOwnershipPeriods.Any(q => q.UserId == p.UserId && q.SensorId == p.SensorId && !q.FromShare
                    && (q.EndedAt == null || q.EndedAt >= cutoff)));

        private static IQueryable<SwitchOwnershipPeriod> DueSwitchPeriods(ApplicationDbContext db, DateTime cutoff) =>
            db.SwitchOwnershipPeriods.Where(p => !p.FromShare
                && !db.SwitchOwnershipPeriods.Any(q => q.UserId == p.UserId && q.SwitchId == p.SwitchId && !q.FromShare
                    && (q.EndedAt == null || q.EndedAt >= cutoff)));

        /// <summary>
        /// Anonymizes every owner period of a sensor or switch whose user has had no open or recently closed owner
        /// period on that device for longer than <paramref name="retention"/>, and deletes share periods closed
        /// longer ago than that. Returns the number of periods removed.
        /// </summary>
        internal static async Task<int> AnonymizeExpiredAsync(
            ApplicationDbContext db,
            IAnonymizationService anonymizer,
            ILogger logger,
            TimeSpan retention,
            DateTime now,
            CancellationToken ct = default)
        {
            var cutoff = now - retention;

            // A user who owns the device again, or gave it up less than the limit ago, keeps every period on it. The
            // period itself is one of those checked, so an open or recent period never qualifies.
            var sensorPeriodIds = await DueSensorPeriods(db, cutoff).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
            var switchPeriodIds = await DueSwitchPeriods(db, cutoff).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);

            var removed = 0;
            foreach (var periodId in sensorPeriodIds)
            {
                if (await AnonymizeIfStillDueAsync(db, logger, "sensor", periodId,
                        async () =>
                        {
                            var parentName = await db.SensorOwnershipPeriods.Where(p => p.Id == periodId)
                                .Select(p => p.Sensor!.ParentName).FirstOrDefaultAsync(ct);
                            await DeviceRowLocks.LockGatewayAsync(db, parentName, ct);
                        },
                        () => DueSensorPeriods(db, cutoff).AnyAsync(p => p.Id == periodId, ct),
                        () => anonymizer.AnonymizeSensorPeriodAsync(periodId, ct), ct))
                    removed++;
            }

            foreach (var periodId in switchPeriodIds)
            {
                if (await AnonymizeIfStillDueAsync(db, logger, "switch", periodId,
                        async () =>
                        {
                            var switchId = await db.SwitchOwnershipPeriods.Where(p => p.Id == periodId).Select(p => (int?)p.SwitchId).FirstOrDefaultAsync(ct);
                            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Switches\" WHERE \"Id\" = {switchId} FOR NO KEY UPDATE", ct);
                        },
                        () => DueSwitchPeriods(db, cutoff).AnyAsync(p => p.Id == periodId, ct),
                        () => anonymizer.AnonymizeSwitchPeriodAsync(periodId, ct), ct))
                    removed++;
            }

            try
            {
                db.SensorOwnershipPeriods.RemoveRange(
                    await db.SensorOwnershipPeriods.Where(p => p.FromShare && p.EndedAt != null && p.EndedAt < cutoff).ToListAsync(ct));
                db.SwitchOwnershipPeriods.RemoveRange(
                    await db.SwitchOwnershipPeriods.Where(p => p.FromShare && p.EndedAt != null && p.EndedAt < cutoff).ToListAsync(ct));
                removed += await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                logger.LogError(ex, "Deleting expired share periods failed");
            }

            return removed;
        }

        /// <summary>
        /// Locks the device rows, checks the keep rule again and anonymizes the period in one transaction. A claim locks
        /// the same rows before it adds its period, so it either waits for this or is seen by the check. A failure
        /// leaves nothing half moved. One failing period does not stop the run.
        /// </summary>
        private static async Task<bool> AnonymizeIfStillDueAsync(ApplicationDbContext db, ILogger logger, string kind, int periodId,
            Func<Task> lockDevice, Func<Task<bool>> stillDue, Func<Task<int>> anonymize, CancellationToken ct)
        {
            try
            {
                await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
                if (transaction != null)
                    await lockDevice();
                if (!await stillDue())
                    return false;
                await anonymize();
                if (transaction != null)
                    await transaction.CommitAsync(ct);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The transaction is rolled back, so the tracker drops what it held of it.
                db.ChangeTracker.Clear();
                logger.LogError(ex, "Anonymizing {Kind} ownership period {PeriodId} failed", kind, periodId);
                return false;
            }
        }
    }
}
