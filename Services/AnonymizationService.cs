using System.Globalization;
using garge_api.Constants;
using garge_api.Models;
using garge_api.Models.Anonymized;
using garge_api.Models.Sensor;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Services
{
    /// <summary>
    /// Moves a device's telemetry for one ownership stint into the anonymized ML store and deletes the
    /// personal originals. Used by the retention cap, GDPR erasure, and account deletion. The new
    /// <see cref="AnonymizedSeries"/> has no stored link back to the device or user, so the data leaves
    /// GDPR scope and a future re-claim of the same physical device cannot rejoin it.
    /// </summary>
    public interface IAnonymizationService
    {
        /// <summary>Anonymize the telemetry exclusive to a sensor ownership period, then delete the period. Returns readings moved.</summary>
        Task<int> AnonymizeSensorPeriodAsync(int periodId, CancellationToken ct = default);

        /// <summary>Anonymize the telemetry exclusive to a switch ownership period, then delete the period. Returns readings moved.</summary>
        Task<int> AnonymizeSwitchPeriodAsync(int periodId, CancellationToken ct = default);

        /// <summary>
        /// Anonymize a switch's telemetry inside [start, end) that no one who still owns it can read: not covered by
        /// an ownership period of the switch, nor by one of a sensor whose device found it. Share periods do not
        /// count. Used when the purge removes the last owner of the sensor a socket was reached through.
        /// </summary>
        Task<int> AnonymizeSwitchWindowAsync(int switchId, DateTime start, DateTime end, CancellationToken ct = default);
    }

    public class AnonymizationService : IAnonymizationService
    {
        private readonly ApplicationDbContext _db;
        private readonly ILogger<AnonymizationService> _logger;

        public AnonymizationService(ApplicationDbContext db, ILogger<AnonymizationService> logger)
        {
            _db = db;
            _logger = logger;
        }

        private static void ClearValuesFromErasedReadings(
            BatteryChargeEvent charge,
            DateTime erasedFrom,
            DateTime erasedTo,
            List<BatteryHealthMath.OwnershipPeriod> otherPeriods)
        {
            bool Erased(DateTime from, DateTime to) =>
                from < erasedTo && to >= erasedFrom && !BatteryHealthMath.InsideOnePeriod(otherPeriods, from, to);

            if (Erased(charge.EndedAt.AddHours(BatteryHealthMath.SettleHours), charge.EndedAt.AddHours(BatteryHealthMath.SettledEndHours)))
                charge.SettledVoltage = null;

            var day0 = charge.EndedAt.AddHours(BatteryHealthMath.SettledEndHours);
            if (Erased(day0.AddDays(BatteryHealthMath.SelfDischargeStartFromDay), day0.AddDays(BatteryHealthMath.SelfDischargeEndToDay)))
                charge.SelfDischargePctPerWeek = null;

            // A baseline can come from a reading of any age, so any charge after the period may hold one.
            if (charge.StartedAt >= erasedFrom)
                charge.RestingAtTime = null;
        }

        public async Task<int> AnonymizeSensorPeriodAsync(int periodId, CancellationToken ct = default)
        {
            var period = await _db.SensorOwnershipPeriods.FirstOrDefaultAsync(p => p.Id == periodId, ct);
            if (period == null) return 0;

            var sensorId = period.SensorId;
            var start = period.StartedAt;
            var end = period.EndedAt ?? DateTime.UtcNow;

            // Telemetry exclusive to this period: inside [start, end) and not covered by any OTHER
            // ownership period of someone who owned the sensor (an open period covers through the present).
            // Co-owned ranges stay put. A share period never protects readings, as its access came from an owner.
            var exclusive = await _db.SensorData
                .Where(sd => sd.SensorId == sensorId && sd.Timestamp >= start && sd.Timestamp < end
                    && !_db.SensorOwnershipPeriods.Any(q => q.Id != period.Id && q.SensorId == sensorId && !q.FromShare
                        && sd.Timestamp >= q.StartedAt && (q.EndedAt == null || sd.Timestamp < q.EndedAt)))
                .OrderBy(sd => sd.Timestamp)
                .ToListAsync(ct);

            var moved = 0;
            if (exclusive.Count > 0)
            {
                var sensor = await _db.Sensors.FirstOrDefaultAsync(s => s.Id == sensorId, ct);
                var series = new AnonymizedSeries
                {
                    SourceType = sensor?.Type ?? "unknown",
                    AnonymizedAt = DateTime.UtcNow
                };
                _db.AnonymizedSeries.Add(series);
                await _db.SaveChangesAsync(ct); // assigns series.Id

                foreach (var sd in exclusive)
                {
                    if (!TryParseValue(sd.Value, out var value)) continue;
                    _db.AnonymizedReadings.Add(new AnonymizedReading { SeriesId = series.Id, Value = value, Timestamp = sd.Timestamp });
                    moved++;
                }
                _db.SensorData.RemoveRange(exclusive);
            }

            // Derived battery data in the exclusive range is regenerable from raw voltage — drop it.
            var batteryHealth = await _db.BatteryHealthData
                .Where(b => b.SensorId == sensorId && b.Timestamp >= start && b.Timestamp < end
                    && !_db.SensorOwnershipPeriods.Any(q => q.Id != period.Id && q.SensorId == sensorId && !q.FromShare
                        && b.Timestamp >= q.StartedAt && (q.EndedAt == null || b.Timestamp < q.EndedAt)))
                .ToListAsync(ct);
            _db.BatteryHealthData.RemoveRange(batteryHealth);

            // Rows just after the period hold values worked out from the readings moved above.
            var derivedEnd = end.AddDays(BatteryHealthMath.RestingWindowDays);
            var derivedRows = await _db.BatteryHealthData
                .Where(b => b.SensorId == sensorId && b.Timestamp >= end && b.Timestamp < derivedEnd
                    && !_db.SensorOwnershipPeriods.Any(q => q.Id != period.Id && q.SensorId == sensorId && !q.FromShare
                        && b.Timestamp >= q.StartedAt && (q.EndedAt == null || b.Timestamp < q.EndedAt)))
                .ToListAsync(ct);
            foreach (var row in derivedRows)
            {
                row.RestingMedian = null;
                row.VoltageMin24h = null;
            }

            // A charge that overlaps the period holds its readings, unless another period covers the
            // whole charge. A later analyzer run or admin rebuild can find a new charge in what is left.
            var chargeEvents = await _db.BatteryChargeEvents
                .Where(e => e.SensorId == sensorId && e.StartedAt < end && e.EndedAt >= start
                    && !_db.SensorOwnershipPeriods.Any(q => q.Id != period.Id && q.SensorId == sensorId && !q.FromShare
                        && e.StartedAt >= q.StartedAt && (q.EndedAt == null || e.EndedAt < q.EndedAt)))
                .ToListAsync(ct);
            _db.BatteryChargeEvents.RemoveRange(chargeEvents);

            // A kept charge can hold values measured from the readings moved above.
            var otherPeriods = await _db.SensorOwnershipPeriods
                .Where(q => q.Id != period.Id && q.SensorId == sensorId && !q.FromShare)
                .Select(q => new BatteryHealthMath.OwnershipPeriod(q.StartedAt, q.EndedAt))
                .ToListAsync(ct);
            var keptCharges = await _db.BatteryChargeEvents.Where(e => e.SensorId == sensorId).ToListAsync(ct);
            foreach (var charge in keptCharges.Except(chargeEvents))
                ClearValuesFromErasedReadings(charge, start, end, otherPeriods);

            _db.SensorOwnershipPeriods.Remove(period);
            await _db.SaveChangesAsync(ct);

            _logger.LogInformation("Anonymized sensor period {PeriodId} (sensor {SensorId}): moved {Moved} readings", periodId, sensorId, moved);
            return moved;
        }

        public async Task<int> AnonymizeSwitchPeriodAsync(int periodId, CancellationToken ct = default)
        {
            var period = await _db.SwitchOwnershipPeriods.FirstOrDefaultAsync(p => p.Id == periodId, ct);
            if (period == null) return 0;

            var switchId = period.SwitchId;
            var start = period.StartedAt;
            var end = period.EndedAt ?? DateTime.UtcNow;

            var exclusive = _db.SwitchData
                .Where(sd => sd.SwitchId == switchId && sd.Timestamp >= start && sd.Timestamp < end
                    && !_db.SwitchOwnershipPeriods.Any(q => q.Id != period.Id && q.SwitchId == switchId && !q.FromShare
                        && sd.Timestamp >= q.StartedAt && (q.EndedAt == null || sd.Timestamp < q.EndedAt)));
            var switchType = await _db.Switches.Where(s => s.Id == switchId).Select(s => s.Type).FirstOrDefaultAsync(ct);
            var moved = await MoveSwitchReadingsAsync(exclusive, switchType ?? SwitchTypes.Socket, ct);

            _db.SwitchOwnershipPeriods.Remove(period);
            await _db.SaveChangesAsync(ct);

            _logger.LogInformation("Anonymized switch period {PeriodId} (switch {SwitchId}): moved {Moved} readings", periodId, switchId, moved);
            return moved;
        }

        public async Task<int> AnonymizeSwitchWindowAsync(int switchId, DateTime start, DateTime end, CancellationToken ct = default)
        {
            var switchEntity = await _db.Switches.FirstOrDefaultAsync(s => s.Id == switchId, ct);
            if (switchEntity == null) return 0;

            var foundBy = _db.DiscoveredDevices.Where(dd => dd.Target == switchEntity.Name).Select(dd => dd.DiscoveredBy);
            var readings = _db.SwitchData
                .Where(sd => sd.SwitchId == switchId && sd.Timestamp >= start && sd.Timestamp < end
                    && !_db.SwitchOwnershipPeriods.Any(q => q.SwitchId == switchId && !q.FromShare
                        && sd.Timestamp >= q.StartedAt && (q.EndedAt == null || sd.Timestamp < q.EndedAt))
                    && !_db.SensorOwnershipPeriods.Any(q => !q.FromShare
                        && _db.Sensors.Any(s => s.Id == q.SensorId && foundBy.Contains(s.ParentName))
                        && sd.Timestamp >= q.StartedAt && (q.EndedAt == null || sd.Timestamp < q.EndedAt)));
            var moved = await MoveSwitchReadingsAsync(readings, switchEntity.Type, ct);

            _logger.LogInformation("Anonymized switch {SwitchId} window: moved {Moved} readings", switchId, moved);
            return moved;
        }

        internal const int SwitchReadingsPerChunk = 5000;

        /// <summary>
        /// Moves the switch readings the query matches into one anonymized series, a chunk at a time in
        /// (Timestamp, Id) order, and saves after each chunk. Each chunk starts after the last row of the one before,
        /// so the query never reads from the start again. The series is saved with the first chunk.
        /// Returns the number of readings moved.
        /// </summary>
        private async Task<int> MoveSwitchReadingsAsync(IQueryable<Models.Switch.SwitchData> readings, string sourceType, CancellationToken ct)
        {
            AnonymizedSeries? series = null;
            var moved = 0;
            DateTime? lastTimestamp = null;
            var lastId = 0;
            while (true)
            {
                var page = lastTimestamp is { } after
                    ? readings.Where(sd => sd.Timestamp > after || (sd.Timestamp == after && sd.Id > lastId))
                    : readings;
                var chunk = await page.OrderBy(sd => sd.Timestamp).ThenBy(sd => sd.Id).Take(SwitchReadingsPerChunk).ToListAsync(ct);
                if (chunk.Count == 0) return moved;

                if (series == null)
                {
                    series = new AnonymizedSeries { SourceType = sourceType, AnonymizedAt = DateTime.UtcNow };
                    _db.AnonymizedSeries.Add(series);
                }

                foreach (var sd in chunk)
                {
                    if (!TryParseValue(sd.Value, out var value)) continue;
                    _db.AnonymizedReadings.Add(new AnonymizedReading { Series = series, Value = value, Timestamp = sd.Timestamp });
                    moved++;
                }
                _db.SwitchData.RemoveRange(chunk);
                await _db.SaveChangesAsync(ct);
                lastTimestamp = chunk[^1].Timestamp;
                lastId = chunk[^1].Id;
            }
        }

        /// <summary>Numeric for every source: parses sensor numbers; maps switch on/true → 1, off/false → 0.</summary>
        internal static bool TryParseValue(string? raw, out double value)
        {
            if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out value)) return true;
            switch (raw?.Trim().ToLowerInvariant())
            {
                case "on":
                case "true":
                    value = 1; return true;
                case "off":
                case "false":
                    value = 0; return true;
            }
            value = 0;
            return false;
        }
    }
}
