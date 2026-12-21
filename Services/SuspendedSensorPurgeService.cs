using garge_api.Helpers;
using garge_api.Models;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Services
{
    /// <summary>
    /// Enforces the retention cap on suspended sensors of users who have opted out of long-term
    /// retention. By default Garge keeps a claimed sensor's history for the lifetime of the claim
    /// (legitimate interest, disclosed in the privacy policy) so a returning seasonal subscriber keeps
    /// their year-over-year data. A user can object (GDPR Art. 21) via the data-retention opt-out; once
    /// such a user has no subscription coverage, a sensor they have kept suspended for more than
    /// 6 months is force-unclaimed and its telemetry is moved into the anonymized ML store (or deleted
    /// if nothing is exclusive). Paying users are never purged here.
    /// </summary>
    public class SuspendedSensorPurgeService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        public static readonly TimeSpan Retention = TimeSpan.FromDays(180); // 6 months

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SuspendedSensorPurgeService> _logger;

        public SuspendedSensorPurgeService(IServiceScopeFactory scopeFactory, ILogger<SuspendedSensorPurgeService> logger)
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
                    var ownership = scope.ServiceProvider.GetRequiredService<IDeviceOwnershipService>();
                    var capacity = scope.ServiceProvider.GetRequiredService<ISubscriptionCapacityService>();
                    var rules = scope.ServiceProvider.GetRequiredService<IAutomationRuleReconciler>();
                    var security = scope.ServiceProvider.GetRequiredService<ISecurityModeService>();
                    var purged = await PurgeExpiredAsync(db, anonymizer, ownership, capacity, rules, security, _logger, Retention, stoppingToken);
                    if (purged > 0)
                        _logger.LogInformation("Purged {Count} sensors suspended beyond the {Days}-day cap", purged, Retention.TotalDays);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Suspended-sensor purge failed");
                }

                try { await Task.Delay(Interval, stoppingToken); }
                catch (TaskCanceledException) { break; }
            }
        }

        /// <summary>
        /// For every owned sensor suspended longer than <paramref name="retention"/> whose owner has
        /// opted out of retention AND no longer has subscription coverage: anonymize the owner's
        /// exclusive telemetry and force-unclaim the sensor (removing their ownership and personal rows
        /// for it). Sensors of users who have not opted out, or who still have an active/grace
        /// subscription, are left untouched. Returns the number of sensors purged.
        /// </summary>
        internal static async Task<int> PurgeExpiredAsync(
            ApplicationDbContext db,
            IAnonymizationService anonymizer,
            IDeviceOwnershipService ownership,
            ISubscriptionCapacityService capacity,
            IAutomationRuleReconciler rules,
            ISecurityModeService security,
            ILogger logger,
            TimeSpan retention,
            CancellationToken ct = default)
        {
            var cutoff = DateTime.UtcNow - retention;
            // Only users who have actively objected to retention (Art. 21 opt-out) are in scope; the
            // default is to keep history for the lifetime of the claim under legitimate interest.
            var expired = await db.UserSensors
                .Where(us => us.IsOwner && us.SuspendedAt != null && us.SuspendedAt < cutoff
                          && db.Users.Any(u => u.Id == us.UserId && u.DataRetentionOptOutAt != null))
                .Select(us => new { us.UserId, us.SensorId })
                .ToListAsync(ct);

            var coverageCache = new Dictionary<string, bool>();
            var purged = 0;
            foreach (var item in expired)
            {
                // A paying user (active or paid-period grace), or one with a subscription-bypass role
                // (complimentary, service account, admin), keeps their data even if opted out — the
                // opt-out only takes effect once there is no coverage left to honour.
                if (!coverageCache.TryGetValue(item.UserId, out var hasCoverage))
                {
                    hasCoverage = await capacity.HasSubscriptionBypassAsync(item.UserId, ct)
                        || await capacity.GetCapacityAsync(item.UserId, ct) > 0;
                    coverageCache[item.UserId] = hasCoverage;
                }
                if (hasCoverage)
                    continue;

                try
                {
                    if (await PurgeOneAsync(db, anonymizer, ownership, rules, security, item.UserId, item.SensorId, cutoff, ct))
                        purged++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One failing sensor must not stop the rest of the run. Its unsaved changes are dropped.
                    db.ChangeTracker.Clear();
                    logger.LogError(ex, "Purge of suspended sensor {SensorId} failed", item.SensorId);
                }
            }

            return purged;
        }

        /// <summary>
        /// Purges one sensor. The anonymization and the removal run in one transaction that first locks the gateway's
        /// rows, as a claim does, and checks again that the sensor is still due. Returns false when it no longer is.
        /// </summary>
        private static async Task<bool> PurgeOneAsync(ApplicationDbContext db, IAnonymizationService anonymizer,
            IDeviceOwnershipService ownership, IAutomationRuleReconciler rules, ISecurityModeService security,
            string userId, int sensorId, DateTime cutoff, CancellationToken ct)
        {
            var parentName = await db.Sensors.Where(s => s.Id == sensorId).Select(s => s.ParentName).FirstOrDefaultAsync(ct);
            var windowEnd = DateTime.UtcNow;
            List<(int Id, DateTime StartedAt, DateTime? EndedAt)> periods;
            await using (var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null)
            {
                await DeviceRowLocks.LockGatewayAsync(db, parentName, ct);
                // The owner may have resumed the sensor or opted back in since the list was read.
                var stillDue = await db.UserSensors.AnyAsync(us => us.UserId == userId && us.SensorId == sensorId && us.IsOwner
                    && us.SuspendedAt != null && us.SuspendedAt < cutoff
                    && db.Users.Any(u => u.Id == userId && u.DataRetentionOptOutAt != null), ct);
                if (!stillDue)
                    return false;

                // Move this owner's exclusive telemetry to the ML store and delete its period(s). Share periods do not
                // keep readings back, so the readings people saw through a share go too.
                periods = (await db.SensorOwnershipPeriods
                    .Where(p => p.UserId == userId && p.SensorId == sensorId && !p.FromShare)
                    .Select(p => new { p.Id, p.StartedAt, p.EndedAt })
                    .ToListAsync(ct))
                    .Select(p => (p.Id, p.StartedAt, p.EndedAt)).ToList();
                foreach (var period in periods)
                    await anonymizer.AnonymizeSensorPeriodAsync(period.Id, ct);

                // Force-unclaim: remove ownership and the owner's personal rows for this sensor. As in an owner's
                // unclaim, the people it is shared with lose it too, with their personal rows.
                await SensorRemoval.RemoveMemberAsync(db, sensorId, userId, ct);
                var viewerIds = await db.UserSensors
                    .Where(us => us.SensorId == sensorId && !us.IsOwner)
                    .Select(us => us.UserId)
                    .ToListAsync(ct);
                foreach (var viewerId in viewerIds)
                    await SensorRemoval.RemoveMemberAsync(db, sensorId, viewerId, ct);
                // Access through a share came from the owner, so no share period of the sensor may later reopen a view
                // of the purged window. Periods of anyone who owned it stay.
                db.SensorOwnershipPeriods.RemoveRange(db.SensorOwnershipPeriods.Where(p => p.SensorId == sensorId && p.FromShare));
                await db.SaveChangesAsync(ct);
                if (transaction != null)
                    await transaction.CommitAsync(ct);
            }

            try
            {
                // Shares of a socket left with no owner are revoked, and the device gets its settings again.
                var orphanedSockets = await SensorRemoval.FinishRemovalAsync(db, ownership, security, parentName, ownerRemoved: true, ct);

                // A socket left with no owner was reached through this owner's sensor, so its share periods go and
                // its readings from the owner's time are anonymized as well.
                foreach (var switchId in orphanedSockets)
                {
                    db.SwitchOwnershipPeriods.RemoveRange(db.SwitchOwnershipPeriods.Where(p => p.SwitchId == switchId && p.FromShare));
                    await db.SaveChangesAsync(ct);
                    foreach (var period in periods)
                        await anonymizer.AnonymizeSwitchWindowAsync(switchId, period.StartedAt, period.EndedAt ?? windowEnd, ct);
                }
            }
            finally
            {
                // The removal is saved, so the cache and the rules follow it even when finishing failed.
                ownership.InvalidateSensor(sensorId);
                // The owner no longer edits this sensor, so rules that relied on that stop running.
                await rules.ReconcileRulesTouchingAsync([sensorId], ct);
            }
            return true;
        }
    }
}
