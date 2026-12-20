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
                    var purged = await PurgeExpiredAsync(db, anonymizer, ownership, capacity, rules, security, Retention, stoppingToken);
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

                // Sharee access derives from the owner, so the people it is shared with go first, their periods
                // included. Their periods would otherwise keep the owner's readings in the share window from being
                // anonymized. Other owners keep theirs.
                var viewerIds = await db.UserSensors
                    .Where(us => us.SensorId == item.SensorId && !us.IsOwner)
                    .Select(us => us.UserId)
                    .ToListAsync(ct);
                foreach (var viewerId in viewerIds)
                    await SensorRemoval.RemoveMemberAsync(db, item.SensorId, viewerId, ct);
                db.SensorOwnershipPeriods.RemoveRange(db.SensorOwnershipPeriods
                    .Where(p => p.SensorId == item.SensorId && viewerIds.Contains(p.UserId)));
                await db.SaveChangesAsync(ct);

                // Move this owner's exclusive telemetry to the ML store and delete its period(s).
                var periodIds = await db.SensorOwnershipPeriods
                    .Where(p => p.UserId == item.UserId && p.SensorId == item.SensorId)
                    .Select(p => p.Id)
                    .ToListAsync(ct);
                foreach (var periodId in periodIds)
                    await anonymizer.AnonymizeSensorPeriodAsync(periodId, ct);

                // Force-unclaim: remove ownership and the owner's personal rows for this sensor.
                await SensorRemoval.RemoveMemberAsync(db, item.SensorId, item.UserId, ct);
                await db.SaveChangesAsync(ct);

                // Shares of a socket left with no owner are revoked, and the device gets its settings again.
                var parentName = await db.Sensors.Where(s => s.Id == item.SensorId).Select(s => s.ParentName).FirstOrDefaultAsync(ct);
                await SensorRemoval.FinishRemovalAsync(db, ownership, security, parentName, ownerRemoved: true, ct);

                ownership.InvalidateSensor(item.SensorId);
                // The owner no longer edits this sensor, so rules that relied on that stop running.
                await rules.ReconcileRulesTouchingAsync([item.SensorId], ct);
                purged++;
            }

            return purged;
        }
    }
}
