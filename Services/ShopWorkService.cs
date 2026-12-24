using garge_api.Models;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Options;
using System.Linq.Expressions;
using System.Threading.Channels;

namespace garge_api.Services
{
    public class ShopWorkOptions
    {
        /// <summary>How often the background work looks for due work when no webhook wakes it.</summary>
        public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(5);
    }

    /// <summary>
    /// Wakes the background work. A webhook nudges it after its commit and returns at once. Nudges that come while
    /// one is waiting are one wake, and the sweep finds every due job from the database.
    /// </summary>
    public sealed class ShopWorkSignal
    {
        private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        public void Nudge() => _channel.Writer.TryWrite(true);

        /// <summary>Waits for a nudge, or until <paramref name="timeout"/> has passed.</summary>
        public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(timeout);
            try { await _channel.Reader.ReadAsync(wait.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }

    /// <summary>
    /// The tries of one job, such as an email. Each try is claimed on its row first by raising an attempts counter
    /// from the value seen, so two instances or a retry never run the same try twice.
    /// </summary>
    internal static class WorkRetry
    {
        /// <summary>
        /// How many tries a job gets, the first one included. The email of a sales document has no such limit. It is
        /// tried until it is older than <see cref="InvoiceService.EmailRetryFor"/>.
        /// </summary>
        public const int MaxAttempts = 12;

        /// <summary>The wait after try <paramref name="attempts"/> before the next one: 1, 2, 4 minutes and so on, up to 6 hours.</summary>
        public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Max(0, attempts - 1)), 360));

        public static bool Due(int attempts, DateTime? attemptedAt, DateTime now) =>
            attempts < MaxAttempts && BackedOff(attempts, attemptedAt, now);

        /// <summary>Whether the wait after the last try has passed, however many tries there were.</summary>
        public static bool BackedOff(int attempts, DateTime? attemptedAt, DateTime now) =>
            attemptedAt == null || attemptedAt.Value + Backoff(attempts) <= now;

        /// <summary>
        /// Claims the next try of the row that <paramref name="match"/> finds, which has to check the attempts seen.
        /// On Postgres one conditional update claims it, so of two workers only the first gets it. The in-memory test
        /// provider has no bulk update, so there the row is checked and saved.
        /// </summary>
        public static async Task<bool> ClaimAsync<T>(ApplicationDbContext db, Expression<Func<T, bool>> match,
            Expression<Func<T, int>> attempts, Expression<Func<T, DateTime?>> attemptedAt, int attemptsSeen, CancellationToken ct)
            where T : class
        {
            var now = DateTime.UtcNow;
            if (db.Database.IsRelational())
                return await db.Set<T>().Where(match)
                    .ExecuteUpdateAsync(s => s.SetProperty(attempts, attemptsSeen + 1).SetProperty(attemptedAt, now), ct) == 1;
            var row = await db.Set<T>().Where(match).FirstOrDefaultAsync(ct);
            if (row == null) return false;
            db.Entry(row).Property(attempts).CurrentValue = attemptsSeen + 1;
            db.Entry(row).Property(attemptedAt).CurrentValue = now;
            await db.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>Sets one column on the rows <paramref name="match"/> finds, as one update on Postgres. Returns how many changed.</summary>
        public static async Task<int> SetAsync<T, TValue>(ApplicationDbContext db, Expression<Func<T, bool>> match,
            Expression<Func<T, TValue>> column, TValue value, CancellationToken ct)
            where T : class
        {
            if (db.Database.IsRelational())
                return await db.Set<T>().Where(match).ExecuteUpdateAsync(s => s.SetProperty(column, value), ct);
            var rows = await db.Set<T>().Where(match).ToListAsync(ct);
            foreach (var row in rows) db.Entry(row).Property(column).CurrentValue = value;
            await db.SaveChangesAsync(ct);
            return rows.Count;
        }
    }

    /// <summary>The email a counted failed charge owes the subscriber, sent by the background work.</summary>
    public static class SubscriptionChargeNotices
    {
        /// <summary>
        /// Owes <paramref name="notice"/> with no tries yet, as a new generation. The columns are written even when they
        /// hold these values already, so a try claimed for an earlier notice can never clear this one. The caller saves.
        /// </summary>
        public static void Owe(ApplicationDbContext db, Subscription subscription, SubscriptionChargeNotice notice)
        {
            subscription.ChargeNotice = notice;
            subscription.ChargeNoticeAttempts = 0;
            subscription.ChargeNoticeAttemptedAt = null;
            subscription.ChargeNoticeGeneration++;
            var entry = db.Entry(subscription);
            entry.Property(s => s.ChargeNotice).IsModified = true;
            entry.Property(s => s.ChargeNoticeAttempts).IsModified = true;
            entry.Property(s => s.ChargeNoticeAttemptedAt).IsModified = true;
        }
    }

    /// <summary>
    /// The shop and subscription work that follows a payment: order confirmations, invoices, credit notes and the
    /// subscription emails. Each run finds the due jobs in the database and runs each in a scope of its own, so work
    /// a crash or a failed try left behind is done on a later run.
    /// </summary>
    public class ShopWork(IServiceScopeFactory scopes, ILogger<ShopWork> logger)
    {
        /// <summary>Runs every due job once. Returns how many were done.</summary>
        public async Task<int> RunAsync(CancellationToken ct)
        {
            var done = 0;
            done += await EachAsync("order confirmation", ConfirmationsDueAsync,
                (sp, o) => sp.GetRequiredService<IOrderEmailService>().TrySendOrderConfirmedAsync(o.Id, o.Attempts, ct), ct);
            done += await EachAsync("invoice of paid order", UninvoicedOrdersAsync,
                async (sp, id) => await sp.GetRequiredService<IInvoiceService>().GenerateAndStoreAsync(id) > 0, ct);
            done += await OnceAsync("invoice retry",
                sp => sp.GetRequiredService<IInvoiceService>().RetryMissingPdfsAsync(ct), ct);
            done += await EachAsync("subscription activation email", ActivationsDueAsync,
                (sp, s) => sp.GetRequiredService<ISubscriptionEmailService>().TrySendActivatedAsync(s.Id, s.Attempts, ct), ct);
            done += await EachAsync("subscription charge email", ChargeNoticesDueAsync,
                (sp, s) => sp.GetRequiredService<ISubscriptionEmailService>().TrySendChargeNoticeAsync(s.Id, s.Notice, s.Generation, s.Attempts, ct), ct);
            await OnceAsync("give-up check", sp => AdminAlerts.AddGiveUpsAsync(sp.GetRequiredService<ApplicationDbContext>(), logger, ct), ct);
            done += await EachAsync("admin alert", AlertsDueAsync, (sp, a) => AdminAlerts.TrySendAsync(sp, a.Key, a.Attempts, ct), ct);
            return done;
        }

        private record Due(int Id, int Attempts);

        private record NoticeDue(int Id, SubscriptionChargeNotice Notice, int Generation, int Attempts);

        private record AlertDue(string Key, int Attempts);

        private async Task<int> EachAsync<T>(string what, Func<ApplicationDbContext, CancellationToken, Task<List<T>>> due,
            Func<IServiceProvider, T, Task<bool>> run, CancellationToken ct)
        {
            List<T> jobs;
            using (var scope = scopes.CreateScope())
                jobs = await due(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), ct);

            var done = 0;
            foreach (var job in jobs)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var scope = scopes.CreateScope();
                    if (await run(scope.ServiceProvider, job)) done++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "The {What} {Job} failed, it is tried again later", what, job);
                }
            }
            return done;
        }

        private async Task<int> OnceAsync(string what, Func<IServiceProvider, Task<int>> run, CancellationToken ct)
        {
            try
            {
                using var scope = scopes.CreateScope();
                return await run(scope.ServiceProvider);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The {What} failed, it is tried again later", what);
                return 0;
            }
        }

        private static async Task<List<Due>> ConfirmationsDueAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var orders = await db.Orders.AsNoTracking()
                .Where(o => (o.Status == OrderStatus.Reserved || o.Status == OrderStatus.Paid)
                    && o.ConfirmationSentAt == null && o.ConfirmationAttempts < WorkRetry.MaxAttempts
                    && !db.Users.Any(u => u.Id == o.UserId && u.IsDeleted))
                .Select(o => new { o.Id, o.ConfirmationAttempts, o.ConfirmationAttemptedAt })
                .ToListAsync(ct);
            return orders.Where(o => WorkRetry.Due(o.ConfirmationAttempts, o.ConfirmationAttemptedAt, now))
                .Select(o => new Due(o.Id, o.ConfirmationAttempts)).ToList();
        }

        // A paid order whose invoice was never made, such as when the instance stopped after the capture was saved.
        private static Task<List<int>> UninvoicedOrdersAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var since = DateTime.UtcNow - InvoiceService.EmailRetryFor;
            return db.Orders.AsNoTracking()
                .Where(o => o.Status == OrderStatus.Paid && o.UpdatedAt >= since && !db.Invoices.Any(i => i.OrderId == o.Id))
                .Select(o => o.Id)
                .ToListAsync(ct);
        }

        private static async Task<List<Due>> ActivationsDueAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var subscriptions = await db.Subscriptions.AsNoTracking()
                .Where(s => s.Status == SubscriptionStatus.Active && s.ActivationEmailedAt == null
                    && s.ActivationEmailAttempts < WorkRetry.MaxAttempts
                    && !db.Users.Any(u => u.Id == s.UserId && u.IsDeleted))
                .Select(s => new { s.Id, s.ActivationEmailAttempts, s.ActivationEmailAttemptedAt })
                .ToListAsync(ct);
            return subscriptions.Where(s => WorkRetry.Due(s.ActivationEmailAttempts, s.ActivationEmailAttemptedAt, now))
                .Select(s => new Due(s.Id, s.ActivationEmailAttempts)).ToList();
        }

        private static async Task<List<NoticeDue>> ChargeNoticesDueAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var subscriptions = await db.Subscriptions.AsNoTracking()
                .Where(s => (s.ChargeNotice == SubscriptionChargeNotice.StoppedForNonPayment
                        || (s.ChargeNotice == SubscriptionChargeNotice.ChargeFailed && s.Status == SubscriptionStatus.Active))
                    && s.ChargeNoticeAttempts < WorkRetry.MaxAttempts
                    && !db.Users.Any(u => u.Id == s.UserId && u.IsDeleted))
                .Select(s => new { s.Id, s.ChargeNotice, s.ChargeNoticeGeneration, s.ChargeNoticeAttempts, s.ChargeNoticeAttemptedAt })
                .ToListAsync(ct);
            return subscriptions.Where(s => WorkRetry.Due(s.ChargeNoticeAttempts, s.ChargeNoticeAttemptedAt, now))
                .Select(s => new NoticeDue(s.Id, s.ChargeNotice, s.ChargeNoticeGeneration, s.ChargeNoticeAttempts)).ToList();
        }

        private static async Task<List<AlertDue>> AlertsDueAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var alerts = await db.AdminAlerts.AsNoTracking()
                .Where(a => a.SentAt == null && a.Attempts < WorkRetry.MaxAttempts)
                .Select(a => new { a.Key, a.Attempts, a.AttemptedAt })
                .ToListAsync(ct);
            return alerts.Where(a => WorkRetry.Due(a.Attempts, a.AttemptedAt, now)).Select(a => new AlertDue(a.Key, a.Attempts)).ToList();
        }
    }

    /// <summary>Runs <see cref="ShopWork"/> when a webhook nudges it, and on a sweep every few minutes.</summary>
    public class ShopWorkService(ShopWork work, ShopWorkSignal signal, IOptions<ShopWorkOptions> options, ILogger<ShopWorkService> logger)
        : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var done = await work.RunAsync(stoppingToken);
                    if (done > 0) logger.LogInformation("Shop background work did {Count} jobs", done);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Shop background work failed, it runs again on the next sweep");
                }
                await signal.WaitAsync(options.Value.SweepInterval, stoppingToken);
            }
        }
    }
}
