using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.AdminStats;

namespace garge_api.Services
{
    /// <summary>
    /// Hard-deletes soft-deleted (scrubbed) users once no legal basis remains to keep them. A deleted
    /// user's row is retained only for the Norwegian Bookkeeping Act (bokføringsloven §13): accounting
    /// records — orders, invoices, subscriptions — must be kept 5 years after the end of the accounting
    /// year of the last invoice. Once that window lapses (or the user never had an invoice), the user
    /// and that whole accounting trail are removed, satisfying GDPR storage limitation (Art 5(1)(e)).
    ///
    /// The aggregate stats history is unaffected: the daily stats service has already stored
    /// those users' days as anonymous per-day snapshots, which this job leaves untouched. Missing days
    /// are stored before purging as a safety net.
    /// </summary>
    public class DeletedUserPurgeService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<DeletedUserPurgeService> _logger;

        public DeletedUserPurgeService(IServiceScopeFactory scopeFactory, ILogger<DeletedUserPurgeService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                    // Freeze stats first so a purged user's days are preserved as anonymous snapshots.
                    await scope.ServiceProvider
                        .GetRequiredService<AppKitDailyStats<ApplicationDbContext, DailyStatSnapshot>>()
                        .FreezeMissingDaysAsync(db, stoppingToken);

                    // An order or subscription of a deleted account loses its buyer and address once no sale can come.
                    var cleared = await DeletedAccountErasure.SweepAsync(db, DateTime.UtcNow, stoppingToken);
                    if (cleared > 0)
                        _logger.LogInformation("Cleared the personal data of {Count} order(s) and subscription(s) of deleted users", cleared);

                    var orphans = await PurgeOrphanedDocumentsAsync(db, DateTime.UtcNow, stoppingToken);
                    if (orphans > 0)
                        _logger.LogInformation("Deleted {Count} credit note(s) and invoice(s) left by earlier purges", orphans);

                    var purged = await PurgeAsync(db, stoppingToken);
                    if (purged > 0)
                        _logger.LogInformation("Purged {Count} soft-deleted user(s) past their retention window", purged);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Deleted-user purge failed");
                }

                try { await Task.Delay(Interval, stoppingToken); }
                catch (TaskCanceledException) { break; }
            }
        }

        /// <summary>
        /// Hard-deletes every soft-deleted user whose retention window has lapsed, along with their
        /// orders, order items, invoices, subscriptions and profile. Each user commits independently in
        /// one SaveChanges; an unexpected failure (e.g. a missing FK case) propagates to the caller's
        /// logger after the users already purged are committed. Returns the number of users purged.
        /// </summary>
        public static async Task<int> PurgeAsync(ApplicationDbContext db, CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            var deletedUserIds = await db.Users
                .Where(u => u.IsDeleted)
                .Select(u => u.Id)
                .ToListAsync(ct);

            var purged = 0;
            foreach (var userId in deletedUserIds)
            {
                // A Vipps agreement still to be stopped keeps the account and its subscription, however long it takes,
                // so the charge scheduler keeps trying and a late activation or charge finds it. The admins are told
                // once by the scheduler.
                if (await db.Subscriptions.AnyAsync(s => s.UserId == userId && s.AgreementStopRequestedAt != null, ct)) continue;

                // A subscription that has not ended still has an agreement to stop. The charge scheduler stops it and
                // marks the agreement, which then holds the purge as above.
                if (await db.Subscriptions.AnyAsync(s => s.UserId == userId
                        && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Pending), ct)) continue;

                var orderIds = await db.Orders.Where(o => o.UserId == userId).Select(o => o.Id).ToListAsync(ct);
                var subIds = await db.Subscriptions.Where(s => s.UserId == userId).Select(s => s.Id).ToListAsync(ct);

                var documents = await DocumentsAsync(db, orderIds, subIds, ct);

                if (!IsRetentionExpired(documents.Select(d => d.IssuedAt).ToList(), now)) continue;

                await PurgeUserAsync(db, userId, documents.Select(d => d.Id).ToList(), orderIds, ct);
                purged++;
            }

            return purged;
        }

        /// <summary>
        /// A user may be purged once no invoice remains within bokføringsloven's 5-year window: kept
        /// through the end of the accounting year of the last invoice plus 5 years. No invoices ⇒ no
        /// accounting basis ⇒ eligible immediately.
        /// </summary>
        internal static bool IsRetentionExpired(IReadOnlyCollection<DateTime> invoiceDates, DateTime now)
        {
            if (invoiceDates.Count == 0) return true;
            // The year a document belongs to is the Norwegian date it shows, not the UTC one.
            var lastYear = LocalTime.Date(invoiceDates.Max()).Year;
            // Retained through 31 Dec of (lastYear + 5); deletable from 1 Jan of (lastYear + 6).
            return LocalTime.Date(now).Year >= lastYear + 6;
        }

        /// <summary>
        /// The sales documents of these orders and subscriptions: their invoices, then every credit note and new invoice
        /// made for one of them, which carry no order or subscription of their own. A new invoice can be credited or
        /// replaced in turn, so the chain is followed until nothing new turns up.
        /// </summary>
        private static async Task<List<(int Id, DateTime IssuedAt)>> DocumentsAsync(
            ApplicationDbContext db, List<int> orderIds, List<int> subIds, CancellationToken ct)
        {
            var documents = (await db.Invoices
                    .Where(i => (i.OrderId != null && orderIds.Contains(i.OrderId.Value))
                             || (i.SubscriptionId != null && subIds.Contains(i.SubscriptionId.Value)))
                    .Select(i => new { i.Id, i.IssuedAt })
                    .ToListAsync(ct))
                .Select(i => (i.Id, i.IssuedAt))
                .ToList();
            var next = documents.Select(d => d.Id).ToList();
            while (next.Count > 0)
            {
                var found = (await db.Invoices
                        .Where(i => (i.CreditsInvoiceId != null && next.Contains(i.CreditsInvoiceId.Value))
                                 || (i.ReplacesInvoiceId != null && next.Contains(i.ReplacesInvoiceId.Value)))
                        .Select(i => new { i.Id, i.IssuedAt })
                        .ToListAsync(ct))
                    .Select(i => (i.Id, i.IssuedAt))
                    .Where(d => documents.All(known => known.Id != d.Id))
                    .ToList();
                documents.AddRange(found);
                next = found.Select(d => d.Id).ToList();
            }
            return documents;
        }

        /// <summary>
        /// Deletes the credit notes and new invoices whose sale was purged before purges took them along, once their own
        /// retention window has passed. Returns how many were deleted.
        /// </summary>
        public static async Task<int> PurgeOrphanedDocumentsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct = default)
        {
            var linked = await db.Invoices
                .Where(i => i.CreditsInvoiceId != null || i.ReplacesInvoiceId != null)
                .Select(i => new { i.Id, Of = i.CreditsInvoiceId ?? i.ReplacesInvoiceId!.Value, i.IssuedAt })
                .ToListAsync(ct);
            if (linked.Count == 0) return 0;
            var ofIds = linked.Select(l => l.Of).Distinct().ToList();
            var existing = (await db.Invoices.Where(i => ofIds.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct)).ToHashSet();

            // An orphan is a document whose sale is gone, or one made for an orphan.
            var orphans = linked.Where(l => !existing.Contains(l.Of)).Select(l => l.Id).ToHashSet();
            for (var grown = true; grown;)
            {
                var more = linked.Where(l => orphans.Contains(l.Of) && !orphans.Contains(l.Id)).Select(l => l.Id).ToList();
                orphans.UnionWith(more);
                grown = more.Count > 0;
            }
            var expired = linked.Where(l => orphans.Contains(l.Id) && IsRetentionExpired([l.IssuedAt], now)).Select(l => l.Id).ToList();
            if (expired.Count == 0) return 0;

            db.Invoices.RemoveRange(await db.Invoices.Where(i => expired.Contains(i.Id)).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
            return expired.Count;
        }

        private static async Task PurgeUserAsync(
            ApplicationDbContext db, string userId, List<int> documentIds, List<int> orderIds, CancellationToken ct)
        {
            var user = await db.Users.FindAsync([userId], ct);
            if (user == null) return;

            // The documents point at each other by id only, with no foreign key, so they go in any order.
            db.Invoices.RemoveRange(db.Invoices.Where(i => documentIds.Contains(i.Id)));
            db.OrderItems.RemoveRange(db.OrderItems.Where(oi => orderIds.Contains(oi.OrderId)));
            db.Orders.RemoveRange(db.Orders.Where(o => o.UserId == userId));
            db.Subscriptions.RemoveRange(db.Subscriptions.Where(s => s.UserId == userId));
            db.UserProfiles.RemoveRange(db.UserProfiles.Where(p => p.Id == userId));

            // Removing the User cascades the Identity join rows (roles/claims/logins/tokens). All
            // removals commit in one SaveChanges, so the purge is atomic per user.
            db.Users.Remove(user);
            await db.SaveChangesAsync(ct);
        }
    }
}
