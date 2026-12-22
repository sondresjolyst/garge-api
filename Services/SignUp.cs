using garge_api.Constants;
using garge_api.Models;
using SjolystInnovation.AppKit.SiteSettings;

namespace garge_api.Services
{
    /// <summary>The public sign-up from AppKit.Auth with garge's options, profile row and terms version.</summary>
    public static class SignUp
    {
        /// <summary>The route prefix of the sign-up endpoints.</summary>
        public const string Prefix = "/api/auth";

        /// <summary>Garge's sign-up options.</summary>
        public static void Configure(AppKitRegistrationOptions<User> o)
        {
            o.NewUser = r => new User { Email = r.Email, FirstName = r.FirstName, LastName = r.LastName };
            o.Role = RoleNames.Default;
            o.MinimumAge = 16;
            o.TermsDocument = LegalSeedText.TermsKey;
            o.RequireNames = true;
            o.RequireUserName = true;
            o.MinUserNameLength = 3;
            o.MaxUserNameLength = 64;
            o.RecordTruncatedIp = true;
            // Off, so no unverified account is removed and no removal reminder is sent.
            o.RunCleanupInBackground = false;
        }

        /// <summary>Registers the sign-up, the profile handler and the terms version source.</summary>
        public static IServiceCollection AddGargeSignUp(this IServiceCollection services)
        {
            services.AddScoped<IRegistrationHandler<User>, SignUpProfile>();
            services.AddScoped<IConsentVersionSource, LegalVersionSource>();
            return services.AddAppKitSelfRegistration<User, ApplicationDbContext>(Configure);
        }

        /// <summary>Maps register, verify-email, resend-verification and accept-terms.</summary>
        public static IEndpointRouteBuilder MapGargeSignUp(this IEndpointRouteBuilder app)
        {
            app.MapAppKitRegistration<User, ApplicationDbContext>(Prefix);
            return app;
        }
    }

    /// <summary>Adds the profile row of a new user inside the sign-up transaction.</summary>
    public sealed class SignUpProfile(ApplicationDbContext db) : IRegistrationHandler<User>
    {
        public Task OnRegisteringAsync(User user, AppKitRegistration registration, CancellationToken cancellationToken)
        {
            db.UserProfiles.Add(new UserProfile { Id = user.Id, User = user });
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Gives the current version of a legal page, or null when the page does not exist. Garge has English pages only,
    /// so every locale gets the English version.
    /// </summary>
    public sealed class LegalVersionSource(ApplicationDbContext db) : IConsentVersionSource
    {
        public Task<string?> GetCurrentVersionAsync(string document, string? locale, CancellationToken cancellationToken) =>
            db.GetCurrentLegalPageVersionAsync(document, LegalSeedText.Locale, LegalSeedText.Locales, cancellationToken);
    }
}
