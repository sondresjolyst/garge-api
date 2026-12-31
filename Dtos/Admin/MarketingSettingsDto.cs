namespace garge_api.Dtos.Admin
{
    /// <summary>
    /// The marketing tool IDs. Each is null while that tool is off. garge-app loads a tool only after the
    /// visitor's consent.
    /// </summary>
    public class MarketingSettingsDto
    {
        public string? MetaPixelId { get; set; }
        public string? TikTokPixelId { get; set; }
        public string? GoogleAnalyticsId { get; set; }
    }
}
