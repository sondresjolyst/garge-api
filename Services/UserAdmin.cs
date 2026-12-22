using garge_api.Constants;
using SjolystInnovation.AppKit.Auth;

namespace garge_api.Services
{
    /// <summary>The user admin endpoints from AppKit.Auth with garge's roles and new-user factory.</summary>
    public static class UserAdmin
    {
        /// <summary>Garge's user admin options.</summary>
        public static void Configure(AppKitUserAdminOptions<User> o)
        {
            o.Roles = RoleNames.AllRoles;
            o.NewUser = u => new User { FirstName = u.FirstName, LastName = u.LastName }.WithDefaultProfile();
        }
    }
}
