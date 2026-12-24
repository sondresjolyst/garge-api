using garge_api.Models;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace garge_api.Services
{
    /// <summary>
    /// The personal data a deleted account keeps on its orders and subscriptions while a sale can still be made, and
    /// the clearing of it once no sale can come. An open order keeps its shipping address, since the goods may still
    /// have to ship. Invoices keep the buyer they were issued with.
    /// </summary>
    public static class DeletedAccountErasure
    {
        /// <summary>Shipped, or ended without anything left to ship.</summary>
        public static readonly Expression<Func<Order, bool>> IsFinished = o =>
            o.ShippedAt != null
            || o.Status == OrderStatus.Refunded
            || o.Status == OrderStatus.Cancelled
            || o.Status == OrderStatus.Failed;

        /// <summary>
        /// A subscription a charge can still be captured on: one that has not ended, or one whose agreement is still
        /// to be stopped in Vipps.
        /// </summary>
        public static readonly Expression<Func<Subscription, bool>> CanStillBeCharged = s =>
            s.Status == SubscriptionStatus.Active
            || s.Status == SubscriptionStatus.Pending
            || s.AgreementStopRequestedAt != null;

        /// <summary>
        /// How long a subscription of a deleted account keeps the buyer after no charge can come any more, for a charge
        /// made before the end whose capture is reported late.
        /// </summary>
        public static readonly TimeSpan BuyerGrace = TimeSpan.FromDays(30);

        private static readonly Func<Order, bool> IsFinishedCompiled = IsFinished.Compile();
        private static readonly Func<Subscription, bool> CanStillBeChargedCompiled = CanStillBeCharged.Compile();

        /// <summary>
        /// Takes the account for a new order or subscription. False when the account is deleted. Otherwise the account's
        /// concurrency stamp changes, saved with the new row, so the database lets either the sale or a deletion running
        /// at the same time through first. A sale saved first makes the deletion collide and try again, and the retry
        /// erases the sale too. A deletion saved first makes the sale's save find the account changed.
        /// </summary>
        public static async Task<bool> TakeForSaleAsync(ApplicationDbContext db, string userId)
        {
            var user = await db.Users.FindAsync(userId);
            if (user == null) return true;
            if (user.IsDeleted) return false;
            user.ConcurrencyStamp = Guid.NewGuid().ToString();
            return true;
        }

        /// <summary>True when an address for this order would bring back one the erasure cleared.</summary>
        public static Task<bool> AddressErasedAsync(ApplicationDbContext db, Order order, CancellationToken ct) =>
            IsFinishedCompiled(order)
                ? db.Users.AnyAsync(u => u.Id == order.UserId && u.IsDeleted, ct)
                : Task.FromResult(false);

        /// <summary>
        /// Erases what a deleting account leaves on its orders and subscriptions, before the account is scrubbed. A sale
        /// that can still be invoiced keeps the buyer's name and address for that invoice. The caller saves.
        /// </summary>
        public static async Task EraseAsync(ApplicationDbContext db, User user, DateTime now, CancellationToken ct)
        {
            var name = $"{user.FirstName} {user.LastName}";

            foreach (var order in await db.Orders.Where(o => o.UserId == user.Id).ToListAsync(ct))
            {
                if (IsFinishedCompiled(order))
                    order.ShippingAddress = null;
                else
                    order.BuyerName = name;
            }

            // A subscription that has ended may still see a charge made before the end captured, so it keeps the buyer
            // for the grace period as well.
            foreach (var sub in await db.Subscriptions.Where(s => s.UserId == user.Id).ToListAsync(ct))
            {
                sub.BuyerName = name;
                sub.BuyerAddress = sub.BillingAddress;
                sub.BuyerKeptUntil = CanStillBeChargedCompiled(sub) ? null : now + BuyerGrace;
                sub.BillingAddress = null;
                sub.ConsentIp = null;
            }
        }

        /// <summary>
        /// Clears what deleted accounts still keep once no sale can come: the buyer and address of finished orders, and
        /// the buyer of subscriptions no charge has been able to come on for <see cref="BuyerGrace"/>. A billing address
        /// or consent IP written after the deletion goes too, with the address kept as the buyer's while a charge can
        /// come. Returns how many rows changed.
        /// </summary>
        public static async Task<int> SweepAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
        {
            var orders = await db.Orders
                .Where(o => db.Users.Any(u => u.Id == o.UserId && u.IsDeleted))
                .Where(IsFinished)
                .Where(o => o.ShippingAddress != null || o.BuyerName != null)
                .ToListAsync(ct);
            foreach (var order in orders)
            {
                order.ShippingAddress = null;
                order.BuyerName = null;
            }

            var subscriptions = await db.Subscriptions
                .Where(s => db.Users.Any(u => u.Id == s.UserId && u.IsDeleted))
                .Where(s => s.BillingAddress != null || s.ConsentIp != null || s.BuyerName != null || s.BuyerAddress != null
                    || s.BuyerKeptUntil != null)
                .ToListAsync(ct);
            foreach (var sub in subscriptions)
            {
                bool keep;
                if (CanStillBeChargedCompiled(sub))
                {
                    sub.BuyerKeptUntil = null;
                    keep = true;
                }
                else
                {
                    // The grace runs from the first sweep that finds no charge can come, which is no earlier than the
                    // end itself.
                    sub.BuyerKeptUntil ??= now + BuyerGrace;
                    keep = now < sub.BuyerKeptUntil;
                }

                if (keep)
                {
                    sub.BuyerAddress ??= sub.BillingAddress;
                }
                else
                {
                    sub.BuyerName = null;
                    sub.BuyerAddress = null;
                    sub.BuyerKeptUntil = null;
                }
                sub.BillingAddress = null;
                sub.ConsentIp = null;
            }

            var changed = db.ChangeTracker.Entries().Count(e => e.State == EntityState.Modified);
            if (changed > 0) await db.SaveChangesAsync(ct);
            return changed;
        }
    }
}
