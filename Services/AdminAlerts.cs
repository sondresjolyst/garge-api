using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Services
{
    /// <summary>
    /// Saves messages to the admins as <see cref="AdminAlert"/> rows and sends them from the background work, so each
    /// goes out once, also after a crash. Also finds the jobs the background work gave up on.
    /// </summary>
    public static class AdminAlerts
    {
        private const string GaveUpTitle = "Garge could not finish a shop task";

        /// <summary>Adds an alert to the context. The caller saves it with its own changes.</summary>
        public static void Add(ApplicationDbContext db, string key, string title, string message, int? agreementOfSubscriptionId = null) =>
            db.AdminAlerts.Add(new AdminAlert { Key = key, Title = title, Message = message, AgreementOfSubscriptionId = agreementOfSubscriptionId });

        /// <summary>
        /// Saves an alert for each job the background work gave up on that has none yet, and logs a warning for it.
        /// Returns how many were added.
        /// </summary>
        public static async Task<int> AddGiveUpsAsync(ApplicationDbContext db, ILogger logger, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var since = now - InvoiceService.EmailRetryFor;
            var max = WorkRetry.MaxAttempts;
            var found = new List<(string Key, string Message)>();

            foreach (var id in await db.Orders.AsNoTracking()
                         .Where(o => (o.Status == OrderStatus.Reserved || o.Status == OrderStatus.Paid) && o.ConfirmationSentAt == null
                             && o.ConfirmationAttempts >= max && !db.Users.Any(u => u.Id == o.UserId && u.IsDeleted))
                         .Select(o => o.Id).ToListAsync(ct))
                found.Add(($"gave-up:confirmation:{id}", $"The order confirmation of order #{id} was not sent after {max} tries. Send it by hand."));

            // A sale without an invoice is reported once it is a week old. Older ones are left out, so an old gap is not
            // reported again and again.
            foreach (var id in await db.Orders.AsNoTracking()
                         .Where(o => o.Status == OrderStatus.Paid && o.UpdatedAt < since && o.UpdatedAt >= since.AddDays(-30)
                             && !db.Invoices.Any(i => i.OrderId == o.Id))
                         .Select(o => o.Id).ToListAsync(ct))
                found.Add(($"gave-up:uninvoiced:{id}", $"Order #{id} is paid but still has no invoice after {InvoiceService.EmailRetryFor.Days} days. Make it from the order in admin."));

            foreach (var id in await db.Subscriptions.AsNoTracking()
                         .Where(s => s.Status == SubscriptionStatus.Active && s.ActivationEmailedAt == null && s.ActivationEmailAttempts >= max
                             && !db.Users.Any(u => u.Id == s.UserId && u.IsDeleted))
                         .Select(s => s.Id).ToListAsync(ct))
                found.Add(($"gave-up:activation:{id}", $"The activation email of subscription #{id} was not sent after {max} tries. Send it by hand."));

            foreach (var s in await db.Subscriptions.AsNoTracking()
                         .Where(s => s.ChargeNotice != SubscriptionChargeNotice.None && s.ChargeNoticeAttempts >= max
                             && !db.Users.Any(u => u.Id == s.UserId && u.IsDeleted))
                         .Select(s => new { s.Id, s.ChargeNotice, s.ChargeNoticeGeneration }).ToListAsync(ct))
                found.Add(($"gave-up:charge-notice:{s.Id}:{s.ChargeNoticeGeneration}",
                    $"The {(s.ChargeNotice == SubscriptionChargeNotice.StoppedForNonPayment ? "stopped for non-payment" : "payment failed")} email of subscription #{s.Id} was not sent after {max} tries. Send it by hand."));

            // Documents a deleted account or a buyer without email is never sent have no tries, so they are left out.
            foreach (var id in await db.Invoices.AsNoTracking()
                         .Where(i => i.PdfData.Length > 0 && i.EmailedAt == null && i.CreditsInvoiceId == null && i.ReplacesInvoiceId == null
                             && i.EmailAttempts > 0 && i.IssuedAt < since)
                         .Select(i => i.Id).ToListAsync(ct))
                found.Add(($"gave-up:invoice-email:{id}", $"Invoice #{id:D4} was not emailed to the buyer within {InvoiceService.EmailRetryFor.Days} days. Send it by hand."));

            // A sale whose PDF never rendered within the week. Older ones are left out, as for sales without an invoice.
            foreach (var id in await db.Invoices.AsNoTracking()
                         .Where(i => i.PdfData.Length == 0 && i.CreditsInvoiceId == null && i.ReplacesInvoiceId == null
                             && i.PdfAttemptedAt != null && i.IssuedAt < since && i.IssuedAt >= since.AddDays(-30))
                         .Select(i => i.Id).ToListAsync(ct))
                found.Add(($"gave-up:invoice-pdf:{id}", $"The PDF of invoice #{id:D4} could not be made within {InvoiceService.EmailRetryFor.Days} days. Make it again from the order in admin, or by hand for a subscription charge."));

            foreach (var id in await db.Invoices.AsNoTracking()
                         .Where(i => i.ForRefund && (i.PdfData.Length == 0 || i.EmailedAt == null) && i.IssuedAt < since
                             && (i.EmailAttempts > 0 || i.PdfAttemptedAt != null))
                         .Select(i => i.Id).ToListAsync(ct))
                found.Add(($"gave-up:credit-note:{id}", $"Credit note #{id:D4} for a refund was not made and emailed to the buyer within {InvoiceService.EmailRetryFor.Days} days. Send it by hand."));

            foreach (var id in await db.Invoices.AsNoTracking()
                         .Where(i => i.VatCorrectedAt != null && i.VatCorrectionEmailedAt == null && i.VatCorrectedAt < since)
                         .Select(i => i.Id).ToListAsync(ct))
                found.Add(($"gave-up:vat-correction:{id}", $"The VAT correction of invoice #{id:D4} was not emailed to the buyer within {InvoiceService.EmailRetryFor.Days} days. Send it by hand."));

            if (found.Count == 0) return 0;
            var keys = found.Select(f => f.Key).ToList();
            var known = (await db.AdminAlerts.AsNoTracking().Where(a => keys.Contains(a.Key)).Select(a => a.Key).ToListAsync(ct)).ToHashSet();
            var added = 0;
            foreach (var (key, message) in found.Where(f => !known.Contains(f.Key)))
            {
                logger.LogWarning("Shop background work gave up on {Key}: {Message}", key, message);
                Add(db, key, GaveUpTitle, message);
                added++;
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Another instance saved the same alerts first. The next run adds whatever is still missing.
                return 0;
            }
            return added;
        }

        /// <summary>
        /// Tries once to send alert <paramref name="key"/> to the admins, while it is unsent and has had
        /// <paramref name="attemptsSeen"/> tries. The try is claimed on the alert first. Returns true when it is done.
        /// </summary>
        public static async Task<bool> TrySendAsync(IServiceProvider services, string key, int attemptsSeen, CancellationToken ct)
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            var logger = services.GetRequiredService<ILogger<AdminAlert>>();
            if (!await WorkRetry.ClaimAsync<AdminAlert>(db, a => a.Key == key && a.SentAt == null && a.Attempts == attemptsSeen,
                    a => a.Attempts, a => a.AttemptedAt, attemptsSeen, ct))
                return false;
            var alert = await db.AdminAlerts.AsNoTracking().FirstAsync(a => a.Key == key, ct);

            // An activation after a stop that went through needs no one. The alert goes out when the agreement is
            // active at Vipps, or cannot be read.
            if (alert.AgreementOfSubscriptionId is { } subscriptionId
                && await db.Subscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == subscriptionId, ct) is { } subscription)
            {
                try
                {
                    var status = (await services.GetRequiredService<IVippsService>().GetAgreementAsync(subscription.VippsAgreementId, subscription.IsTest))?.Status;
                    if (status is not null and not "ACTIVE")
                    {
                        await WorkRetry.SetAsync<AdminAlert, DateTime?>(db, a => a.Key == key, a => a.SentAt, DateTime.UtcNow, CancellationToken.None);
                        return true;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Reading the agreement of stopped subscription {SubscriptionId} failed", subscriptionId);
                }
            }

            if (!await services.GetRequiredService<ISecurityNotifier>().NotifyAdminsAsync(db, alert.Title, alert.Message, $"garge-{key}", ct))
            {
                if (attemptsSeen + 1 >= WorkRetry.MaxAttempts)
                    logger.LogError("The admin alert {Key} reached no admin on its last try: {Message}", key, alert.Message);
                else
                    logger.LogError("The admin alert {Key} reached no admin, it is tried again later", key);
                return false;
            }
            await WorkRetry.SetAsync<AdminAlert, DateTime?>(db, a => a.Key == key, a => a.SentAt, DateTime.UtcNow, CancellationToken.None);
            return true;
        }
    }
}
