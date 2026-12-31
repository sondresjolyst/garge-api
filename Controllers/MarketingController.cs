using garge_api.Dtos.Admin;
using garge_api.Models;
using garge_api.Models.Admin;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace garge_api.Controllers
{
    [ApiController]
    [Authorize(Policy = "Admin")]
    public class MarketingController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<MarketingController> _logger;
        private readonly IMapper _mapper;
        private readonly Services.IAppSettingsCache? _settingsCache;

        public MarketingController(
            ApplicationDbContext context,
            ILogger<MarketingController> logger,
            IMapper mapper,
            Services.IAppSettingsCache? settingsCache = null)
        {
            _context = context;
            _logger = logger;
            _mapper = mapper;
            _settingsCache = settingsCache;
        }

        /// <summary>
        /// Gets the marketing tool IDs garge-app needs to load its tools. Public, because the app reads it
        /// before anyone signs in.
        /// </summary>
        [HttpGet("/api/marketing/config")]
        [AllowAnonymous]
        [SwaggerOperation(Summary = "Gets the public marketing configuration.")]
        [SwaggerResponse(200, "Configuration retrieved.", typeof(MarketingSettingsDto))]
        public async Task<IActionResult> GetMarketingConfig()
        {
            return Ok(await ReadAsync());
        }

        /// <summary>
        /// Gets the marketing tool IDs for the admin page.
        /// </summary>
        [HttpGet("/api/admin/marketing")]
        [SwaggerOperation(Summary = "Gets the marketing settings.")]
        [SwaggerResponse(200, "Settings retrieved.", typeof(MarketingSettingsDto))]
        public async Task<IActionResult> GetMarketingSettings()
        {
            return Ok(await ReadAsync());
        }

        private async Task<MarketingSettingsDto> ReadAsync() =>
            _mapper.Map<MarketingSettingsDto>(await _context.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1) ?? new AppSettings());

        /// <summary>
        /// Replaces the marketing tool IDs. An empty or missing ID turns that tool off, and an invalid one
        /// answers a validation problem without saving anything.
        /// </summary>
        [HttpPut("/api/admin/marketing")]
        [SwaggerOperation(Summary = "Updates the marketing settings.")]
        [SwaggerResponse(200, "Settings updated.", typeof(MarketingSettingsDto))]
        [SwaggerResponse(400, "An ID has the wrong format.")]
        public async Task<IActionResult> UpdateMarketingSettings([FromBody] UpdateMarketingSettingsDto dto)
        {
            _logger.LogInformation("UpdateMarketingSettings called by {@LogData}", new { CallerUserId = User.GetUserId() });

            var settings = await _context.AppSettings.FindAsync(1);
            if (settings == null)
            {
                settings = new AppSettings { Id = 1 };
                _context.AppSettings.Add(settings);
            }

            _mapper.Map(dto, settings);
            await _context.SaveChangesAsync();
            _settingsCache?.Invalidate();

            _logger.LogInformation("Marketing settings updated: {@LogData}", new { settings.MetaPixelId, settings.TikTokPixelId, settings.GoogleAnalyticsId, CallerUserId = User.GetUserId() });
            return Ok(_mapper.Map<MarketingSettingsDto>(settings));
        }
    }
}
