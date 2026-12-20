using garge_api.Constants;
using garge_api.Dtos.Automation;
using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Automation;
using garge_api.Services;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;
using System.Security.Claims;

namespace garge_api.Controllers
{
    [ApiController]
    [Route("api/automation")]
    [EnableCors("AllowAllOrigins")]
    [Authorize]
    public class AutomationController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<AutomationController> _logger;
        private readonly IMapper _mapper;
        private readonly ISecurityModeService _security;

        public AutomationController(ApplicationDbContext context, ILogger<AutomationController> logger, IMapper mapper, ISecurityModeService security)
        {
            _context = context;
            _logger = logger;
            _mapper = mapper;
            _security = security;
        }

        private async Task ReconcileSecurityAsync(params int[] sensorIds)
        {
            foreach (var sensorId in sensorIds.Distinct())
            {
                try
                {
                    await _security.ReconcileSensorAsync(sensorId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Garge Security reconcile failed for sensor {SensorId}", sensorId);
                }
            }
        }

        private AutomationRuleDto ToDto(AutomationRule rule, bool runnable)
        {
            var dto = _mapper.Map<AutomationRuleDto>(rule);
            dto.Runnable = runnable;
            return dto;
        }

        /// <summary>The ids among the given rules that can run.</summary>
        private async Task<HashSet<int>> RunnableIdsAsync(IReadOnlyCollection<int> ruleIds, CancellationToken ct = default)
            => (await _context.AutomationRules
                    .Where(r => ruleIds.Contains(r.Id))
                    .WhereRunnable(_context)
                    .Select(r => r.Id)
                    .ToListAsync(ct))
                .ToHashSet();

        private async Task<bool> IsRunnableAsync(int ruleId) => (await RunnableIdsAsync([ruleId])).Count > 0;

        private bool IsAutomationAdmin() => User.IsInAnyRole(RoleNames.Admin, RoleNames.AutomationAdmin);

        private const string NotRunnableMessage =
            "No single user can edit both this sensor and this socket, so the rule would never run.";

        /// <summary>
        /// Every action on a saved rule needs the caller to edit both its sensor and its target. A rule left
        /// without such a user after a share is revoked or a sensor changes owner does not run, and only Admin
        /// and AutomationAdmin can delete it, because rules have no creator column.
        /// </summary>
        private async Task<bool> CanUseRuleAsync(AutomationRule rule)
            => IsAutomationAdmin() || await CallerCanEditBothAsync(rule.SensorId, rule.TargetId);

        /// <summary>
        /// A rule acts on its sensor's readings and switches its socket, so making one act needs edit access to
        /// the sensor and to a sensor whose device discovered the socket. Admins are checked separately.
        /// </summary>
        private async Task<bool> CallerCanEditBothAsync(int sensorId, int targetId)
        {
            var userId = User.GetUserId();
            return await _context.UserCanEditSensorAsync(userId, sensorId)
                && await _context.UserCanEditSwitchAsync(userId, targetId);
        }

        /// <summary>
        /// Whether the caller may save a rule with this sensor and target. Admins skip the per-user check but
        /// are refused a rule that could never run.
        /// </summary>
        private async Task<ActionResult?> RefuseSaveAsync(int sensorId, int targetId)
        {
            if (IsAutomationAdmin())
            {
                return await _context.OneUserCanEditBothAsync(sensorId, targetId)
                    ? null
                    : UnprocessableEntity(new { message = NotRunnableMessage });
            }

            var userId = User.GetUserId();
            if (!await _context.UserCanEditSensorAsync(userId, sensorId))
                return Forbid();
            if (!await _context.UserCanEditSwitchAsync(userId, targetId))
                return Forbid();
            return null;
        }

        /// <summary>
        /// Creates a new automation rule.
        /// </summary>
        /// <param name="dto">The automation rule data.</param>
        /// <returns>The created rule.</returns>
        [HttpPost]
        [SwaggerOperation(Summary = "Creates a new automation rule.")]
        [SwaggerResponse(200, "Rule created successfully.", typeof(AutomationRuleDto))]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(422, "No single user can edit both the sensor and the socket.")]
        public async Task<ActionResult<AutomationRuleDto>> CreateRule([FromBody] CreateAutomationRuleDto dto)
        {
            var rule = new AutomationRule
            {
                TargetType = dto.TargetType,
                TargetId = dto.TargetId,
                SensorType = dto.SensorType,
                SensorId = dto.SensorId,
                Condition = dto.Condition,
                Threshold = dto.Threshold,
                Action = dto.Action,
                IsEnabled = dto.IsEnabled,
                ElectricityPriceCondition = dto.ElectricityPriceCondition,
                ElectricityPriceThreshold = dto.ElectricityPriceThreshold,
                ElectricityPriceArea = dto.ElectricityPriceArea,
                ElectricityPriceOperator = dto.ElectricityPriceOperator,
                TimerDurationHours = dto.TimerDurationHours,
            };

            var refusal = await RefuseSaveAsync(rule.SensorId, rule.TargetId);
            if (refusal != null)
            {
                return refusal;
            }

            _context.AutomationRules.Add(rule);
            await _context.SaveChangesAsync();
            await ReconcileSecurityAsync(rule.SensorId);

            return Ok(ToDto(rule, await IsRunnableAsync(rule.Id)));
        }

        /// <summary>
        /// Records that an automation rule has been triggered.
        /// </summary>
        [HttpPatch("{id}/triggered")]
        [SwaggerOperation(Summary = "Records that an automation rule was triggered.")]
        [SwaggerResponse(204, "Updated successfully.")]
        [SwaggerResponse(404, "Rule not found.")]
        public async Task<IActionResult> MarkTriggered(int id)
        {
            var rule = await _context.AutomationRules.FindAsync(id);
            if (rule == null)
                return NotFound();

            if (!await CanUseRuleAsync(rule))
                return NotFound();

            rule.LastTriggeredAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return NoContent();
        }

        /// <summary>
        /// Gets all automation rules.
        /// </summary>
        /// <param name="ct">Cancels the request.</param>
        /// <param name="includeNotRunnable">Admin only: also return rules that cannot run, marked by Runnable.</param>
        /// <returns>List of rules.</returns>
        [HttpGet]
        [SwaggerOperation(Summary = "Gets all automation rules the user has access to.")]
        [SwaggerResponse(200, "List of rules.", typeof(IEnumerable<AutomationRuleDto>))]
        public async Task<ActionResult<IEnumerable<AutomationRuleDto>>> GetRules(
            CancellationToken ct = default, [FromQuery] bool includeNotRunnable = false)
        {
            // An Admin can ask for the rules that cannot run as well, to find and delete them. The operator
            // never sends this, and AutomationAdmin is not allowed it, so the feed stays runnable only.
            if (includeNotRunnable && User.IsInRole(RoleNames.Admin))
            {
                var allRules = await _context.AutomationRules.AsNoTracking().ToListAsync(ct);
                var runnableIds = (await _context.AutomationRules.WhereRunnable(_context).Select(r => r.Id).ToListAsync(ct)).ToHashSet();
                return Ok(allRules.Select(r => ToDto(r, runnableIds.Contains(r.Id))).ToList());
            }

            // Admins, the operator among them, get the rules that can run. A rule whose sensor and socket
            // no single user can edit must not act.
            if (IsAutomationAdmin())
            {
                var runnableRules = await _context.AutomationRules.AsNoTracking()
                    .WhereRunnable(_context)
                    .ToListAsync(ct);
                // A timer started while its rule could run is let finish when only a turned off sensor stopped the
                // rule, so the operator turns the socket off at the end and clears the timer. Expired timers are kept
                // for that. A rule that lost access is left out and its socket keeps its last state. Such a rule stays
                // marked not runnable and cannot start a timer.
                var runnableIds = runnableRules.Select(r => r.Id).ToHashSet();
                var endingTimers = (await _context.AutomationRules.AsNoTracking()
                        .Where(r => r.TimerDurationHours != null && r.TimerActivatedAt != null)
                        .WhereRunnableOrPausedByATurnedOffSensor(_context)
                        .ToListAsync(ct))
                    .Where(r => !runnableIds.Contains(r.Id));
                return Ok(runnableRules.Select(r => ToDto(r, runnable: true))
                    .Concat(endingTimers.Select(r => ToDto(r, runnable: false)))
                    .ToList());
            }

            // Everyone else gets the rules they can edit both ends of, also while a sensor is turned off, so they
            // can still change or delete them. Runnable tells them which rules run.
            var accessibleRules = await _context.AutomationRules.AsNoTracking()
                .WhereUserCanEditBothEnds(_context, User.GetUserId())
                .ToListAsync(ct);
            var accessibleRunnableIds = await RunnableIdsAsync(accessibleRules.Select(r => r.Id).ToList(), ct);

            return Ok(accessibleRules.Select(r => ToDto(r, accessibleRunnableIds.Contains(r.Id))).ToList());
        }

        /// <summary>
        /// Updates an existing automation rule.
        /// </summary>
        /// <param name="id">The rule ID.</param>
        /// <param name="dto">The updated rule data.</param>
        /// <returns>The updated rule.</returns>
        [HttpPut("{id}")]
        [SwaggerOperation(Summary = "Updates an existing automation rule.")]
        [SwaggerResponse(200, "Rule updated successfully.", typeof(AutomationRuleDto))]
        [SwaggerResponse(403, "Forbidden.")]
        [SwaggerResponse(404, "Rule not found.")]
        [SwaggerResponse(422, "No single user can edit both the sensor and the socket.")]
        public async Task<ActionResult<AutomationRuleDto>> UpdateRule(int id, [FromBody] UpdateAutomationRuleDto dto)
        {
            var rule = await _context.AutomationRules.FindAsync(id);
            if (rule == null)
                return NotFound();

            if (!await CanUseRuleAsync(rule))
                return NotFound();

            var refusal = await RefuseSaveAsync(dto.SensorId, dto.TargetId);
            if (refusal != null)
                return refusal;

            var previousSensorId = rule.SensorId;
            rule.TargetType = dto.TargetType;
            rule.TargetId = dto.TargetId;
            rule.SensorType = dto.SensorType;
            rule.SensorId = dto.SensorId;
            rule.Condition = dto.Condition;
            rule.Threshold = dto.Threshold;
            rule.Action = dto.Action;
            rule.IsEnabled = dto.IsEnabled;
            rule.ElectricityPriceCondition = dto.ElectricityPriceCondition;
            rule.ElectricityPriceThreshold = dto.ElectricityPriceThreshold;
            rule.ElectricityPriceArea = dto.ElectricityPriceArea;
            rule.ElectricityPriceOperator = dto.ElectricityPriceOperator;
            rule.TimerDurationHours = dto.TimerDurationHours;

            await _context.SaveChangesAsync();
            await ReconcileSecurityAsync(previousSensorId, rule.SensorId);

            return Ok(ToDto(rule, await IsRunnableAsync(rule.Id)));
        }

        /// <summary>
        /// Starts the timer on a timed automation rule.
        /// </summary>
        [HttpPatch("{id}/timer-start")]
        [SwaggerOperation(Summary = "Starts the timer on a timed automation rule.")]
        [SwaggerResponse(204, "Timer started.")]
        [SwaggerResponse(404, "Rule not found.")]
        [SwaggerResponse(409, "The rule cannot run.")]
        public async Task<IActionResult> TimerStart(int id)
        {
            var rule = await _context.AutomationRules.FindAsync(id);
            if (rule == null)
                return NotFound();

            if (!await CanUseRuleAsync(rule))
                return NotFound();

            // The operator turns the socket on only after this succeeds, so a rule that stopped running since
            // the operator read the feed never switches it.
            if (!await IsRunnableAsync(rule.Id))
                return Conflict(new { message = "This rule cannot run." });

            rule.TimerActivatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return NoContent();
        }

        /// <summary>
        /// Clears the timer on a timed automation rule, re-arming it.
        /// </summary>
        [HttpPatch("{id}/timer-clear")]
        [SwaggerOperation(Summary = "Clears the timer on a timed automation rule, re-arming it.")]
        [SwaggerResponse(204, "Timer cleared.")]
        [SwaggerResponse(404, "Rule not found.")]
        public async Task<IActionResult> TimerClear(int id)
        {
            var rule = await _context.AutomationRules.FindAsync(id);
            if (rule == null)
                return NotFound();

            if (!await CanUseRuleAsync(rule))
                return NotFound();

            rule.TimerActivatedAt = null;
            await _context.SaveChangesAsync();
            return NoContent();
        }

        /// <summary>
        /// Deletes an automation rule.
        /// </summary>
        /// <param name="id">The rule ID.</param>
        /// <returns>No content.</returns>
        [HttpDelete("{id}")]
        [SwaggerOperation(Summary = "Deletes an automation rule.")]
        [SwaggerResponse(204, "Rule deleted successfully.")]
        [SwaggerResponse(404, "Rule not found.")]
        public async Task<IActionResult> DeleteRule(int id)
        {
            var rule = await _context.AutomationRules.FindAsync(id);
            if (rule == null)
                return NotFound();

            if (!await CanUseRuleAsync(rule))
                return NotFound();

            var sensorId = rule.SensorId;
            _context.AutomationRules.Remove(rule);
            await _context.SaveChangesAsync();
            await ReconcileSecurityAsync(sensorId);

            return NoContent();
        }
    }
}
