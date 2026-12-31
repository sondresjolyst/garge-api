using garge_api.Constants;
using SjolystInnovation.AppKit.Consent;

namespace garge_api.Services
{
    /// <summary>The cookie consent log from AppKit.Consent, served by <c>MapAppKitConsent</c> under <see cref="Prefix"/>.</summary>
    public static class ConsentEndpoint
    {
        /// <summary>The route prefix garge-app calls.</summary>
        public const string Prefix = "/api";

        /// <summary>
        /// Only admins may read a browser's history. The open <c>POST /api/consent</c> is limited by its rule in
        /// the <c>RateLimiting</c> section of appsettings.json.
        /// </summary>
        public static void Configure(AppKitConsentEndpointOptions options)
        {
            options.Policy = RoleNames.Admin;
            options.RateLimitedExternally = true;
        }
    }
}
