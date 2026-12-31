using garge_api.Helpers;
using SjolystInnovation.AppKit.Hosting;
using garge_api.Hubs;
using garge_api.Models;
using garge_api.Models.Subscription;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.Consent;

namespace garge_api.Services
{
    /// <summary>
    /// Removes garge's own data for a deleted account inside the deletion transaction: telemetry moves
    /// to the anonymized ML store, user-owned rows go and subscriptions end.
    /// </summary>
    public sealed class AccountDataEraser(ApplicationDbContext db, IAnonymizationService anonymizer, IDeviceOwnershipService ownership)
        : IAccountDataEraser<User>
    {
        public async Task EraseAsync(User user, CancellationToken cancellationToken)
        {
            var userId = user.Id;
            // Telemetry first, while the ownership rows still say which readings were the user's.
            var sensorPeriodIds = await db.SensorOwnershipPeriods
                .Where(p => p.UserId == userId).Select(p => p.Id).ToListAsync();
            foreach (var periodId in sensorPeriodIds)
                await anonymizer.AnonymizeSensorPeriodAsync(periodId);

            var switchPeriodIds = await db.SwitchOwnershipPeriods
                .Where(p => p.UserId == userId).Select(p => p.Id).ToListAsync();
            foreach (var periodId in switchPeriodIds)
                await anonymizer.AnonymizeSwitchPeriodAsync(periodId);

            // Capture associated device ids before removing the rows so we
            // can invalidate the ownership cache once the changes commit.
            var sensorIds = await db.UserSensors.Where(us => us.UserId == userId).Select(us => us.SensorId).ToListAsync();
            var switchIds = await db.UserSwitches.Where(us => us.UserId == userId).Select(us => us.SwitchId).ToListAsync();

            db.UserSensorCustomNames.RemoveRange(db.UserSensorCustomNames.Where(x => x.UserId == userId));
            db.UserSensorVoltageThresholds.RemoveRange(db.UserSensorVoltageThresholds.Where(x => x.UserId == userId));
            db.UserSensorSecurities.RemoveRange(db.UserSensorSecurities.Where(x => x.UserId == userId));
            db.UserSwitchCustomNames.RemoveRange(db.UserSwitchCustomNames.Where(x => x.UserId == userId));
            db.SensorActivities.RemoveRange(db.SensorActivities.Where(a => a.UserId == userId));
            db.SensorPhotos.RemoveRange(db.SensorPhotos.Where(p => p.UserId == userId));
            db.PushSubscriptions.RemoveRange(db.PushSubscriptions.Where(s => s.UserId == userId));
            db.SensorOfflineNotifications.RemoveRange(db.SensorOfflineNotifications.Where(n => n.UserId == userId));
            db.UserSensors.RemoveRange(db.UserSensors.Where(us => us.UserId == userId));
            db.UserSwitches.RemoveRange(db.UserSwitches.Where(us => us.UserId == userId));
            // Postgres cascades the join rows, but the rows are removed here too so the in-memory provider matches it.
            db.GroupSensors.RemoveRange(db.GroupSensors.Where(gs => gs.Group.UserId == userId));
            db.GroupSwitches.RemoveRange(db.GroupSwitches.Where(gs => gs.Group.UserId == userId));
            db.Groups.RemoveRange(db.Groups.Where(g => g.UserId == userId));
            db.PairingTokens.RemoveRange(db.PairingTokens.Where(t => t.UserId == userId));
            db.UserProfiles.RemoveRange(db.UserProfiles.Where(p => p.Id == userId));
            // The cookie choices stay in the consent log as evidence. Only their link to the account goes.
            foreach (var choice in await db.Set<ConsentRecord>().Where(r => r.UserId == userId).ToListAsync(cancellationToken))
                db.Entry(choice).Property(r => r.UserId).CurrentValue = null;

            foreach (var sid in sensorIds) ownership.InvalidateSensor(sid);
            foreach (var sid in switchIds) ownership.InvalidateSwitch(sid);

            // Every subscription that has not ended, add-ons included, is stopped the way a cancel stops it, so the
            // charge scheduler never charges it again. Vipps is told once the deletion commits. The subscriptions
            // and their invoices stay, since bokføringsloven keeps them.
            var now = DateTime.UtcNow;
            var openSubscriptions = await db.Subscriptions
                .Where(s => s.UserId == userId && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Pending))
                .ToListAsync(cancellationToken);
            foreach (var sub in openSubscriptions)
                SubscriptionAgreementStops.MarkStopped(sub, now);

            // The invoices keep the buyer as it was when they were issued, so the addresses and the consent IP go. The
            // time of the consent stays. A sale that can still be invoiced keeps the buyer for that invoice.
            await DeletedAccountErasure.EraseAsync(db, user, now, cancellationToken);
        }
    }

    /// <summary>
    /// Takes the people a deleted account shared its devices with off every device it leaves with no owner, as an
    /// owner's unclaim does. Inside the deletion it locks the account's devices and removes those sharees with their
    /// personal rows, ending their share periods. That covers the sensors it was the last owner of, the switches it
    /// owned directly and the sockets it owned through its gateways. Once the deletion commits it clears the cached
    /// access of those devices and sends the account's gateways their settings again. A device someone else still owns
    /// keeps its shares.
    /// </summary>
    public sealed class AccountShareRemoval(ApplicationDbContext db, IDeviceOwnershipService ownership, ISecurityModeService security,
        ILogger<AccountShareRemoval> logger) : IAccountDataEraser<User>, IAccountDeletedHandler<User>
    {
        private List<string> _ownedGateways = [];
        private List<int> _lastOwnedSensorIds = [];
        private List<int> _ownerlessSwitchIds = [];

        public async Task EraseAsync(User user, CancellationToken cancellationToken)
        {
            var userId = user.Id;
            var ct = cancellationToken;

            // Every device the deletion touches is locked here in one go before anything changes, so all its locks are
            // taken in the standard order and a claim on one of these devices waits for the deletion. The set must cover
            // every device the erasers touch. The anonymization of share periods locks their gateways too.
            var sensorIds = await db.UserSensors.Where(us => us.UserId == userId).Select(us => us.SensorId)
                .Union(db.SensorOwnershipPeriods.Where(p => p.UserId == userId).Select(p => p.SensorId))
                .ToListAsync(ct);
            var gateways = await db.Sensors.Where(s => sensorIds.Contains(s.Id)).Select(s => s.ParentName).Distinct().ToListAsync(ct);
            var switchIds = await db.UserSwitches.Where(us => us.UserId == userId).Select(us => us.SwitchId)
                .Union(db.SwitchOwnershipPeriods.Where(p => p.UserId == userId).Select(p => p.SwitchId))
                .ToListAsync(ct);
            await DeviceRowLocks.LockDevicesAsync(db, gateways, switchIds, ct);

            _ownedGateways = await db.UserSensors.Where(us => us.UserId == userId && us.IsOwner)
                .Join(db.Sensors, us => us.SensorId, s => s.Id, (us, s) => s.ParentName)
                .Where(parentName => parentName != "")
                .Distinct()
                .ToListAsync(ct);

            // The sharees' periods end now, as in an owner's unclaim, and the unclaimed history job deletes them once
            // the retention time has passed.
            _lastOwnedSensorIds = await db.UserSensors
                .Where(us => us.UserId == userId && us.IsOwner
                    && !db.UserSensors.Any(o => o.SensorId == us.SensorId && o.IsOwner && o.UserId != userId))
                .Select(us => us.SensorId)
                .ToListAsync(ct);
            foreach (var sensorId in _lastOwnedSensorIds)
            {
                var shareeIds = await db.UserSensors.Where(us => us.SensorId == sensorId && !us.IsOwner).Select(us => us.UserId).ToListAsync(ct);
                foreach (var shareeId in shareeIds)
                    await SensorRemoval.RemoveMemberAsync(db, sensorId, shareeId, ct);
            }

            // A switch the account owned directly or through one of its gateways loses its shares when nobody else owns
            // it, directly or through a sensor they own on a device that found it.
            var ownedGateways = _ownedGateways;
            _ownerlessSwitchIds = await db.Switches
                .Where(sw => (db.UserSwitches.Any(us => us.SwitchId == sw.Id && us.UserId == userId && us.IsOwner)
                        || db.DiscoveredDevices.Any(dd => dd.Target == sw.Name && ownedGateways.Contains(dd.DiscoveredBy)))
                    && !db.UserSwitches.Any(o => o.SwitchId == sw.Id && o.IsOwner && o.UserId != userId)
                    && !db.DiscoveredDevices.Any(dd => dd.Target == sw.Name
                        && db.Sensors.Any(s => s.ParentName == dd.DiscoveredBy
                            && db.UserSensors.Any(o => o.SensorId == s.Id && o.IsOwner && o.UserId != userId))))
                .Select(sw => sw.Id)
                .ToListAsync(ct);
            foreach (var switchId in _ownerlessSwitchIds)
            {
                var shareeIds = await db.UserSwitches.Where(us => us.SwitchId == switchId && !us.IsOwner).Select(us => us.UserId).ToListAsync(ct);
                foreach (var shareeId in shareeIds)
                    await SwitchRemoval.RemoveMemberAsync(db, switchId, shareeId, ct);
            }
        }

        public async Task OnDeletedAsync(User user, CancellationToken cancellationToken)
        {
            // The deletion has committed, so a client that hangs up must not skip this, and a failure must not reach
            // the caller. The rules touching these devices are reconciled by AccountRuleReconcile after this.
            try
            {
                foreach (var sensorId in _lastOwnedSensorIds) ownership.InvalidateSensor(sensorId);
                foreach (var switchId in _ownerlessSwitchIds) ownership.InvalidateSwitch(switchId);
                foreach (var gateway in _ownedGateways)
                {
                    try
                    {
                        await security.RecomputeDeviceAsync(gateway, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Sending device settings after an account deletion failed for device {ParentName}", LogSanitizer.Sanitize(gateway));
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Finishing the share removal after an account deletion failed");
            }
        }
    }

    /// <summary>Tells the deleted user's open SignalR connections to disconnect once the deletion commits.</summary>
    public sealed class AccountHubDisconnect(IHubConnectionTracker hubConnections, IHubContext<DeviceHub> hub, ILogger<AccountHubDisconnect> logger)
        : IAccountDeletedHandler<User>
    {
        public async Task OnDeletedAsync(User user, CancellationToken cancellationToken)
        {
            var userId = user.Id;
            var connectionIds = hubConnections.GetConnectionIds(userId);
            if (connectionIds.Count == 0) return;

            try
            {
                // Signal the client to stop the connection and sign out.
                await hub.Clients.Clients(connectionIds).SendAsync("forceLogout");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "ForceDisconnectHubAsync: send forceLogout failed for user {UserId}", LogSanitizer.Sanitize(userId));
            }
        }
    }

    /// <summary>
    /// Stops the Vipps agreements of the subscriptions the deletion ended, once it commits. A stop that fails stays
    /// marked, and the charge scheduler tries it again. A stopped subscription is never charged either way.
    /// </summary>
    public sealed class AccountSubscriptionStop(ApplicationDbContext db, IVippsService vipps, IOptions<VippsSettings> settings, ILogger<AccountSubscriptionStop> logger)
        : IAccountDeletedHandler<User>
    {
        public async Task OnDeletedAsync(User user, CancellationToken cancellationToken)
        {
            try
            {
                var pending = await SubscriptionAgreementStops.PendingAsync(db, cancellationToken, user.Id);
                await SubscriptionAgreementStops.StopAsync(db, vipps, settings.Value, pending, logger, cancellationToken);
            }
            catch (Exception ex)
            {
                // The deletion has committed, so a failure here must not reach the caller. The scheduler retries.
                logger.LogError(ex, "Stopping the Vipps agreements after an account deletion failed, the charge scheduler tries again");
            }
        }
    }
}
