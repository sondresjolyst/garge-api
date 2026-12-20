using garge_api.Models;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Helpers
{
    /// <summary>
    /// The steps that take a user off a sensor, shared by an unclaim, a revoked share and the purge of a sensor
    /// suspended beyond its retention.
    /// </summary>
    public static class SensorRemoval
    {
        /// <summary>
        /// Removes one user's membership and personal rows for a sensor: the UserSensor row, any open ownership
        /// period (closed now), and their custom name, voltage thresholds, Garge Security setting, activities,
        /// photos and offline notifications. Does not save changes or invalidate the cache.
        /// </summary>
        public static async Task RemoveMemberAsync(ApplicationDbContext db, int sensorId, string userId, CancellationToken ct = default)
        {
            db.UserSensors.RemoveRange(db.UserSensors.Where(us => us.UserId == userId && us.SensorId == sensorId));

            var openPeriods = await db.SensorOwnershipPeriods
                .Where(p => p.UserId == userId && p.SensorId == sensorId && p.EndedAt == null)
                .ToListAsync(ct);
            foreach (var period in openPeriods)
                period.EndedAt = DateTime.UtcNow;

            db.UserSensorCustomNames.RemoveRange(db.UserSensorCustomNames.Where(x => x.UserId == userId && x.SensorId == sensorId));
            db.UserSensorVoltageThresholds.RemoveRange(db.UserSensorVoltageThresholds.Where(x => x.UserId == userId && x.SensorId == sensorId));
            db.UserSensorSecurities.RemoveRange(db.UserSensorSecurities.Where(x => x.UserId == userId && x.SensorId == sensorId));
            db.SensorActivities.RemoveRange(db.SensorActivities.Where(a => a.UserId == userId && a.SensorId == sensorId));
            db.SensorPhotos.RemoveRange(db.SensorPhotos.Where(p => p.UserId == userId && p.SensorId == sensorId));
            db.SensorOfflineNotifications.RemoveRange(db.SensorOfflineNotifications.Where(n => n.UserId == userId && n.SensorId == sensorId));
        }

        /// <summary>
        /// Runs after the removal is saved. When an owner was removed, revokes the shares of any socket the sensor's
        /// device found that has no owner left, and saves. Then sends the device its Garge Security settings again.
        /// Returns the ids of the sockets left with no owner.
        /// </summary>
        public static async Task<IReadOnlyCollection<int>> FinishRemovalAsync(ApplicationDbContext db, IDeviceOwnershipService ownership,
            ISecurityModeService security, string? parentName, bool ownerRemoved, CancellationToken ct = default)
        {
            IReadOnlyCollection<int> orphaned = [];
            if (ownerRemoved)
            {
                orphaned = await RevokeOrphanedSwitchSharesAsync(db, ownership, parentName, ct);
                await db.SaveChangesAsync(ct);
            }

            if (!string.IsNullOrEmpty(parentName))
                await security.RecomputeDeviceAsync(parentName, ct);
            return orphaned;
        }

        /// <summary>
        /// After an owned sensor is removed, revokes shares on any socket its gateway discovered that
        /// now has no remaining owner (no direct owner row and no other owned sensor under the gateway).
        /// This keeps socket-share lifetime tied to ownership without tracking who created each share.
        /// </summary>
        private static async Task<IReadOnlyCollection<int>> RevokeOrphanedSwitchSharesAsync(ApplicationDbContext db, IDeviceOwnershipService ownership,
            string? parentName, CancellationToken ct)
        {
            var orphaned = new List<int>();
            if (string.IsNullOrEmpty(parentName)) return orphaned;

            var socketNames = await db.DiscoveredDevices
                .Where(dd => dd.DiscoveredBy == parentName)
                .Select(dd => dd.Target)
                .Distinct()
                .ToListAsync(ct);
            if (socketNames.Count == 0) return orphaned;

            var switches = await db.Switches.Where(s => socketNames.Contains(s.Name)).ToListAsync(ct);
            foreach (var sw in switches)
            {
                var hasDirectOwner = await db.UserSwitches.AnyAsync(us => us.SwitchId == sw.Id && us.IsOwner, ct);
                var hasIndirectOwner = await db.DiscoveredDevices
                    .Where(dd => dd.Target == sw.Name)
                    .Join(db.Sensors, dd => dd.DiscoveredBy, s => s.ParentName, (dd, s) => s.Id)
                    .Join(db.UserSensors.Where(us => us.IsOwner), sid => sid, us => us.SensorId, (sid, us) => us.UserId)
                    .AnyAsync(ct);
                if (hasDirectOwner || hasIndirectOwner) continue; // Still owned, so its shares stay.
                orphaned.Add(sw.Id);

                var viewers = await db.UserSwitches
                    .Where(us => us.SwitchId == sw.Id && !us.IsOwner)
                    .ToListAsync(ct);
                if (viewers.Count == 0) continue;

                foreach (var viewer in viewers)
                {
                    db.UserSwitches.Remove(viewer);
                    var periods = await db.SwitchOwnershipPeriods
                        .Where(p => p.UserId == viewer.UserId && p.SwitchId == sw.Id && p.EndedAt == null)
                        .ToListAsync(ct);
                    foreach (var p in periods) p.EndedAt = DateTime.UtcNow;
                    db.UserSwitchCustomNames.RemoveRange(
                        db.UserSwitchCustomNames.Where(x => x.UserId == viewer.UserId && x.SwitchId == sw.Id));
                }
                ownership.InvalidateSwitch(sw.Id);
            }
            return orphaned;
        }
    }
}
