using System.ComponentModel.DataAnnotations;

namespace garge_api.Dtos.Admin
{
    /// <summary>Replaces the three marketing tool IDs. An empty or missing ID turns that tool off.</summary>
    public class UpdateMarketingSettingsDto : IValidatableObject
    {
        /// <summary>The Meta Pixel ID, 5 to 20 digits.</summary>
        public string? MetaPixelId { get; set; }

        /// <summary>The TikTok Pixel ID, 10 to 32 capital letters and digits.</summary>
        public string? TikTokPixelId { get; set; }

        /// <summary>The Google Analytics 4 measurement ID, G- and 4 to 20 capital letters and digits.</summary>
        public string? GoogleAnalyticsId { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (!MarketingIds.IsValidMetaPixelId(MetaPixelId))
                yield return new ValidationResult("The Meta Pixel ID must be 5 to 20 digits.", [nameof(MetaPixelId)]);
            if (!MarketingIds.IsValidTikTokPixelId(TikTokPixelId))
                yield return new ValidationResult("The TikTok Pixel ID must be 10 to 32 capital letters and digits.", [nameof(TikTokPixelId)]);
            if (!MarketingIds.IsValidGoogleAnalyticsId(GoogleAnalyticsId))
                yield return new ValidationResult("The Google Analytics measurement ID must be G- followed by 4 to 20 capital letters and digits.", [nameof(GoogleAnalyticsId)]);
        }
    }
}
