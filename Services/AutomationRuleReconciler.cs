using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;

namespace garge_api.Services
{
    /// <summary>
    /// Brings Garge Security in line after a change to who can edit some sensors. Such a change can make a rule
    /// able or unable to run, both a rule that reads one of those sensors and a rule that switches a socket one
    /// of their devices discovered.
    /// </summary>
    public interface IAutomationRuleReconciler
    {
        /// <summary>
        /// Reconciles Garge Security on every sensor such a rule reads. It runs after the change is saved, so it
        /// never throws, cancellation included, and the caller's response and any handler after it are never lost
        /// to it. A failure or a cancelled request is logged. The periodic reconcile catches up only for armed
        /// sensors, those on short sleep, so a sensor not armed is reconciled again at its next access change.
        /// </summary>
        Task ReconcileRulesTouchingAsync(IReadOnlyCollection<int> sensorIds, CancellationToken ct = default);
    }

    public sealed class AutomationRuleReconciler(
        ApplicationDbContext db,
        IServiceScopeFactory scopes,
        ILogger<AutomationRuleReconciler> logger) : IAutomationRuleReconciler
    {
        public async Task ReconcileRulesTouchingAsync(IReadOnlyCollection<int> sensorIds, CancellationToken ct = default)
        {
            try
            {
                if (sensorIds.Count == 0) return;

                var parentNames = db.Sensors.Where(s => sensorIds.Contains(s.Id)).Select(s => s.ParentName);
                var socketIds = db.DiscoveredDevices
                    .Where(dd => parentNames.Contains(dd.DiscoveredBy))
                    .Join(db.Switches, dd => dd.Target, sw => sw.Name, (dd, sw) => sw.Id);
                var ruleSensorIds = await db.AutomationRules
                    .Where(r => sensorIds.Contains(r.SensorId) || socketIds.Contains(r.TargetId))
                    .Select(r => r.SensorId)
                    .Distinct()
                    .ToListAsync(ct);

                foreach (var sensorId in ruleSensorIds)
                {
                    try
                    {
                        // A scope of its own, so changes a failed reconcile left tracked are never saved by the next.
                        using var scope = scopes.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<ISecurityModeService>().ReconcileSensorAsync(sensorId, ct);
                    }
                    catch (OperationCanceledException ex)
                    {
                        logger.LogWarning(ex, "Garge Security reconcile cancelled for sensor {SensorId}", sensorId);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Garge Security reconcile failed for sensor {SensorId}", sensorId);
                    }
                }
            }
            catch (OperationCanceledException ex)
            {
                logger.LogWarning(ex, "Garge Security reconcile after an access change was cancelled");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Garge Security reconcile after an access change failed");
            }
        }
    }

    /// <summary>
    /// Records the deleted account's sensors while the deletion erases its rows, then reconciles the rules
    /// touching them once the deletion commits.
    /// </summary>
    public sealed class AccountRuleReconcile(ApplicationDbContext db, IAutomationRuleReconciler rules)
        : IAccountDataEraser<User>, IAccountDeletedHandler<User>
    {
        private List<int> _sensorIds = [];

        public async Task EraseAsync(User user, CancellationToken cancellationToken)
            => _sensorIds = await db.UserSensors
                .Where(us => us.UserId == user.Id)
                .Select(us => us.SensorId)
                .ToListAsync(cancellationToken);

        public Task OnDeletedAsync(User user, CancellationToken cancellationToken)
            => rules.ReconcileRulesTouchingAsync(_sensorIds, cancellationToken);
    }
}
