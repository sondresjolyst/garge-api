using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using SensorEntity = garge_api.Models.Sensor.Sensor;
using SwitchEntity = garge_api.Models.Switch.Switch;

namespace garge_api.Helpers
{
    /// <summary>
    /// Decides whether a claim is the first claim of a device, which is the only one that sees the history from
    /// before it. On Postgres the flag is set with one conditional update, so of two claims at the same time only one
    /// is the first. The in-memory test provider has no bulk update, so there the tracked entity is used.
    /// <para>Every claim first locks the device row until its transaction ends. Anonymizing the history of a removed
    /// device takes the same lock (see <see cref="DeviceRowLocks"/>), so a claim waits for it or is seen by it.
    /// FOR NO KEY UPDATE does not block new readings, whose foreign key only takes a key share lock.</para>
    /// </summary>
    public static class FirstClaim
    {
        /// <summary>Marks the sensor claimed. True when no claim came before this one.</summary>
        public static async Task<bool> MarkSensorAsync(ApplicationDbContext db, SensorEntity sensor, CancellationToken ct = default)
        {
            var first = !sensor.HasBeenClaimed;
            if (db.Database.IsRelational())
            {
                await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Sensors\" WHERE \"Id\" = {sensor.Id} FOR NO KEY UPDATE", ct);
                first = await db.Sensors
                    .Where(s => s.Id == sensor.Id && !s.HasBeenClaimed)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.HasBeenClaimed, true), ct) == 1;
            }
            sensor.HasBeenClaimed = true;
            return first;
        }

        /// <summary>Marks the switch claimed. True when no claim came before this one.</summary>
        public static async Task<bool> MarkSwitchAsync(ApplicationDbContext db, SwitchEntity switchEntity, CancellationToken ct = default)
        {
            var first = !switchEntity.HasBeenClaimed;
            if (db.Database.IsRelational())
            {
                await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Switches\" WHERE \"Id\" = {switchEntity.Id} FOR NO KEY UPDATE", ct);
                first = await db.Switches
                    .Where(s => s.Id == switchEntity.Id && !s.HasBeenClaimed)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.HasBeenClaimed, true), ct) == 1;
            }
            switchEntity.HasBeenClaimed = true;
            return first;
        }
    }
}
