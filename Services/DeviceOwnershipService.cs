using System.Collections.Concurrent;
using garge_api.Helpers;
using garge_api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace garge_api.Services
{
    /// <summary>
    /// Single source of truth for "which users own this device" and "can this
    /// user access this device". Used by both the SignalR dispatch path
    /// (PostgresNotificationService) and the request-time access checks in
    /// SwitchesController/SensorController.
    ///
    /// Caches results for a short TTL. Callers that mutate
    /// UserSwitches / UserSensors must invalidate via
    /// <see cref="InvalidateSwitch"/> / <see cref="InvalidateSensor"/>.
    /// </summary>
    public interface IDeviceOwnershipService
    {
        Task<IReadOnlyCollection<string>> ListSwitchOwnersAsync(int switchId, CancellationToken ct = default);
        Task<IReadOnlyCollection<string>> ListSensorOwnersAsync(int sensorId, CancellationToken ct = default);

        /// <summary>
        /// The users who get the sensor's live readings: those with a row the sensor is on for, and the admins.
        /// </summary>
        Task<IReadOnlyCollection<string>> ListSensorLiveReadersAsync(int sensorId, CancellationToken ct = default);
        Task<bool> CanUserAccessSwitchAsync(string userId, int switchId, CancellationToken ct = default);
        Task<bool> CanUserAccessSensorAsync(string userId, int sensorId, CancellationToken ct = default);
        void InvalidateSwitch(int switchId);
        void InvalidateSensor(int sensorId);
    }

    public class DeviceOwnershipService : IDeviceOwnershipService
    {
        private static readonly TimeSpan OwnershipCacheTtl = TimeSpan.FromSeconds(60);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IMemoryCache _cache;

        // Bumped by InvalidateSensor, so a live-reader list loaded before an invalidate is never cached after it.
        // The lock makes the check and the store one step against an invalidate.
        private readonly ConcurrentDictionary<int, long> _sensorGenerations = new();
        private readonly object _liveReadersLock = new();

        public DeviceOwnershipService(IServiceScopeFactory scopeFactory, IMemoryCache cache)
        {
            _scopeFactory = scopeFactory;
            _cache = cache;
        }

        private static string SwitchOwnersKey(int switchId) => $"switch-owners:{switchId}";
        private static string SensorOwnersKey(int sensorId) => $"sensor-owners:{sensorId}";
        private static string SensorLiveReadersKey(int sensorId) => $"sensor-live-readers:{sensorId}";

        public Task<IReadOnlyCollection<string>> ListSwitchOwnersAsync(int switchId, CancellationToken ct = default) =>
            _cache.GetOrCreateAsync(SwitchOwnersKey(switchId), async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = OwnershipCacheTtl;
                return await LoadSwitchOwnersAsync(switchId, ct);
            })!;

        public Task<IReadOnlyCollection<string>> ListSensorOwnersAsync(int sensorId, CancellationToken ct = default) =>
            _cache.GetOrCreateAsync(SensorOwnersKey(sensorId), async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = OwnershipCacheTtl;
                return await LoadSensorUsersAsync(sensorId, sensorOn: false, ct);
            })!;

        public async Task<IReadOnlyCollection<string>> ListSensorLiveReadersAsync(int sensorId, CancellationToken ct = default)
        {
            var key = SensorLiveReadersKey(sensorId);
            if (_cache.TryGetValue(key, out IReadOnlyCollection<string>? cached) && cached != null)
                return cached;

            var generation = _sensorGenerations.GetValueOrDefault(sensorId);
            var readers = await LoadSensorUsersAsync(sensorId, sensorOn: true, ct);
            lock (_liveReadersLock)
            {
                if (_sensorGenerations.GetValueOrDefault(sensorId) == generation)
                    _cache.Set(key, readers, OwnershipCacheTtl);
            }
            return readers;
        }

        public async Task<bool> CanUserAccessSwitchAsync(string userId, int switchId, CancellationToken ct = default)
        {
            var owners = await ListSwitchOwnersAsync(switchId, ct);
            return owners.Contains(userId);
        }

        public async Task<bool> CanUserAccessSensorAsync(string userId, int sensorId, CancellationToken ct = default)
        {
            var owners = await ListSensorOwnersAsync(sensorId, ct);
            return owners.Contains(userId);
        }

        public void InvalidateSwitch(int switchId) => _cache.Remove(SwitchOwnersKey(switchId));
        public void InvalidateSensor(int sensorId)
        {
            _cache.Remove(SensorOwnersKey(sensorId));
            lock (_liveReadersLock)
            {
                _sensorGenerations.AddOrUpdate(sensorId, 1, (_, generation) => generation + 1);
                _cache.Remove(SensorLiveReadersKey(sensorId));
            }
        }

        private async Task<IReadOnlyCollection<string>> LoadSwitchOwnersAsync(int switchId, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var directOwners = await db.UserSwitches
                .Where(us => us.SwitchId == switchId)
                .Select(us => us.UserId)
                .ToListAsync(ct);

            var switchEntity = await db.Switches.AsNoTracking().FirstOrDefaultAsync(s => s.Id == switchId, ct);

            var indirectOwners = new List<string>();
            if (switchEntity != null)
            {
                // Only sensor OWNERS gain switch access via the parent-device link. A read/edit share of
                // a sensor does not grant control of the garage's switches — direct switch sharing is a
                // separate feature (see docs/access-and-quota.md, phase 2).
                indirectOwners = await db.DiscoveredDevices
                    .Where(dd => dd.Target == switchEntity.Name)
                    .Join(db.Sensors, dd => dd.DiscoveredBy, s => s.ParentName, (dd, s) => s.Id)
                    .Join(db.UserSensors.Where(us => us.IsOwner), sid => sid, us => us.SensorId, (sid, us) => us.UserId)
                    .Distinct()
                    .ToListAsync(ct);
            }

            // Mirror SwitchesController.UserHasRequiredRoleAsync admin bypass:
            // admin / SwitchAdmin can read every switch via REST, so they should
            // also receive live SignalR events for every switch.
            var admins = await GetUserIdsInRolesAsync(db, new[] { "Admin", "SwitchAdmin" }, ct);

            return directOwners.Concat(indirectOwners).Concat(admins).Distinct().ToList();
        }

        private async Task<IReadOnlyCollection<string>> LoadSensorUsersAsync(int sensorId, bool sensorOn, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var rows = db.UserSensors.Where(us => us.SensorId == sensorId);
            if (sensorOn) rows = rows.WhereSensorIsOn(db);
            var users = await rows
                .Select(us => us.UserId)
                .Distinct()
                .ToListAsync(ct);

            // Same admin bypass as switches: admin / SensorAdmin see every sensor.
            var admins = await GetUserIdsInRolesAsync(db, new[] { "Admin", "SensorAdmin" }, ct);

            return users.Concat(admins).Distinct().ToList();
        }

        private static async Task<List<string>> GetUserIdsInRolesAsync(ApplicationDbContext db, string[] roleNames, CancellationToken ct)
        {
            return await db.UserRoles
                .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Name })
                .Where(x => x.Name != null && roleNames.Contains(x.Name))
                .Select(x => x.UserId)
                .Distinct()
                .ToListAsync(ct);
        }
    }
}
