using garge_api.Models;
using garge_api.Models.Shop;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace garge_api.Services
{
    /// <summary>
    /// Clears the shipping address of a deleted account's orders once they are finished. An open order keeps it, since
    /// the goods may still have to ship. Its invoice keeps the address it was issued with.
    /// </summary>
    public static class OrderAddressErasure
    {
        /// <summary>Shipped, or ended without anything left to ship.</summary>
        public static readonly Expression<Func<Order, bool>> IsFinished = o =>
            o.ShippedAt != null
            || o.Status == OrderStatus.Refunded
            || o.Status == OrderStatus.Cancelled
            || o.Status == OrderStatus.Failed;

        private static readonly Func<Order, bool> IsFinishedCompiled = IsFinished.Compile();

        /// <summary>True when an address for this order would bring back one the erasure cleared.</summary>
        public static Task<bool> AddressErasedAsync(ApplicationDbContext db, Order order, CancellationToken ct) =>
            IsFinishedCompiled(order)
                ? db.Users.AnyAsync(u => u.Id == order.UserId && u.IsDeleted, ct)
                : Task.FromResult(false);

        /// <summary>Clears the address of the finished orders among <paramref name="orders"/>. The caller saves.</summary>
        public static async Task<int> ClearFinishedAsync(IQueryable<Order> orders, CancellationToken ct)
        {
            var finished = await orders.Where(IsFinished).Where(o => o.ShippingAddress != null).ToListAsync(ct);
            foreach (var order in finished)
                order.ShippingAddress = null;
            return finished.Count;
        }

        /// <summary>Clears the address of every deleted account's orders that finished since the account was deleted.</summary>
        public static async Task<int> SweepAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var cleared = await ClearFinishedAsync(db.Orders.Where(o => db.Users.Any(u => u.Id == o.UserId && u.IsDeleted)), ct);
            if (cleared > 0) await db.SaveChangesAsync(ct);
            return cleared;
        }
    }
}
