using garge_api.Constants;
using garge_api.Dtos.Common;
using garge_api.Dtos.Switch;
using garge_api.Helpers;
using garge_api.Hubs;
using garge_api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;
using System.Security.Claims;
using MapsterMapper;
using garge_api.Models.Switch;
using garge_api.Services;

namespace garge_api.Controllers
{
    [ApiController]
    [Route("api/switches")]
    [EnableCors("AllowAllOrigins")]
    [Authorize]
    public class SwitchesController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IMapper _mapper;
        private readonly ILogger<SwitchesController> _logger;
        private readonly IDeviceOwnershipService _ownership;
        private readonly IHubContext<DeviceHub> _hub;

        public SwitchesController(ApplicationDbContext context, IMapper mapper, ILogger<SwitchesController> logger, IDeviceOwnershipService ownership, IHubContext<DeviceHub> hub)
        {
            _context = context;
            _mapper = mapper;
            _logger = logger;
            _ownership = ownership;
            _hub = hub;
        }

        private bool IsSwitchAdmin() =>
            User.IsInAnyRole(RoleNames.Admin, RoleNames.SwitchAdmin);

        private async Task<bool> UserHasRequiredRoleAsync(Switch switchEntity, CancellationToken ct = default)
        {
            // Admins always have access.
            if (IsSwitchAdmin()) return true;

            var userId = User.GetUserId();
            if (string.IsNullOrEmpty(userId)) return false;

            // Delegate to the shared ownership service so the request-time access
            // check and the SignalR dispatch path use identical logic.
            return await _ownership.CanUserAccessSwitchAsync(userId, switchEntity.Id, ct);
        }

        /// <summary>
        /// Returns true when the user owns a sensor whose gateway discovered this switch. Owning the
        /// parent device makes the user a switch owner, so they may share and control it.
        /// </summary>
        private async Task<bool> IsIndirectSwitchOwnerAsync(Switch sw, string userId, CancellationToken ct = default) =>
            await _context.DiscoveredDevices
                .Where(dd => dd.Target == sw.Name)
                .Join(_context.Sensors, dd => dd.DiscoveredBy, s => s.ParentName, (dd, s) => s.Id)
                .Join(_context.UserSensors.Where(us => us.IsOwner && us.UserId == userId), sid => sid, us => us.SensorId, (sid, us) => us.UserId)
                .AnyAsync(ct);

        /// <summary>Returns true when the caller is an owner: an admin, a direct owned row, or an indirect (parent-sensor) owner. Only owners may share.</summary>
        private async Task<bool> UserOwnsSwitchAsync(Switch sw, CancellationToken ct = default)
        {
            if (IsSwitchAdmin()) return true;
            var userId = User.GetUserId();
            if (string.IsNullOrEmpty(userId)) return false;
            if (await _context.UserSwitches.AnyAsync(us => us.UserId == userId && us.SwitchId == sw.Id && us.IsOwner, ct)) return true;
            return await IsIndirectSwitchOwnerAsync(sw, userId, ct);
        }

        /// <summary>Returns true when the caller may edit shared state (owner or a direct Edit-tier share).</summary>
        private async Task<bool> UserCanEditSwitchAsync(Switch sw, CancellationToken ct = default)
        {
            if (await UserOwnsSwitchAsync(sw, ct)) return true;
            var userId = User.GetUserId();
            return userId != null && await _context.UserSwitches.AnyAsync(us =>
                us.UserId == userId && us.SwitchId == sw.Id && us.Permission == SharePermission.Edit, ct);
        }

        /// <summary>Returns the caller's relationship to a switch for SwitchDto.Access.</summary>
        private async Task<string> CallerSwitchAccessAsync(Switch sw, CancellationToken ct = default)
        {
            if (await UserOwnsSwitchAsync(sw, ct)) return DeviceAccess.Owner;
            var userId = User.GetUserId();
            var perm = await _context.UserSwitches
                .Where(us => us.UserId == userId && us.SwitchId == sw.Id && !us.IsOwner)
                .Select(us => (SharePermission?)us.Permission)
                .FirstOrDefaultAsync(ct);
            return perm == SharePermission.Edit ? DeviceAccess.Edit : DeviceAccess.Read;
        }

        /// <summary>
        /// In-memory equivalent of <see cref="CallerSwitchAccessAsync"/> for the list endpoint, using the
        /// caller's direct membership rows and indirect-ownership set precomputed once. Owner == admin,
        /// a direct owner row, or indirect ownership; otherwise the direct share tier (Edit or Read).
        /// </summary>
        private static string CallerSwitchAccess(
            int switchId, bool isAdmin, IReadOnlyDictionary<int, UserSwitch> directRows, IReadOnlySet<int> indirectOwnedIds)
        {
            if (isAdmin) return DeviceAccess.Owner;
            var hasDirect = directRows.TryGetValue(switchId, out var row);
            if ((hasDirect && row!.IsOwner) || indirectOwnedIds.Contains(switchId)) return DeviceAccess.Owner;
            return hasDirect && row!.Permission == SharePermission.Edit ? DeviceAccess.Edit : DeviceAccess.Read;
        }

        /// <summary>
        /// Removes one user's direct membership and personal rows for a switch: the UserSwitch row, any
        /// open ownership period (closed now), and their custom name. Does not save changes or invalidate the cache.
        /// </summary>
        private async Task CleanUserSwitchDataAsync(int switchId, string userId)
        {
            var membership = await _context.UserSwitches
                .FirstOrDefaultAsync(us => us.UserId == userId && us.SwitchId == switchId);
            if (membership != null)
                _context.UserSwitches.Remove(membership);

            var openPeriods = await _context.SwitchOwnershipPeriods
                .Where(p => p.UserId == userId && p.SwitchId == switchId && p.EndedAt == null)
                .ToListAsync();
            foreach (var period in openPeriods)
                period.EndedAt = DateTime.UtcNow;

            _context.UserSwitchCustomNames.RemoveRange(
                _context.UserSwitchCustomNames.Where(x => x.UserId == userId && x.SwitchId == switchId));
        }

        /// <summary>
        /// Bounds switch telemetry to the caller's own ownership window(s): a direct ownership period
        /// OR — for indirect access via the discovered-device chain — the period of an owned sensor
        /// that maps to this switch (switch name -> DiscoveredDevice.Target, DiscoveredBy ->
        /// Sensor.ParentName). A new owner of a re-claimed/resold switch never sees the previous
        /// owner's history. Admins see everything; the access check still gates visibility overall.
        /// </summary>
        private IQueryable<SwitchData> WithinOwnershipWindow(IQueryable<SwitchData> query)
            => query.WithinSwitchOwnership(_context, User.GetUserId(), IsSwitchAdmin());

        /// <summary>
        /// Retrieves all available switches.
        /// </summary>
        [HttpGet]
        [SwaggerOperation(Summary = "Retrieves all available switches.")]
        [SwaggerResponse(200, "A list of all switches.", typeof(IEnumerable<SwitchDto>))]
        public async Task<IActionResult> GetAllSwitches(CancellationToken ct = default)
        {
            _logger.LogInformation("GetAllSwitches called by {@LogData}", new { CallerUserId = User.GetUserId() });

            var userId = User.GetUserId()!;
            var isAdmin = IsSwitchAdmin();

            var allSwitches = await _context.Switches
                .AsNoTracking()
                .Where(sw => sw.Type.ToLower() == SwitchTypes.Socket)
                .ToListAsync(ct);

            // Compute the caller's accessible/ownership relationships across all candidate sockets in a
            // few set queries instead of a per-switch access check. This mirrors the per-row logic that
            // DeviceOwnershipService.LoadSwitchOwnersAsync / UserOwnsSwitchAsync / CallerSwitchAccessAsync
            // applied one switch at a time, so the returned set and per-row Access are identical.
            var candidateIds = allSwitches.Select(s => s.Id).ToList();

            // Direct membership rows (owner or shared) for the caller, keyed by switch id.
            var directRows = isAdmin
                ? new Dictionary<int, UserSwitch>()
                : await _context.UserSwitches
                    .Where(us => us.UserId == userId && candidateIds.Contains(us.SwitchId))
                    .ToDictionaryAsync(us => us.SwitchId, us => us, ct);

            // Switch ids the caller owns indirectly via an owned sensor whose gateway discovered the switch.
            var indirectOwnedIds = isAdmin
                ? new HashSet<int>()
                : (await _context.Switches
                    .Where(sw => candidateIds.Contains(sw.Id))
                    .Where(sw => _context.DiscoveredDevices
                        .Where(dd => dd.Target == sw.Name)
                        .Join(_context.Sensors, dd => dd.DiscoveredBy, s => s.ParentName, (dd, s) => s.Id)
                        .Join(_context.UserSensors.Where(us => us.IsOwner && us.UserId == userId), sid => sid, us => us.SensorId, (sid, us) => us.UserId)
                        .Any())
                    .Select(sw => sw.Id)
                    .ToListAsync(ct)).ToHashSet();

            // Access (visibility) == admin, or a direct row, or indirect ownership — matching UserHasRequiredRoleAsync.
            var accessibleSwitches = isAdmin
                ? allSwitches
                : allSwitches.Where(sw => directRows.ContainsKey(sw.Id) || indirectOwnedIds.Contains(sw.Id)).ToList();

            var switchIds = accessibleSwitches.Select(s => s.Id).ToList();
            var customNames = await _context.UserSwitchCustomNames
                .Where(x => x.UserId == userId && switchIds.Contains(x.SwitchId))
                .ToDictionaryAsync(x => x.SwitchId, x => x.CustomName, ct);

            var dtos = new List<SwitchDto>();
            foreach (var sw in accessibleSwitches)
            {
                var dto = _mapper.Map<SwitchDto>(sw);
                dto.CustomName = customNames.TryGetValue(sw.Id, out var cn) ? cn : null;
                dto.Access = CallerSwitchAccess(sw.Id, isAdmin, directRows, indirectOwnedIds);
                dtos.Add(dto);
            }

            _logger.LogInformation("Returning {@LogData}", new { Count = accessibleSwitches.Count, CallerUserId = User.GetUserId() });
            return Ok(dtos);
        }

        /// <summary>
        /// Retrieves a switch by its ID.
        /// </summary>
        [HttpGet("{id}")]
        [SwaggerOperation(Summary = "Retrieves a switch by its ID.")]
        [SwaggerResponse(200, "The switch with the specified ID.", typeof(SwitchDto))]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> GetSwitch(int id, CancellationToken ct = default)
        {
            _logger.LogInformation("GetSwitch called by {@LogData}", new { CallerUserId = User.GetUserId(), id });

            var switchEntity = await _context.Switches.FindAsync(new object[] { id }, ct);
            if (switchEntity == null)
            {
                _logger.LogWarning("GetSwitch not found: {@LogData}", new { id });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!await UserHasRequiredRoleAsync(switchEntity, ct))
            {
                _logger.LogWarning("GetSwitch forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), id });
                return Forbid();
            }

            var userId = User.GetUserId()!;
            var customName = await _context.UserSwitchCustomNames
                .Where(x => x.UserId == userId && x.SwitchId == id)
                .Select(x => x.CustomName)
                .FirstOrDefaultAsync(ct);

            var dto = _mapper.Map<SwitchDto>(switchEntity);
            dto.CustomName = customName;
            dto.Access = await CallerSwitchAccessAsync(switchEntity, ct);

            _logger.LogInformation("Returning switch {@LogData}", new { id, CallerUserId = User.GetUserId() });
            return Ok(dto);
        }

        /// <summary>
        /// Creates a new switch.
        /// </summary>
        [HttpPost]
        [Authorize(Roles = $"{RoleNames.Admin},{RoleNames.SwitchAdmin}")]
        [SwaggerOperation(Summary = "Creates a new switch.")]
        [SwaggerResponse(201, "The created switch.", typeof(SwitchDto))]
        [SwaggerResponse(409, "Switch name already exists.")]
        public async Task<IActionResult> CreateSwitch([FromBody] CreateSwitchDto switchDto)
        {
            _logger.LogInformation("CreateSwitch called by {@LogData}", new { CallerUserId = User.GetUserId(), switchDto.Name, switchDto.Type });

            var switchEntity = _mapper.Map<Switch>(switchDto);
            switchEntity.Role = switchDto.Name;
            switchEntity.RegistrationCode = await GenerateSwitchRegistrationCodeAsync();

            _context.Switches.Add(switchEntity);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("duplicate key") == true)
            {
                _logger.LogWarning("CreateSwitch conflict: Switch name {@LogData} already exists", new { switchDto.Name });
                return Conflict(new { message = "Switch name already exists!" });
            }

            var dto = _mapper.Map<SwitchDto>(switchEntity);

            _logger.LogInformation("Switch created: {@LogData}", new { switchEntity.Id, switchEntity.Name });
            return CreatedAtAction(nameof(GetSwitch), new { id = switchEntity.Id }, dto);
        }

        /// <summary>
        /// Updates an existing switch.
        /// </summary>
        [HttpPut("{id}")]
        [Authorize(Roles = $"{RoleNames.Admin},{RoleNames.SwitchAdmin}")]
        [SwaggerOperation(Summary = "Updates an existing switch.")]
        [SwaggerResponse(204, "No content.")]
        [SwaggerResponse(400, "Bad request.")]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> UpdateSwitch(int id, [FromBody] UpdateSwitchDto switchDto)
        {
            _logger.LogInformation("UpdateSwitch called by {@LogData}", new { CallerUserId = User.GetUserId(), id });

            if (id != switchDto.Id)
            {
                _logger.LogWarning("UpdateSwitch bad request: Id mismatch {@LogData}", new { id, DtoId = switchDto.Id });
                return BadRequest();
            }

            var existingSwitch = await _context.Switches.FindAsync(id);
            if (existingSwitch == null)
            {
                _logger.LogWarning("UpdateSwitch not found: {@LogData}", new { id });
                return NotFound(new { message = "Switch not found!" });
            }

            _mapper.Map(switchDto, existingSwitch);

            _context.Entry(existingSwitch).State = EntityState.Modified;
            await _context.SaveChangesAsync();

            _logger.LogInformation("Switch updated: {@LogData}", new { id });
            return NoContent();
        }

        /// <summary>
        /// Deletes a switch by its ID.
        /// </summary>
        [HttpDelete("{id}")]
        [Authorize(Roles = $"{RoleNames.Admin},{RoleNames.SwitchAdmin}")]
        [SwaggerOperation(Summary = "Deletes a switch by its ID.")]
        [SwaggerResponse(204, "No content.")]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> DeleteSwitch(int id)
        {
            _logger.LogInformation("DeleteSwitch called by {@LogData}", new { CallerUserId = User.GetUserId(), id });

            var switchEntity = await _context.Switches.FindAsync(id);
            if (switchEntity == null)
            {
                _logger.LogWarning("DeleteSwitch not found: {@LogData}", new { id });
                return NotFound(new { message = "Switch not found!" });
            }

            _context.Switches.Remove(switchEntity);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Switch deleted: {@LogData}", new { id });
            return NoContent();
        }

        /// <summary>
        /// Retrieves data for a specific switch.
        /// </summary>
        [HttpGet("{switchId}/data")]
        [SwaggerOperation(Summary = "Retrieves data for a specific switch.")]
        [SwaggerResponse(200, "The data for the specified switch.", typeof(IEnumerable<SwitchDataDto>))]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> GetSwitchData(int switchId, string? timeRange, DateTime? startDate, DateTime? endDate, CancellationToken ct = default)
        {
            _logger.LogInformation("GetSwitchData called by {@LogData}", new { CallerUserId = User.GetUserId(), switchId });

            var switchEntity = await _context.Switches.AsNoTracking().FirstOrDefaultAsync(s => s.Id == switchId, ct);
            if (switchEntity == null)
            {
                _logger.LogWarning("GetSwitchData not found: {@LogData}", new { switchId });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!await UserHasRequiredRoleAsync(switchEntity, ct))
            {
                _logger.LogWarning("GetSwitchData forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), switchId });
                return Forbid();
            }

            var query = WithinOwnershipWindow(
                _context.SwitchData.Where(sd => sd.SwitchId == switchId))
                .ApplyTimeRange(timeRange, startDate, endDate);

            var switchDataList = await query.OrderBy(sd => sd.Timestamp).ToListAsync(ct);
            var dtos = _mapper.Map<IEnumerable<SwitchDataDto>>(switchDataList);

            _logger.LogInformation("Returning {@LogData}", new { Count = switchDataList.Count, switchId });
            return Ok(dtos);
        }

        /// <summary>
        /// Retrieves state for a specific switch.
        /// </summary>
        [HttpGet("{switchId}/state")]
        [SwaggerOperation(Summary = "Retrieves state for a specific switch.")]
        [SwaggerResponse(200, "The state for the specified switch, or null if no data exists yet.", typeof(SwitchDataDto))]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> GetSwitchState(int switchId, CancellationToken ct = default)
        {
            _logger.LogInformation("GetSwitchState called by {@LogData}", new { CallerUserId = User.GetUserId(), switchId });

            var switchEntity = await _context.Switches.FindAsync(new object[] { switchId }, ct);
            if (switchEntity == null)
            {
                _logger.LogWarning("GetSwitchState not found: {@LogData}", new { switchId });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!await UserHasRequiredRoleAsync(switchEntity, ct))
            {
                _logger.LogWarning("GetSwitchState forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), switchId });
                return Forbid();
            }

            var query = await WithinOwnershipWindow(
                    _context.SwitchData.Where(sd => sd.SwitchId == switchId))
                .OrderByDescending(sd => sd.Timestamp)
                .FirstOrDefaultAsync(ct);

            if (query == null)
            {
                _logger.LogInformation("GetSwitchState no data found for {@LogData}", new { switchId });
                return Ok((SwitchDataDto?)null);
            }

            var dto = _mapper.Map<SwitchDataDto>(query);

            _logger.LogInformation("Returning switch state for {@LogData}", new { switchId });
            return Ok(dto);
        }

        /// <summary>
        /// Creates new data for a specific switch.
        /// </summary>
        [HttpPost("{switchId}/data")]
        [Authorize(Roles = $"{RoleNames.Admin},{RoleNames.SwitchAdmin}")]
        [SwaggerOperation(Summary = "Creates new data for a specific switch.")]
        [SwaggerResponse(201, "The created switch data.", typeof(SwitchDataDto))]
        [SwaggerResponse(400, "Invalid value format.")]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> CreateSwitchData(int switchId, [FromBody] CreateSwitchDataDto switchDataDto)
        {
            _logger.LogInformation("CreateSwitchData called by {@LogData}", new { CallerUserId = User.GetUserId(), switchId });

            var switchEntity = await _context.Switches.FindAsync(switchId);
            if (switchEntity == null)
            {
                _logger.LogWarning("CreateSwitchData not found: {@LogData}", new { switchId });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!SwitchStates.IsValid(switchDataDto.Value))
            {
                _logger.LogWarning("CreateSwitchData bad request: Invalid value {@LogData}", new { switchDataDto.Value, switchId });
                return BadRequest(new { message = "The value must be either 'ON' or 'OFF'." });
            }

            var switchData = _mapper.Map<SwitchData>(switchDataDto);
            switchData.SwitchId = switchId;
            switchData.Value = switchDataDto.Value.ToUpperInvariant();
            switchData.Timestamp = DateTime.UtcNow;

            _context.SwitchData.Add(switchData);
            await _context.SaveChangesAsync();

            var dto = _mapper.Map<SwitchDataDto>(switchData);

            _logger.LogInformation("Switch data created: {@LogData}", new { switchData.Id, switchId });
            return CreatedAtAction(nameof(GetSwitchData), new { switchId = switchId }, dto);
        }

        /// <summary>
        /// Retrieves data for multiple switches.
        /// </summary>
        [HttpGet("data")]
        [SwaggerOperation(Summary = "Retrieves data for multiple switches.")]
        [SwaggerResponse(200, "The data for the specified switches.", typeof(IEnumerable<SwitchDataDto>))]
        [SwaggerResponse(404, "One or more switches not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> GetMultipleSwitchesData([FromQuery] List<int> switchIds, string? timeRange, DateTime? startDate, DateTime? endDate, CancellationToken ct = default)
        {
            _logger.LogInformation("GetMultipleSwitchesData called by {@LogData}", new { CallerUserId = User.GetUserId(), switchIds });

            var switches = await _context.Switches.Where(s => switchIds.Contains(s.Id)).ToListAsync(ct);
            if (switches.Count != switchIds.Count)
            {
                _logger.LogWarning("GetMultipleSwitchesData not found: {@LogData}", new { switchIds });
                return NotFound(new { message = "One or more switches not found!" });
            }

            foreach (var switchEntity in switches)
            {
                if (!await UserHasRequiredRoleAsync(switchEntity, ct))
                {
                    _logger.LogWarning("GetMultipleSwitchesData forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), switchId = switchEntity.Id });
                    return Forbid();
                }
            }

            var query = WithinOwnershipWindow(
                _context.SwitchData.Where(sd => switchIds.Contains(sd.SwitchId)))
                .ApplyTimeRange(timeRange, startDate, endDate);

            var switchDataList = await query.OrderBy(sd => sd.Timestamp).ToListAsync(ct);
            var dtos = _mapper.Map<IEnumerable<SwitchDataDto>>(switchDataList);

            _logger.LogInformation("Returning {@LogData}", new { Count = switchDataList.Count, switchIds });
            return Ok(dtos);
        }

        /// <summary>
        /// Deletes specific switch data by its ID.
        /// </summary>
        [HttpDelete("{switchId}/data/{dataId}")]
        [SwaggerOperation(Summary = "Deletes specific switch data by its ID.")]
        [SwaggerResponse(204, "No content.")]
        [SwaggerResponse(404, "Switch or switch data not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> DeleteSwitchData(int switchId, int dataId)
        {
            _logger.LogInformation("DeleteSwitchData called by {@LogData}", new { CallerUserId = User.GetUserId(), switchId, dataId });

            var switchEntity = await _context.Switches.FindAsync(switchId);
            if (switchEntity == null)
            {
                _logger.LogWarning("DeleteSwitchData not found: {@LogData}", new { switchId });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!await UserCanEditSwitchAsync(switchEntity))
            {
                _logger.LogWarning("DeleteSwitchData forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), switchId });
                return Forbid();
            }

            var switchData = await _context.SwitchData.FindAsync(dataId);
            if (switchData == null || switchData.SwitchId != switchId)
            {
                _logger.LogWarning("DeleteSwitchData not found: {@LogData}", new { dataId, switchId });
                return NotFound(new { message = "Switch data not found!" });
            }

            _context.SwitchData.Remove(switchData);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Switch data deleted: {@LogData}", new { dataId, switchId });
            return NoContent();
        }

        /// <summary>
        /// Creates new data for a specific switch using switchName.
        /// </summary>
        [HttpPost("name/{switchName}/data")]
        [Authorize(Roles = $"{RoleNames.Admin},{RoleNames.SwitchAdmin}")]
        [SwaggerOperation(Summary = "Creates new data for a specific switch using switchName.")]
        [SwaggerResponse(201, "The created switch data.", typeof(SwitchDataDto))]
        [SwaggerResponse(400, "Invalid value format.")]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> CreateSwitchDataByName(string switchName, [FromBody] CreateSwitchDataDto switchDataDto)
        {
            _logger.LogInformation("CreateSwitchDataByName called by {@LogData}", new { CallerUserId = User.GetUserId(), switchName });

            var switchEntity = await _context.Switches.FirstOrDefaultAsync(s => s.Name == switchName);
            if (switchEntity == null)
            {
                _logger.LogWarning("CreateSwitchDataByName not found: {@LogData}", new { switchName });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!SwitchStates.IsValid(switchDataDto.Value))
            {
                _logger.LogWarning("CreateSwitchDataByName bad request: Invalid value {@LogData}", new { switchDataDto.Value, switchName });
                return BadRequest(new { message = "The value must be either 'ON' or 'OFF'." });
            }

            var switchData = _mapper.Map<SwitchData>(switchDataDto);
            switchData.SwitchId = switchEntity.Id;
            switchData.Value = switchDataDto.Value.ToUpperInvariant();
            switchData.Timestamp = DateTime.UtcNow;

            _context.SwitchData.Add(switchData);
            await _context.SaveChangesAsync();

            var dto = _mapper.Map<SwitchDataDto>(switchData);

            _logger.LogInformation("Switch data created: {@LogData}", new { switchData.Id, switchName });
            return CreatedAtAction(nameof(GetSwitchData), new { switchId = switchEntity.Id }, dto);
        }

        /// <summary>
        /// Deletes all data for a specific switch.
        /// </summary>
        [HttpDelete("{switchId}/data")]
        [SwaggerOperation(Summary = "Deletes all data for a specific switch.")]
        [SwaggerResponse(204, "No content.")]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have the required role.")]
        public async Task<IActionResult> DeleteAllSwitchData(int switchId)
        {
            _logger.LogInformation("DeleteAllSwitchData called by {@LogData}", new { CallerUserId = User.GetUserId(), switchId });

            var switchEntity = await _context.Switches.FindAsync(switchId);
            if (switchEntity == null)
            {
                _logger.LogWarning("DeleteAllSwitchData not found: {@LogData}", new { switchId });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!await UserHasRequiredRoleAsync(switchEntity))
            {
                _logger.LogWarning("DeleteAllSwitchData forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), switchId });
                return Forbid();
            }

            var switchData = _context.SwitchData.Where(sd => sd.SwitchId == switchId);
            _context.SwitchData.RemoveRange(switchData);
            await _context.SaveChangesAsync();

            _logger.LogInformation("All switch data deleted for {@LogData}", new { switchId });
            return NoContent();
        }

        /// <summary>
        /// Set or update the custom display name for a switch (per user).
        /// </summary>
        [HttpPatch("{switchId}/custom-name")]
        [SwaggerOperation(Summary = "Set or update the custom display name for a switch.")]
        [SwaggerResponse(200, "Updated switch DTO.", typeof(SwitchDto))]
        [SwaggerResponse(404, "Switch not found.")]
        [SwaggerResponse(403, "User does not have access to this switch.")]
        public async Task<IActionResult> UpdateCustomName(
            int switchId,
            [FromBody] garge_api.Dtos.Sensor.UpdateCustomNameDto dto)
        {
            _logger.LogInformation("UpdateCustomName (switch) called by {@LogData}", new { CallerUserId = User.GetUserId(), switchId });

            var switchEntity = await _context.Switches.FindAsync(switchId);
            if (switchEntity == null)
            {
                _logger.LogWarning("UpdateCustomName (switch) not found: {@LogData}", new { switchId });
                return NotFound(new { message = "Switch not found!" });
            }

            if (!await UserHasRequiredRoleAsync(switchEntity))
            {
                _logger.LogWarning("UpdateCustomName (switch) forbidden for {@LogData}", new { CallerUserId = User.GetUserId(), switchId });
                return Forbid();
            }

            var userId = User.GetUserId()!;

            var existing = await _context.UserSwitchCustomNames
                .FirstOrDefaultAsync(x => x.UserId == userId && x.SwitchId == switchId);

            if (existing != null)
            {
                existing.CustomName = dto.CustomName;
            }
            else
            {
                _context.UserSwitchCustomNames.Add(new Models.Switch.UserSwitchCustomName
                {
                    UserId = userId,
                    SwitchId = switchId,
                    CustomName = dto.CustomName,
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync();

            var result = new SwitchDto
            {
                Id = switchEntity.Id,
                Name = switchEntity.Name,
                Type = switchEntity.Type,
                Role = switchEntity.Role,
                CustomName = dto.CustomName
            };

            return Ok(result);
        }

        [HttpPost("claim")]
        [Authorize(Policy = "ActiveSubscription")]
        [SwaggerOperation(Summary = "Claims a switch using a registration code.")]
        [SwaggerResponse(200, "Switch claimed successfully.")]
        [SwaggerResponse(400, "Registration code is required.")]
        [SwaggerResponse(404, "Invalid registration code.")]
        public async Task<IActionResult> ClaimSwitch([FromBody] ClaimSwitchDto dto)
        {
            _logger.LogInformation("ClaimSwitch called by {@LogData}", new { CallerUserId = User.GetUserId(), dto.RegistrationCode });

            if (string.IsNullOrWhiteSpace(dto.RegistrationCode))
                return BadRequest(new { message = "Registration code is required." });

            var switchEntity = await _context.Switches.FirstOrDefaultAsync(s => s.RegistrationCode == dto.RegistrationCode);
            if (switchEntity == null)
                return NotFound(new { message = "Invalid registration code." });

            var userId = User.GetUserId();
            var alreadyClaimed = await _context.UserSwitches.AnyAsync(us => us.UserId == userId && us.SwitchId == switchEntity.Id);
            if (!alreadyClaimed)
            {
                // The claimed flag and the owner's period commit together, and a claim at the same time waits on the
                // device row until this one commits.
                await using var claim = await _context.Database.BeginTransactionAsync();
                _context.UserSwitches.Add(new UserSwitch { UserId = userId!, SwitchId = switchEntity.Id });

                // Open a direct ownership period that bounds which telemetry this user may read. The
                // first-ever owner starts at the epoch sentinel (sees all history); every later
                // (resale) owner starts now, so they never see the previous owner's readings.
                var firstEverOwner = await FirstClaim.MarkSwitchAsync(_context, switchEntity);
                _context.SwitchOwnershipPeriods.Add(new SwitchOwnershipPeriod
                {
                    UserId = userId!,
                    SwitchId = switchEntity.Id,
                    StartedAt = firstEverOwner ? SwitchOwnershipPeriod.FirstOwnerStart : DateTime.UtcNow,
                    EndedAt = null
                });

                await _context.SaveChangesAsync();
                await claim.CommitAsync();
                _ownership.InvalidateSwitch(switchEntity.Id);
                await _hub.Clients.Group(DeviceHub.UserGroup(userId!)).SendAsync("device-created", new { kind = "switch", id = switchEntity.Id });
                _logger.LogInformation("ClaimSwitch assigned switch to user {@LogData}", new { switchEntity.Id, CallerUserId = User.GetUserId() });
            }
            return Ok(new { message = "Switch successfully claimed.", switchId = switchEntity.Id, registrationCode = switchEntity.RegistrationCode });
        }

        [HttpDelete("{id}/claim")]
        [Authorize]
        [SwaggerOperation(Summary = "Removes the current user's direct access to a switch.")]
        [SwaggerResponse(200, "Switch unclaimed successfully.")]
        [SwaggerResponse(404, "Switch not found.")]
        public async Task<IActionResult> UnclaimSwitch(int id)
        {
            _logger.LogInformation("UnclaimSwitch called by {@LogData}", new { CallerUserId = User.GetUserId(), id });

            var userId = User.GetUserId()!;
            var callerRow = await _context.UserSwitches.FirstOrDefaultAsync(us => us.UserId == userId && us.SwitchId == id);
            var callerWasOwner = callerRow?.IsOwner == true;

            await CleanUserSwitchDataAsync(id, userId);

            // An owner unclaim cascades to every direct recipient; a recipient unclaim removes only that recipient.
            if (callerWasOwner)
            {
                var viewerIds = await _context.UserSwitches
                    .Where(us => us.SwitchId == id && !us.IsOwner)
                    .Select(us => us.UserId)
                    .ToListAsync();
                foreach (var viewerId in viewerIds)
                    await CleanUserSwitchDataAsync(id, viewerId);
            }

            await _context.SaveChangesAsync();
            _ownership.InvalidateSwitch(id);

            _logger.LogInformation("Switch unclaimed by user {@LogData}", new { CallerUserId = User.GetUserId(), id, CascadedViewers = callerWasOwner });
            return Ok(new { message = "Switch removed from your account." });
        }

        /// <summary>Shares a switch with another Garge user (Read or Edit). Owner only.</summary>
        [HttpPost("{id}/share")]
        [SwaggerOperation(Summary = "Shares a switch with another user by email.")]
        [SwaggerResponse(200, "Switch shared.")]
        [SwaggerResponse(403, "Only the owner can share.")]
        [SwaggerResponse(404, "Switch or recipient not found.")]
        public async Task<IActionResult> ShareSwitch(int id, [FromBody] ShareRequestDto dto)
        {
            var switchEntity = await _context.Switches.FindAsync(id);
            if (switchEntity == null) return NotFound(new { message = "Switch not found." });
            if (!await UserOwnsSwitchAsync(switchEntity)) return Forbid();
            if (string.IsNullOrWhiteSpace(dto.Email))
                return BadRequest(new { message = "Recipient email is required." });

            var normalized = dto.Email.Trim().ToUpperInvariant();
            var target = await _context.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normalized && !u.IsDeleted);
            if (target == null)
                return NotFound(new { message = "No Garge account with that email." });
            if (target.Id == User.GetUserId())
                return BadRequest(new { message = "You already own this switch." });

            var upsert = await DeviceShareHelper.UpsertShareAsync(
                _context.UserSwitches,
                _context.SwitchOwnershipPeriods,
                dto.Permission,
                matchesTarget: us => us.UserId == target.Id && us.SwitchId == id,
                isOwner: us => us.IsOwner,
                setPermission: (us, p) => us.Permission = p,
                newMembership: () => new UserSwitch { UserId = target.Id, SwitchId = id, IsOwner = false, Permission = dto.Permission },
                newPeriod: () => new SwitchOwnershipPeriod { UserId = target.Id, SwitchId = id, StartedAt = DateTime.UtcNow, EndedAt = null, FromShare = true });

            if (upsert == ShareUpsertResult.AlreadyOwner)
                return BadRequest(new { message = "That user already owns this switch." });

            await _context.SaveChangesAsync();
            _ownership.InvalidateSwitch(id);
            await _hub.Clients.Group(DeviceHub.UserGroup(target.Id))
                .SendAsync("device-created", new { kind = "switch", id });

            _logger.LogInformation("Switch shared {@LogData}", new { id, OwnerUserId = User.GetUserId(), dto.Permission });
            return Ok(new { message = "Switch shared." });
        }

        /// <summary>Revokes a user's share of a switch. Owner only.</summary>
        [HttpDelete("{id}/share/{shareUserId}")]
        [SwaggerOperation(Summary = "Revokes a user's share of a switch.")]
        [SwaggerResponse(200, "Share revoked.")]
        [SwaggerResponse(403, "Only the owner can revoke.")]
        [SwaggerResponse(404, "Share not found.")]
        public async Task<IActionResult> RevokeSwitchShare(int id, string shareUserId)
        {
            var switchEntity = await _context.Switches.FindAsync(id);
            if (switchEntity == null) return NotFound(new { message = "Switch not found." });
            if (!await UserOwnsSwitchAsync(switchEntity)) return Forbid();

            var share = await _context.UserSwitches
                .FirstOrDefaultAsync(us => us.UserId == shareUserId && us.SwitchId == id && !us.IsOwner);
            if (share == null) return NotFound(new { message = "Share not found." });

            await CleanUserSwitchDataAsync(id, shareUserId);
            await _context.SaveChangesAsync();
            _ownership.InvalidateSwitch(id);

            _logger.LogInformation("Switch share revoked {@LogData}", new { id, OwnerUserId = User.GetUserId(), shareUserId });
            return Ok(new { message = "Share revoked." });
        }

        /// <summary>Lists the users a switch is shared with. Owner only.</summary>
        [HttpGet("{id}/shares")]
        [SwaggerOperation(Summary = "Lists who a switch is shared with.")]
        [SwaggerResponse(200, "Shares.", typeof(IEnumerable<ShareRecipientDto>))]
        [SwaggerResponse(403, "Only the owner can view shares.")]
        public async Task<IActionResult> ListSwitchShares(int id)
        {
            var switchEntity = await _context.Switches.FindAsync(id);
            if (switchEntity == null) return NotFound(new { message = "Switch not found." });
            if (!await UserOwnsSwitchAsync(switchEntity)) return Forbid();

            var shares = await DeviceShareHelper.ListRecipientsAsync(
                _context.UserSwitches.Where(us => us.SwitchId == id && !us.IsOwner),
                _context.Users,
                userIdOf: us => us.UserId,
                permissionOf: us => us.Permission,
                sharedAtOf: us => us.CreatedAt);

            return Ok(shares);
        }

        private Task<string> GenerateSwitchRegistrationCodeAsync(int length = 10) =>
            RegistrationCode.GenerateUniqueAsync(
                code => _context.Switches.AnyAsync(s => s.RegistrationCode == code), length);
    }
}
