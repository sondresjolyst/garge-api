using System.Text.RegularExpressions;

namespace garge_api.Helpers
{
    /// <summary>The formats of the marketing tool IDs an admin can enter. An empty ID turns that tool off.</summary>
    public static partial class MarketingIds
    {
        public const int MetaPixelIdMaxLength = 20;
        public const int TikTokPixelIdMaxLength = 32;
        public const int GoogleAnalyticsIdMaxLength = 22;

        [GeneratedRegex("^[0-9]{5,20}$")]
        private static partial Regex MetaPixelIdPattern();

        // TikTok documents no format. Its one example ID is 20 capital letters and digits, so the rule is loose on purpose.
        [GeneratedRegex("^[A-Z0-9]{10,32}$")]
        private static partial Regex TikTokPixelIdPattern();

        // The app checks the same pattern, so keep the two identical.
        [GeneratedRegex("^G-[A-Z0-9]{4,20}$")]
        private static partial Regex GoogleAnalyticsIdPattern();

        /// <summary>The trimmed ID, or null when <paramref name="value"/> is empty.</summary>
        public static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        /// <summary>True when <paramref name="value"/> is empty or 5 to 20 ASCII digits.</summary>
        public static bool IsValidMetaPixelId(string? value) => Normalize(value) is not { } id || MetaPixelIdPattern().IsMatch(id);

        /// <summary>True when <paramref name="value"/> is empty or 10 to 32 ASCII capital letters and digits.</summary>
        public static bool IsValidTikTokPixelId(string? value) => Normalize(value) is not { } id || TikTokPixelIdPattern().IsMatch(id);

        /// <summary>True when <paramref name="value"/> is empty or G- and 4 to 20 ASCII capital letters and digits.</summary>
        public static bool IsValidGoogleAnalyticsId(string? value) => Normalize(value) is not { } id || GoogleAnalyticsIdPattern().IsMatch(id);
    }
}
