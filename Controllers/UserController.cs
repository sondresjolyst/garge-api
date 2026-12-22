using MapsterMapper;
using garge_api.Constants;
using garge_api.Dtos.User;
using garge_api.Helpers;
using SjolystInnovation.AppKit.Hosting;
using garge_api.Hubs;
using garge_api.Models;
using SjolystInnovation.AppKit.Auth;
using garge_api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;
using System.Security.Claims;

namespace garge_api.Controllers
{
    /// <summary>
    /// Handles user-related actions.
    /// </summary>
    [ApiController]
    [Route("api/users")]
    [EnableCors("AllowAllOrigins")]
    [Authorize]
    public class UserController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<User> _userManager;
        private readonly IMapper _mapper;
        private readonly ILogger<UserController> _logger;
        private readonly IPermissionService _permissions;

        public UserController(
            ApplicationDbContext context,
            UserManager<User> userManager,
            IMapper mapper,
            ILogger<UserController> logger,
            IPermissionService permissions)
        {
            _context = context;
            _userManager = userManager;
            _mapper = mapper;
            _logger = logger;
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the user profile by ID.
        /// </summary>
        /// <param name="id">The user ID.</param>
        /// <returns>An IActionResult.</returns>
        [HttpGet("{id}/profile")]
        [SwaggerOperation(Summary = "Gets the user profile by ID.")]
        [SwaggerResponse(200, "User profile retrieved successfully.", typeof(UserProfile))]
        [SwaggerResponse(403, "User does not have the required role.")]
        [SwaggerResponse(404, "User profile not found.")]
        public async Task<IActionResult> GetUserProfile(string id)
        {
            _logger.LogInformation("GetUserProfile called by {@LogData}", new { CallerUserId = User.GetUserId(), id });

            if (!User.IsCaller(id))
            {
                _logger.LogWarning("GetUserProfile forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), id });
                return Forbid();
            }

            var userProfile = await _context.UserProfiles
                .Include(up => up.User)
                .SingleOrDefaultAsync(up => up.Id == id);

            if (userProfile == null)
            {
                _logger.LogWarning("GetUserProfile not found: UserProfile for {@LogData}", new { id });
                return NotFound(new { message = "User profile not found!" });
            }

            var user = await _userManager.FindByIdAsync(id);
            if (user == null)
            {
                _logger.LogWarning("GetUserProfile not found: User for {@LogData}", new { id });
                return NotFound(new { message = "User not found!" });
            }

            var profileResponse = _mapper.Map<UserProfileDto>(userProfile);
            profileResponse.EmailConfirmed = user.EmailConfirmed;
            profileResponse.PriceZone = userProfile.PriceZone;
            profileResponse.EmailNotificationsEnabled = userProfile.EmailNotificationsEnabled;
            profileResponse.Features = await _permissions.GetPermissionsAsync(id);

            _logger.LogInformation("User profile returned for {@LogData}", new { id });
            return Ok(profileResponse);
        }

        /// <summary>
        /// Deletes the caller's own account and all associated personal data (GDPR Article 17).
        /// </summary>
        [HttpDelete("{id}/account")]
        [SwaggerOperation(Summary = "Deletes the caller's own account and personal data.")]
        [SwaggerResponse(204, "Account deleted.")]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "User not found.")]
        [SwaggerResponse(409, "The last admin cannot be deleted.")]
        public async Task<IActionResult> DeleteOwnAccount(string id, [FromServices] IAccountDeleter<User> deleter)
        {
            if (!User.IsCaller(id)) return Forbid();

            var user = await _userManager.FindByIdAsync(id);
            if (user == null || user.IsDeleted)
                return NotFound(new { message = "User not found!" });

            // Soft delete through the shared deleter: the row stays so Orders and Invoices keep a valid FK for
            // the 5-year retention window of the Norwegian Bookkeeping Act (bokføringsloven §13).
            try
            {
                await deleter.DeleteAsync(user);
            }
            catch (Exception e) when (e is LastAdminException or AccountChangeConflictException)
            {
                return Conflict(AccountDeletionConflict.Body(e));
            }

            _logger.LogInformation("Account soft-deleted by user {UserId}", LogSanitizer.Sanitize(id));
            return NoContent();
        }

        /// <summary>
        /// Exports all personal data held for the caller's account (GDPR Article 20).
        /// </summary>
        [HttpGet("{id}/export")]
        [SwaggerOperation(Summary = "Exports the caller's personal data in JSON format.")]
        [SwaggerResponse(200, "Personal data export.")]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "User not found.")]
        public async Task<IActionResult> ExportData(string id)
        {
            if (!User.IsCaller(id)) return Forbid();

            var profile = await _context.UserProfiles.FindAsync(id);
            if (profile == null)
                return NotFound(new { message = "User not found!" });

            var user = await _userManager.FindByIdAsync(id);

            var sensorCustomNames = await _context.UserSensorCustomNames
                .Where(x => x.UserId == id)
                .ToDictionaryAsync(x => x.SensorId, x => x.CustomName);

            var voltageThresholds = await _context.UserSensorVoltageThresholds
                .Where(x => x.UserId == id)
                .ToDictionaryAsync(x => x.SensorId, x => new { x.WarningVoltage, x.CriticalVoltage });

            var securitySettings = await _context.UserSensorSecurities
                .Where(x => x.UserId == id)
                .ToDictionaryAsync(x => x.SensorId, x => new { x.Enabled, x.EnabledAt, x.CreatedAt });

            var sensors = await _context.UserSensors
                .Where(us => us.UserId == id)
                .Join(_context.Sensors, us => us.SensorId, s => s.Id,
                    (us, s) => new { s.Id, s.DefaultName, s.Type, us.IsOwner })
                .ToListAsync();

            var switchCustomNames = await _context.UserSwitchCustomNames
                .Where(x => x.UserId == id)
                .ToDictionaryAsync(x => x.SwitchId, x => x.CustomName);

            // Direct ownership
            var directSwitchIds = await _context.UserSwitches
                .Where(us => us.UserId == id)
                .Select(us => us.SwitchId)
                .ToListAsync();

            // Sensor-derived access: sensors the user owns → ParentName → DiscoveredDevices → switch name.
            // A share of a sensor gives no access to its sockets, as in the switch endpoints.
            var accessibleParentNames = await _context.UserSensors
                .Where(us => us.UserId == id && us.IsOwner)
                .Join(_context.Sensors, us => us.SensorId, s => s.Id, (us, s) => s.ParentName)
                .ToListAsync();

            var discoveredSwitchNames = await _context.DiscoveredDevices
                .Where(dd => accessibleParentNames.Contains(dd.DiscoveredBy))
                .Select(dd => dd.Target)
                .ToListAsync();

            var switches = await _context.Switches
                .Where(sw => directSwitchIds.Contains(sw.Id) || discoveredSwitchNames.Contains(sw.Name))
                .Select(sw => new { sw.Id, sw.Name, sw.Type })
                .ToListAsync();

            var sensorIds = sensors.Select(s => s.Id).ToList();
            var switchIds = switches.Select(sw => sw.Id).ToList();

            // An owner always gets their own readings. A shared sensor's readings are left out while no
            // owner has it on, as the read endpoints hide them too.
            var hiddenSharedIds = await _context.SensorsOffForUserAsync(
                id, sensors.Where(s => !s.IsOwner).Select(s => s.Id).ToList());
            var readingSensorIds = sensorIds.Where(sid => !hiddenSharedIds.Contains(sid)).ToList();

            var sensorActivities = await _context.SensorActivities
                .Where(a => a.UserId == id)
                .OrderBy(a => a.ActivityDate)
                .Select(a => new { a.SensorId, a.Title, a.Notes, a.ActivityDate, a.CreatedAt, a.UpdatedAt })
                .ToListAsync();

            var sensorPhotos = await _context.SensorPhotos
                .Where(p => p.UserId == id)
                .Select(p => new { p.SensorId, p.ContentType, p.Data, p.CreatedAt })
                .ToListAsync();

            // Bound to the user's own ownership window(s): they export the data from periods they
            // owned, not a previous owner's readings on a re-claimed device. Same boundary as the read
            // endpoints — see OwnershipWindowQueryExtensions.
            var sensorReadings = await _context.SensorData
                .Where(sd => readingSensorIds.Contains(sd.SensorId))
                .WithinSensorOwnership(_context, id)
                .OrderBy(sd => sd.Timestamp)
                .Select(sd => new { sd.SensorId, sd.Value, sd.Timestamp })
                .ToListAsync();

            var switchHistory = await _context.SwitchData
                .Where(sd => switchIds.Contains(sd.SwitchId))
                .WithinSwitchOwnership(_context, id)
                .OrderBy(sd => sd.Timestamp)
                .Select(sd => new { sd.SwitchId, sd.Value, sd.Timestamp })
                .ToListAsync();

            var batteryHealth = await _context.BatteryHealthData
                .Where(bh => readingSensorIds.Contains(bh.SensorId))
                .WithinSensorOwnership(_context, id)
                .OrderBy(bh => bh.Timestamp)
                .ToListAsync();

            var batteryPeriods = await _context.SensorOwnershipPeriods
                .Where(p => p.UserId == id && sensorIds.Contains(p.SensorId))
                .ToListAsync();
            List<BatteryHealthMath.OwnershipPeriod> BatteryPeriodsOf(int sensorId) => batteryPeriods
                .Where(p => p.SensorId == sensorId)
                .Select(p => new BatteryHealthMath.OwnershipPeriod(p.StartedAt, p.EndedAt))
                .ToList();

            var batteryCharges = await _context.BatteryChargeEvents
                .Where(e => readingSensorIds.Contains(e.SensorId))
                .WithinSensorOwnership(_context, id)
                .OrderBy(e => e.StartedAt)
                .ToListAsync();

            // Rules have no creator column, so the user's rules are the ones GET /api/automation lists for them:
            // rules whose sensor and socket they can both edit. Owning the sensor alone is not enough, since a
            // sensor that changed hands still carries the previous owner's rules to the previous owner's socket.
            var automationRules = await _context.AutomationRules
                .WhereUserCanEditBothEnds(_context, id)
                .ToListAsync();

            var groups = await _context.Groups
                .Where(g => g.UserId == id)
                .Include(g => g.GroupSensors)
                .Include(g => g.GroupSwitches)
                .ToListAsync();

            var subscriptions = await _context.Subscriptions
                .Include(s => s.Product)
                .Where(s => s.UserId == id)
                .OrderBy(s => s.CreatedAt)
                .ToListAsync();

            var orders = await _context.Orders
                .Include(o => o.OrderItems).ThenInclude(oi => oi.ShopItem)
                .Where(o => o.UserId == id)
                .OrderBy(o => o.CreatedAt)
                .ToListAsync();

            var orderIds = orders.Select(o => o.Id).ToList();
            var subscriptionIds = subscriptions.Select(s => s.Id).ToList();

            var invoices = await _context.Invoices
                .Where(i => (i.OrderId != null && orderIds.Contains(i.OrderId.Value))
                            || (i.SubscriptionId != null && subscriptionIds.Contains(i.SubscriptionId.Value)))
                .OrderBy(i => i.IssuedAt)
                .Select(i => new { i.Id, i.OrderId, i.SubscriptionId, i.VippsChargeId, i.AmountInOre, i.IssuedAt })
                .ToListAsync();

            var pushSubscriptions = await _context.PushSubscriptions
                .Where(p => p.UserId == id)
                .Select(p => new { p.Endpoint, p.CreatedAt })
                .ToListAsync();

            var offlineNotifications = await _context.SensorOfflineNotifications
                .Where(n => n.UserId == id)
                .OrderBy(n => n.NotifiedAt)
                .Select(n => new { n.SensorId, n.Kind, n.NotifiedAt, n.ResolvedAt })
                .ToListAsync();

            var consents = await _context.AccountConsents
                .Where(c => c.UserId == id)
                .OrderBy(c => c.AcceptedAt).ThenBy(c => c.Id)
                .Select(c => new { c.Document, c.Version, c.Locale, c.AcceptedAt, c.Source, c.Ip })
                .ToListAsync();

            var export = new
            {
                ExportedAt = DateTime.UtcNow,
                Account = new
                {
                    FirstName = user?.FirstName,
                    LastName = user?.LastName,
                    Email = user?.Email,
                    EmailConfirmed = user?.EmailConfirmed,
                    PhoneNumber = user?.PhoneNumber,
                    CreatedAt = user?.CreatedAt,
                    profile.PriceZone,
                    profile.PushNotificationsEnabled,
                    profile.EmailNotificationsEnabled,
                    profile.OfflineAlertThresholdHours
                },
                Sensors = sensors.Select(s => new
                {
                    s.Id,
                    s.Type,
                    DefaultName = s.DefaultName,
                    CustomName = sensorCustomNames.TryGetValue(s.Id, out var cn) ? cn : null,
                    VoltageThresholds = voltageThresholds.TryGetValue(s.Id, out var vt)
                        ? new { vt.WarningVoltage, vt.CriticalVoltage }
                        : null,
                    GargeSecurity = securitySettings.TryGetValue(s.Id, out var gs)
                        ? new { gs.Enabled, gs.EnabledAt, gs.CreatedAt }
                        : null,
                    Readings = sensorReadings
                        .Where(r => r.SensorId == s.Id)
                        .Select(r => new { r.Value, r.Timestamp }),
                    Activities = sensorActivities
                        .Where(a => a.SensorId == s.Id)
                        .Select(a => new { a.Title, a.Notes, a.ActivityDate, a.CreatedAt, a.UpdatedAt }),
                    Photo = sensorPhotos
                        .Where(p => p.SensorId == s.Id)
                        .Select(p => new { p.ContentType, p.Data, p.CreatedAt })
                        .FirstOrDefault(),
                    BatteryHealth = batteryHealth
                        .Where(bh => bh.SensorId == s.Id)
                        .Select(bh =>
                        {
                            var periods = BatteryPeriodsOf(s.Id);
                            return new
                            {
                                bh.CurrentVoltage,
                                RestingMedian = BatteryHealthMath.RestingInsidePeriods(bh.RestingMedian, bh.Timestamp, periods),
                                bh.OnChargerNow,
                                VoltageMin24h = BatteryHealthMath.Min24hInsidePeriods(bh.VoltageMin24h, bh.Timestamp, periods),
                                bh.Timestamp,
                            };
                        }),
                    BatteryCharges = batteryCharges
                        .Where(e => e.SensorId == s.Id)
                        .Select(e => new
                        {
                            Event = e,
                            Limited = BatteryHealthMath.LimitChargeToPeriods(BatteryHealthReadService.ToStoredCharge(e), BatteryPeriodsOf(s.Id)),
                        })
                        .Where(c => c.Limited != null)
                        .Select(c => new
                        {
                            c.Event.StartedAt,
                            c.Event.EndedAt,
                            c.Event.PeakVoltage,
                            // The export never holds the baseline, since it can come from readings
                            // of any age. GET events shows it to admins only.
                            RestingAtTime = (float?)null,
                            c.Event.DurationMinutes,
                            c.Event.IsFull,
                            c.Limited!.SettledVoltage,
                            c.Limited!.SelfDischargePctPerWeek,
                        })
                }),
                Switches = switches.Select(sw => new
                {
                    sw.Id,
                    sw.Type,
                    DefaultName = sw.Name,
                    CustomName = switchCustomNames.TryGetValue(sw.Id, out var csn) ? csn : null,
                    History = switchHistory
                        .Where(h => h.SwitchId == sw.Id)
                        .Select(h => new { h.Value, h.Timestamp })
                }),
                Groups = groups.Select(g => new
                {
                    g.Id,
                    g.Name,
                    g.Icon,
                    SensorIds = g.GroupSensors.Select(gs => gs.SensorId),
                    SwitchIds = g.GroupSwitches.Select(gsw => gsw.SwitchId)
                }),
                AutomationRules = automationRules.Select(r => new
                {
                    r.Id,
                    r.TargetType,
                    r.TargetId,
                    r.SensorType,
                    r.SensorId,
                    r.Condition,
                    r.Threshold,
                    r.Action,
                    r.IsEnabled,
                    r.LastTriggeredAt,
                    r.ElectricityPriceCondition,
                    r.ElectricityPriceThreshold,
                    r.ElectricityPriceArea,
                    r.ElectricityPriceOperator,
                    r.TimerDurationHours,
                    r.TimerActivatedAt,
                    r.CreatedAt
                }),
                Subscriptions = subscriptions.Select(s => new
                {
                    s.Id,
                    ProductName = s.Product?.Name,
                    ProductType = s.Product?.Type.ToString(),
                    s.Quantity,
                    Status = s.Status.ToString(),
                    s.StartDate,
                    s.NextChargeDate,
                    s.ConsentAcceptedAt,
                    s.ConsentIp,
                    s.BillingAddress,
                    s.IsTest,
                    s.CreatedAt,
                    s.UpdatedAt
                }),
                Orders = orders.Select(o => new
                {
                    o.Id,
                    Status = o.Status.ToString(),
                    o.TotalInOre,
                    o.ShippingAddress,
                    o.ShippedAt,
                    o.IsTest,
                    o.CreatedAt,
                    o.UpdatedAt,
                    Items = o.OrderItems.Select(oi => new
                    {
                        ShopItemName = oi.ShopItem != null ? oi.ShopItem.Name : null,
                        oi.Quantity,
                        oi.PriceAtPurchaseInOre
                    })
                }),
                Invoices = invoices,
                PushSubscriptions = pushSubscriptions,
                OfflineNotifications = offlineNotifications,
                Consents = consents
            };

            _logger.LogInformation("Data exported for user {UserId}", LogSanitizer.Sanitize(id));
            return Ok(export);
        }

        /// <summary>
        /// Updates user preferences (e.g. price zone).
        /// </summary>
        [HttpPut("{id}/preferences")]
        [SwaggerOperation(Summary = "Updates user preferences.")]
        [SwaggerResponse(200, "Preferences updated.", typeof(UserProfileDto))]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "User profile not found.")]
        [SwaggerResponse(409, "Garge Security is on and would be left without an alert channel.")]
        public async Task<IActionResult> UpdatePreferences(string id, [FromBody] UpdateUserPreferencesDto dto)
        {
            if (!User.IsCaller(id)) return Forbid();

            var userProfile = await _context.UserProfiles.SingleOrDefaultAsync(up => up.Id == id);
            if (userProfile == null)
                return NotFound(new { message = "User profile not found!" });

            var pushAfter = dto.PushNotificationsEnabled ?? userProfile.PushNotificationsEnabled;
            var emailAfter = dto.EmailNotificationsEnabled ?? userProfile.EmailNotificationsEnabled;
            if (!await SecurityNotifier.HasAlertChannelAsync(_context, id, pushAfter, emailAfter)
                && await _context.UserSensorSecurities.AnyAsync(x => x.UserId == id && x.Enabled))
            {
                return Conflict(new
                {
                    code = SecurityMode.ErrorCodes.SecurityNeedsAlertChannel,
                    message = "Garge Security is on for one of your sensors and needs push or email notifications. Turn Garge Security off first."
                });
            }

            userProfile.PriceZone = dto.PriceZone;
            if (dto.PushNotificationsEnabled.HasValue)
                userProfile.PushNotificationsEnabled = dto.PushNotificationsEnabled.Value;
            if (dto.EmailNotificationsEnabled.HasValue)
                userProfile.EmailNotificationsEnabled = dto.EmailNotificationsEnabled.Value;
            if (dto.OfflineAlertThresholdHours.HasValue)
                userProfile.OfflineAlertThresholdHours = dto.OfflineAlertThresholdHours.Value;
            await _context.SaveChangesAsync();

            var user = await _userManager.FindByIdAsync(id);
            var response = _mapper.Map<UserProfileDto>(userProfile);
            response.EmailConfirmed = user?.EmailConfirmed ?? false;
            response.PriceZone = userProfile.PriceZone;
            response.EmailNotificationsEnabled = userProfile.EmailNotificationsEnabled;
            response.Features = await _permissions.GetPermissionsAsync(id);

            return Ok(response);
        }

        /// <summary>
        /// Updates first name, last name, phone (GDPR Art. 16 rectification).
        /// </summary>
        [HttpPut("{id}/profile")]
        [SwaggerOperation(Summary = "Updates the caller's first name, last name, phone.")]
        [SwaggerResponse(204, "Profile updated.")]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "User not found.")]
        public async Task<IActionResult> UpdateProfile(string id, [FromBody] UpdateProfileDto dto)
        {
            if (!User.IsCaller(id)) return Forbid();

            var user = await _userManager.FindByIdAsync(id);
            if (user == null || user.IsDeleted)
                return NotFound(new { message = "User not found!" });

            user.FirstName = dto.FirstName;
            user.LastName = dto.LastName;
            user.PhoneNumber = dto.PhoneNumber;

            var result = await _userManager.UpdateAsync(user);
            if (!result.Succeeded)
            {
                _logger.LogWarning("UpdateProfile failed for {UserId}: {Errors}", LogSanitizer.Sanitize(id), result.Errors);
                return BadRequest(result.Errors);
            }

            _logger.LogInformation("Profile updated for user {UserId}", LogSanitizer.Sanitize(id));
            return NoContent();
        }

        /// <summary>
        /// Gets the caller's sensor-data retention preference.
        /// </summary>
        [HttpGet("{id}/data-retention")]
        [SwaggerOperation(Summary = "Gets the caller's sensor-data retention opt-out state.")]
        [SwaggerResponse(200, "Retention preference.", typeof(DataRetentionDto))]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "User not found.")]
        public async Task<IActionResult> GetDataRetention(string id)
        {
            if (!User.IsCaller(id)) return Forbid();

            var user = await _userManager.FindByIdAsync(id);
            if (user == null || user.IsDeleted)
                return NotFound(new { message = "User not found!" });

            return Ok(DataRetentionDto.From(user.DataRetentionOptOutAt));
        }

        /// <summary>
        /// Sets or clears the caller's sensor-data retention opt-out (GDPR Art. 21 objection). When
        /// opted out, suspended sensors are purged after the 6-month cap once the user has no
        /// subscription coverage; the default keeps history for the lifetime of the claim.
        /// </summary>
        [HttpPut("{id}/data-retention")]
        [SwaggerOperation(Summary = "Sets or clears the caller's sensor-data retention opt-out.")]
        [SwaggerResponse(200, "Updated retention preference.", typeof(DataRetentionDto))]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "User not found.")]
        public async Task<IActionResult> UpdateDataRetention(string id, [FromBody] UpdateDataRetentionDto dto)
        {
            if (!User.IsCaller(id)) return Forbid();

            var user = await _userManager.FindByIdAsync(id);
            if (user == null || user.IsDeleted)
                return NotFound(new { message = "User not found!" });

            // Idempotent: only stamp when the state actually changes so the original opt-out time is kept.
            if (dto.OptOut && user.DataRetentionOptOutAt == null)
                user.DataRetentionOptOutAt = DateTime.UtcNow;
            else if (!dto.OptOut)
                user.DataRetentionOptOutAt = null;

            var result = await _userManager.UpdateAsync(user);
            if (!result.Succeeded)
            {
                _logger.LogWarning("UpdateDataRetention failed for {UserId}: {Errors}", LogSanitizer.Sanitize(id), result.Errors);
                return BadRequest(result.Errors);
            }

            _logger.LogInformation("Data-retention opt-out set to {OptOut} for user {UserId}", dto.OptOut, LogSanitizer.Sanitize(id));
            return Ok(DataRetentionDto.From(user.DataRetentionOptOutAt));
        }
    }
}
