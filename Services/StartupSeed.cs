using garge_api.Constants;
using garge_api.Models;
using garge_api.Models.Admin;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Services
{
    /// <summary>
    /// Creates the notification triggers and the role permissions at startup. Instances that start together take
    /// turns under a Postgres advisory lock, so each sees what the one before it saved.
    /// </summary>
    public static class StartupSeed
    {
        // Apart from the AppKit keys 0x4150_504B_4954_xxxx and the other garge keys 0x6761726765_xx.
        internal const long LockKey = 0x6761726765_02;

        public static async Task RunAsync(ApplicationDbContext db, CancellationToken ct = default)
        {
            var locked = db.Database.IsNpgsql();
            await using var transaction = locked ? await db.Database.BeginTransactionAsync(ct) : null;
            if (locked)
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);
                db.EnsureTriggers();
            }

            foreach (var (roleName, permissions) in RoleNames.RolePermissions)
            {
                foreach (var permission in permissions)
                {
                    if (!await db.RolePermissions.AnyAsync(rp => rp.RoleName == roleName && rp.Permission == permission, ct))
                        db.RolePermissions.Add(new RolePermission { RoleName = roleName, Permission = permission });
                }
            }
            await db.SaveChangesAsync(ct);

            if (transaction != null) await transaction.CommitAsync(ct);
        }
    }
}
