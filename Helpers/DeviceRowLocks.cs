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
    }
}
