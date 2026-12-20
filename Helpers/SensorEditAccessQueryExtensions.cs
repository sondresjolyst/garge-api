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

        /// <summary>Every user and switch pair where the user can edit a sensor whose device discovered the switch.</summary>
        public static IQueryable<SwitchEditor> SwitchEditors(this ApplicationDbContext db)
            => from us in db.UserSensors.WhereCanEdit()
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
        /// Rules that can run: one user can edit both the rule's sensor and its target. A rule outside
        /// this set must never act.
        /// </summary>
        public static IQueryable<AutomationRule> WhereRunnable(this IQueryable<AutomationRule> rules, ApplicationDbContext db)
        {
            var editors = db.UserSensors.WhereCanEdit();
            var switchEditors = db.SwitchEditors();
            return rules.Where(r => editors.Any(e => e.SensorId == r.SensorId
                && switchEditors.Any(t => t.UserId == e.UserId && t.SwitchId == r.TargetId)));
        }
    }
}
