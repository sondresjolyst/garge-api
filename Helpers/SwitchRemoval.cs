using garge_api.Models;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Helpers
{
    /// <summary>The steps that take a user off a switch, shared by an unclaim, a revoked share and an account deletion.</summary>
    public static class SwitchRemoval
    {
        /// <summary>
        /// Removes one user's direct membership and personal rows for a switch: the UserSwitch row, any open ownership
        /// period (closed now), their custom name and the switch's place in their groups. Does not save changes or invalidate the cache.
        /// </summary>
        public static async Task RemoveMemberAsync(ApplicationDbContext db, int switchId, string userId, CancellationToken ct = default)
        {
            db.UserSwitches.RemoveRange(db.UserSwitches.Where(us => us.UserId == userId && us.SwitchId == switchId));

            var openPeriods = await db.SwitchOwnershipPeriods
                .Where(p => p.UserId == userId && p.SwitchId == switchId && p.EndedAt == null)
                .ToListAsync(ct);
            foreach (var period in openPeriods)
                period.EndedAt = DateTime.UtcNow;

            db.UserSwitchCustomNames.RemoveRange(db.UserSwitchCustomNames.Where(x => x.UserId == userId && x.SwitchId == switchId));
            db.GroupSwitches.RemoveRange(db.GroupSwitches.Where(gs => gs.Group.UserId == userId && gs.SwitchId == switchId));
        }
    }
}
