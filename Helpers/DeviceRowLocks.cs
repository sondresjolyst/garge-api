using garge_api.Models;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Helpers
{
    /// <summary>
    /// Row locks that serialize claims with the anonymization of a removed device's history. Everything locks sensors
    /// before switches and each in id order, so two transactions never wait on each other in a cycle. FOR NO KEY UPDATE
    /// does not block new readings, whose foreign key only takes a key share lock. The locks last until the
    /// transaction ends and do nothing outside one or on the in-memory test provider.
    /// </summary>
    public static class DeviceRowLocks
    {
        /// <summary>Locks every sensor on the gateway, then every switch the gateway has discovered.</summary>
        public static async Task LockGatewayAsync(ApplicationDbContext db, string? parentName, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(parentName) || !db.Database.IsRelational()) return;
            await db.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM \"Sensors\" WHERE \"ParentName\" = {parentName} ORDER BY \"Id\" FOR NO KEY UPDATE", ct);
            await db.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM \"Switches\" WHERE \"Name\" IN (SELECT \"Target\" FROM \"DiscoveredDevices\" WHERE \"DiscoveredBy\" = {parentName}) ORDER BY \"Id\" FOR NO KEY UPDATE", ct);
        }

        /// <summary>
        /// Locks every sensor on the gateways, then every switch they have discovered together with the given switches.
        /// One call keeps the order across several gateways, which locking them one at a time would not.
        /// </summary>
        public static async Task LockDevicesAsync(ApplicationDbContext db, IReadOnlyCollection<string> parentNames,
            IReadOnlyCollection<int> switchIds, CancellationToken ct = default)
        {
            // A sensor without a gateway has an empty ParentName, which would match every other such sensor.
            var names = parentNames.Where(n => !string.IsNullOrEmpty(n)).Distinct().ToArray();
            if ((names.Length == 0 && switchIds.Count == 0) || !db.Database.IsRelational()) return;
            var ids = switchIds.ToArray();
            await db.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM \"Sensors\" WHERE \"ParentName\" = ANY({names}) ORDER BY \"Id\" FOR NO KEY UPDATE", ct);
            await db.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM \"Switches\" WHERE \"Id\" = ANY({ids}) OR \"Name\" IN (SELECT \"Target\" FROM \"DiscoveredDevices\" WHERE \"DiscoveredBy\" = ANY({names})) ORDER BY \"Id\" FOR NO KEY UPDATE", ct);
        }
    }
}
