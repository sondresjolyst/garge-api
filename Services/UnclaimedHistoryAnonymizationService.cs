using garge_api.Models;
using Microsoft.EntityFrameworkCore;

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

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<UnclaimedHistoryAnonymizationService> _logger;

        public UnclaimedHistoryAnonymizationService(IServiceScopeFactory scopeFactory, ILogger<UnclaimedHistoryAnonymizationService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var anonymizer = scope.ServiceProvider.GetRequiredService<IAnonymizationService>();
                    var removed = await AnonymizeExpiredAsync(db, anonymizer, _logger, SuspendedSensorPurgeService.Retention, stoppingToken);
                    if (removed > 0)
                        _logger.LogInformation("Removed {Count} ownership periods closed for more than {Days} days", removed, SuspendedSensorPurgeService.Retention.TotalDays);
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
        /// Anonymizes every owner period of a sensor or switch whose user has had no open or recently closed owner
        /// period on that device for longer than <paramref name="retention"/>, and deletes share periods closed
        /// longer ago than that. Returns the number of periods removed.
        /// </summary>
        internal static async Task<int> AnonymizeExpiredAsync(
            ApplicationDbContext db,
            IAnonymizationService anonymizer,
            ILogger logger,
            TimeSpan retention,
            CancellationToken ct = default)
        {
            var cutoff = DateTime.UtcNow - retention;

            // A user who owns the device again, or gave it up less than the limit ago, keeps every period on it. The
            // period itself is one of those checked, so an open or recent period never qualifies.
            var sensorPeriodIds = await db.SensorOwnershipPeriods
                .Where(p => !p.FromShare
                    && !db.SensorOwnershipPeriods.Any(q => q.UserId == p.UserId && q.SensorId == p.SensorId && !q.FromShare
                        && (q.EndedAt == null || q.EndedAt >= cutoff)))
                .OrderBy(p => p.Id)
                .Select(p => p.Id)
                .ToListAsync(ct);

            var switchPeriodIds = await db.SwitchOwnershipPeriods
                .Where(p => !p.FromShare
                    && !db.SwitchOwnershipPeriods.Any(q => q.UserId == p.UserId && q.SwitchId == p.SwitchId && !q.FromShare
                        && (q.EndedAt == null || q.EndedAt >= cutoff)))
                .OrderBy(p => p.Id)
                .Select(p => p.Id)
                .ToListAsync(ct);

            var removed = 0;
            foreach (var periodId in sensorPeriodIds)
            {
                try
                {
                    await anonymizer.AnonymizeSensorPeriodAsync(periodId, ct);
                    removed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One failing period must not stop the rest of the run. Its unsaved changes are dropped.
                    db.ChangeTracker.Clear();
                    logger.LogError(ex, "Anonymizing sensor ownership period {PeriodId} failed", periodId);
                }
            }

            foreach (var periodId in switchPeriodIds)
            {
                try
                {
                    await anonymizer.AnonymizeSwitchPeriodAsync(periodId, ct);
                    removed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    db.ChangeTracker.Clear();
                    logger.LogError(ex, "Anonymizing switch ownership period {PeriodId} failed", periodId);
                }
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
    }
}
