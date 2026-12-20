using garge_api.Models;
using garge_api.Models.Automation;
using garge_api.Models.Sensor;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Helpers
{
    /// <summary>
    /// The one definition of who may edit a sensor, and the automation rules that definition allows.
    /// All queries are plain LINQ over <see cref="IQueryable{T}"/>, so EF Core translates them to SQL.
    /// </summary>
    public static class SensorEditAccessQueryExtensions
    {
        /// <summary>A user who can edit a sensor whose device discovered the switch.</summary>
        public sealed class SwitchEditor
        {
            public required string UserId { get; init; }
            public int SwitchId { get; init; }
        }

        /// <summary>The rows that let their user edit the sensor: the owner's own row or an Edit share.</summary>
        public static IQueryable<UserSensor> WhereCanEdit(this IQueryable<UserSensor> rows)
            => rows.Where(us => us.IsOwner || us.Permission == SharePermission.Edit);

        /// <summary>
        /// The rows whose sensor is on for their user. An owner turns their sensor off, or it is turned off when
        /// their plan no longer covers it. A share counts only while an owner has the sensor on, so turning a
        /// sensor off also stops the people it is shared with.
        /// </summary>
        public static IQueryable<UserSensor> WhereSensorIsOn(this IQueryable<UserSensor> rows, ApplicationDbContext db)
            => rows.Where(us => us.SuspendedAt == null
                && db.UserSensors.Any(o => o.SensorId == us.SensorId && o.IsOwner && o.SuspendedAt == null));

        /// <summary>
        /// The sensors among <paramref name="sensorIds"/> that the user has a row for but that are not on for them,
        /// so their readings stay hidden from the user. Shares come back once an owner turns the sensor on.
        /// </summary>
        public static async Task<HashSet<int>> SensorsOffForUserAsync(
            this ApplicationDbContext db, string? userId, IReadOnlyCollection<int> sensorIds, CancellationToken ct = default)
        {
            var rows = db.UserSensors.Where(us => us.UserId == userId && sensorIds.Contains(us.SensorId));
            var withRow = await rows.Select(us => us.SensorId).ToListAsync(ct);
            var on = await rows.WhereSensorIsOn(db).Select(us => us.SensorId).ToListAsync(ct);
            return withRow.Except(on).ToHashSet();
        }

        /// <summary>Every user and switch pair where the user can edit a sensor whose device discovered the switch.</summary>
        public static IQueryable<SwitchEditor> SwitchEditors(this ApplicationDbContext db)
            => db.SwitchEditorsFrom(db.UserSensors.WhereCanEdit());

        /// <summary>Every user and switch pair where one of the given rows is on a sensor whose device discovered the switch.</summary>
        private static IQueryable<SwitchEditor> SwitchEditorsFrom(this ApplicationDbContext db, IQueryable<UserSensor> rows)
            => from us in rows
               join s in db.Sensors on us.SensorId equals s.Id
               join dd in db.DiscoveredDevices on s.ParentName equals dd.DiscoveredBy
               join sw in db.Switches on dd.Target equals sw.Name
               select new SwitchEditor { UserId = us.UserId, SwitchId = sw.Id };

        /// <summary>True when the user can edit the sensor.</summary>
        public static Task<bool> UserCanEditSensorAsync(this ApplicationDbContext db, string? userId, int sensorId, CancellationToken ct = default)
            => db.UserSensors.WhereCanEdit().AnyAsync(us => us.UserId == userId && us.SensorId == sensorId, ct);

        /// <summary>True when the user can edit a sensor whose device discovered the switch.</summary>
        public static Task<bool> UserCanEditSwitchAsync(this ApplicationDbContext db, string? userId, int switchId, CancellationToken ct = default)
            => db.SwitchEditors().AnyAsync(e => e.UserId == userId && e.SwitchId == switchId, ct);

        /// <summary>
        /// True when one user can edit both the sensor and the switch, which is what a rule needs to run.
        /// </summary>
        public static Task<bool> OneUserCanEditBothAsync(this ApplicationDbContext db, int sensorId, int switchId, CancellationToken ct = default)
        {
            var switchEditors = db.SwitchEditors();
            return db.UserSensors.WhereCanEdit().AnyAsync(e => e.SensorId == sensorId
                && switchEditors.Any(t => t.UserId == e.UserId && t.SwitchId == switchId), ct);
        }

        /// <summary>
        /// Rules the user can edit both ends of: the rule's sensor and a sensor whose device discovered its
        /// target. These are the rules the user may see, change or use.
        /// </summary>
        public static IQueryable<AutomationRule> WhereUserCanEditBothEnds(
            this IQueryable<AutomationRule> rules, ApplicationDbContext db, string? userId)
        {
            var editableRows = db.UserSensors.WhereCanEdit().Where(us => us.UserId == userId);
            var switchEditors = db.SwitchEditors().Where(t => t.UserId == userId);
            return rules.Where(r => editableRows.Any(us => us.SensorId == r.SensorId)
                && switchEditors.Any(t => t.SwitchId == r.TargetId));
        }

        /// <summary>
        /// Rules that can run: one user can edit both the rule's sensor and its target, and both sensors that
        /// give that access are on for that user. A rule outside this set must never act.
        /// </summary>
        public static IQueryable<AutomationRule> WhereRunnable(this IQueryable<AutomationRule> rules, ApplicationDbContext db)
        {
            var editors = db.UserSensors.WhereCanEdit().WhereSensorIsOn(db);
            var switchEditors = db.SwitchEditorsFrom(db.UserSensors.WhereCanEdit().WhereSensorIsOn(db));
            return rules.Where(r => editors.Any(e => e.SensorId == r.SensorId
                && switchEditors.Any(t => t.UserId == e.UserId && t.SwitchId == r.TargetId)));
        }

        /// <summary>
        /// Rules one user can edit both ends of, whether or not the sensors are on. A rule in this set that is not
        /// runnable stopped only because a sensor is turned off, not because someone lost access.
        /// </summary>
        public static IQueryable<AutomationRule> WhereRunnableOrPausedByATurnedOffSensor(this IQueryable<AutomationRule> rules, ApplicationDbContext db)
        {
            var editors = db.UserSensors.WhereCanEdit();
            var switchEditors = db.SwitchEditors();
            return rules.Where(r => editors.Any(e => e.SensorId == r.SensorId
                && switchEditors.Any(t => t.UserId == e.UserId && t.SwitchId == r.TargetId)));
        }
    }
}
