using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SjolystInnovation.AppKit.Vipps;

namespace garge_api.Services
{
    public class SubscriptionChargeSchedulerService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly VippsSettings _vippsOpts;
        private readonly ILogger<SubscriptionChargeSchedulerService> _logger;
        private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
        private static readonly TimeSpan SkippedRetry = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan Lookahead = TimeSpan.FromDays(7);
        // The retryDays sent with each charge: the default of VippsCreateChargeRequest.RetryDays in
        // SjolystInnovation.AppKit.Vipps, which VippsService leaves as it is. The library has no public constant for it.
        private const int ChargeRetryDays = 5;

        public SubscriptionChargeSchedulerService(
            IServiceScopeFactory scopeFactory,
            IOptions<VippsSettings> vippsOpts,
            ILogger<SubscriptionChargeSchedulerService> logger)
        {
            _scopeFactory = scopeFactory;
            _vippsOpts = vippsOpts.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var swept = await ScheduleDueChargesAsync(stoppingToken);
                // The instance sweeping now may be the one a deploy stops, so a skipped sweep is tried again soon.
                await Task.Delay(swept ? Interval : SkippedRetry, stoppingToken);
            }
        }

        /// <summary>Runs one sweep. Returns false when another instance was running one, so this one skipped.</summary>
        internal async Task<bool> ScheduleDueChargesAsync(CancellationToken stoppingToken)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var vipps = scope.ServiceProvider.GetRequiredService<IVippsService>();
                var notifier = scope.ServiceProvider.GetRequiredService<ISecurityNotifier>();

                await using var held = await JobLock.TryTakeAsync(db, JobLock.ChargeSchedulerKey, _logger, stoppingToken);
                if (held == null)
                {
                    _logger.LogInformation("ChargeScheduler: skipped, another instance is running the sweep");
                    return false;
                }

                var cutoff = DateTime.UtcNow + Lookahead;

                // A subscription still open after its account is deleted is stopped here, and its agreement is stopped
                // below with the others.
                foreach (var sub in await SubscriptionAgreementStops.StopOpenOfDeletedAccountsAsync(db, stoppingToken))
                    _logger.LogWarning("ChargeScheduler: stopped subscription {SubId}, its account is deleted", sub.Id);

                var stops = await SubscriptionAgreementStops.PendingAsync(db, stoppingToken);
                // A new subscription has no agreement id until Vipps answers its create call, so its alert waits a little.
                var createAnsweredBefore = DateTime.UtcNow - SubscriptionAgreementStops.CreateAnswerGrace;
                foreach (var sub in stops.Where(s => !_vippsOpts.IsConfigured(s.IsTest)
                                                     && !(string.IsNullOrEmpty(s.VippsAgreementId) && s.CreatedAt >= createAnsweredBefore)))
                    await AlertStopOnceAsync(notifier, db, sub,
                        $"Subscription #{sub.Id} is stopped, but its Vipps agreement is in the {(sub.IsTest ? "test" : "production")} environment, which has no credentials here. Stop it in the Vipps portal.",
                        stoppingToken);
                foreach (var sub in stops.Where(s => string.IsNullOrEmpty(s.VippsAgreementId) && s.CreatedAt < createAnsweredBefore
                                                     && _vippsOpts.IsConfigured(s.IsTest)))
                    await AlertStopOnceAsync(notifier, db, sub,
                        $"Subscription #{sub.Id} is stopped, but it has no Vipps agreement id, and Vipps may have created its agreement. Look in the Vipps portal for an agreement created around {LocalTime.Format(sub.CreatedAt, "yyyy-MM-dd HH:mm")} and stop it. If Vipps answered, the API log names the agreement and says whether it is already stopped.",
                        stoppingToken);
                await SubscriptionAgreementStops.StopAsync(db, vipps, _vippsOpts, stops, _logger, stoppingToken);
                var failingSince = DateTime.UtcNow - SubscriptionAgreementStops.StopFailingAlertAfter;
                foreach (var sub in stops.Where(s => s.AgreementStopRequestedAt < failingSince && _vippsOpts.IsConfigured(s.IsTest)))
                    await AlertStopOnceAsync(notifier, db, sub,
                        $"Subscription #{sub.Id} is stopped, but stopping its Vipps agreement has failed since {LocalTime.Format(sub.AgreementStopRequestedAt!.Value, "yyyy-MM-dd")}. It is tried again every day. Check the log and the agreement in the Vipps portal.",
                        stoppingToken);

                var due = await DueAsync(db, cutoff, stoppingToken);

                var dueIds = due.Select(s => s.Id).ToList();
                var notices = await db.PriceChangeNotices
                    .Include(n => n.PriceChange)
                    .Where(n => dueIds.Contains(n.SubscriptionId) && n.AppliedAt == null && n.EffectiveFrom != null)
                    .ToListAsync(stoppingToken);

                foreach (var sub in due)
                {
                    // The list was read before the Vipps calls of earlier subscriptions. A deletion or a cancel
                    // may have stopped this one since, or deleted its account.
                    await db.Entry(sub).ReloadAsync(stoppingToken);
                    if (sub.Status != SubscriptionStatus.Active || sub.FailedChargeAttempts >= SubscriptionCharges.MaxAttempts) continue;
                    if (sub.Product == null || !sub.NextChargeDate.HasValue) continue;
                    if (await db.Users.AnyAsync(u => u.Id == sub.UserId && u.IsDeleted, stoppingToken)) continue;
                    if (!_vippsOpts.IsConfigured(sub.IsTest))
                    {
                        _logger.LogWarning("ChargeScheduler: subscription {SubId} is in the {Environment} environment, which has no Vipps credentials",
                            sub.Id, sub.IsTest ? "test" : "production");
                        continue;
                    }

                    var dueDate = sub.NextChargeDate.Value;
                    // A failed attempt needs a new charge with its own key. Reusing a key returns the failed charge.
                    var key = SubscriptionCharges.Key(sub.Id, dueDate, sub.FailedChargeAttempts);
                    if (sub.LastChargeKey == key)
                    {
                        await CheckQuietChargeAsync(vipps, notifier, db, sub, key, dueDate, stoppingToken);
                        continue;
                    }
                    var amountInOre = SubscriptionPricing.UnitPriceFor(sub, notices, dueDate) * sub.Quantity;
                    try
                    {
                        await vipps.CreateChargeAsync(
                            sub.VippsAgreementId,
                            amountInOre,
                            dueDate,
                            sub.Product.Name,
                            idempotencyKey: key,
                            isTest: sub.IsTest);
                        sub.LastChargeKey = key;
                        await db.SaveChangesAsync(stoppingToken);

                        _logger.LogInformation("ChargeScheduler: posted charge {ChargeKey} for subscription {SubId} amount {Amount} due {DueDate}",
                            key, sub.Id, amountInOre, dueDate);
                    }
                    catch (Exception ex) when (IsChargeRefusal(ex))
                    {
                        // A 400 or 404 can come from the access token or from the request as well as from the agreement,
                        // so the agreement decides. One that has ended can never be charged, and the subscription stops
                        // at once. Otherwise nothing is counted and the key stays, so the period is never charged twice.
                        // An agreement Vipps does not know is not taken as ended, since the call may have gone to the
                        // wrong environment.
                        var ended = await SubscriptionAgreementStops.EndedStatusAsync(vipps, sub, _logger);
                        if (ended is "STOPPED" or "EXPIRED")
                        {
                            sub.Status = SubscriptionStatus.Stopped;
                            sub.UpdatedAt = DateTime.UtcNow;
                            await db.SaveChangesAsync(stoppingToken);
                            _logger.LogWarning(ex, "ChargeScheduler: stopped subscription {SubId}, its Vipps agreement is {Status}", sub.Id, ended);
                            await AlertAdminsAsync(notifier, db, sub, "agreement-ended", key, amountInOre, dueDate,
                                $"Its agreement is {ended} at Vipps, so the subscription is stopped.", stoppingToken);
                        }
                        else if (UnknownForLong(ended, dueDate))
                        {
                            await StopUnknownAsync(notifier, db, sub, key, dueDate, stoppingToken);
                        }
                        else
                        {
                            _logger.LogError(ex, "ChargeScheduler: Vipps refused the charge for subscription {SubId} due {DueDate}, its agreement is {Status}",
                                sub.Id, dueDate, ended ?? "not known to have ended");
                            var agreement = ended == "UNKNOWN"
                                ? "Vipps does not know its agreement, which can mean the call went to the wrong environment"
                                : "Its agreement has not ended at Vipps";
                            await AlertAdminsAsync(notifier, db, sub, "refused", key, amountInOre, dueDate,
                                $"{agreement}, so it is not counted against the subscriber and the same charge is tried again with the next daily run. Check the error in the log and the agreement in the Vipps portal.",
                                stoppingToken);
                        }
                    }
                    catch (Exception ex)
                    {
                        // The charge may have reached Vipps, or the fault is ours, such as credentials Vipps does not
                        // accept. It is not counted, and the next run posts it again with the same key.
                        _logger.LogError(ex, "ChargeScheduler: failed to post charge for subscription {SubId} due {DueDate}",
                            sub.Id, dueDate);
                        await AlertAdminsAsync(notifier, db, sub, "failed", key, amountInOre, dueDate,
                            "It is tried again with the next daily run. Check the agreement in the Vipps portal if it keeps failing.",
                            stoppingToken);
                    }

                    // An account deleted while the charge was posted has its agreement stopped at once. Vipps cancels
                    // the pending and due charges of an agreement it stops.
                    if (sub.LastChargeKey == key && await db.Users.AnyAsync(u => u.Id == sub.UserId && u.IsDeleted, stoppingToken))
                    {
                        SubscriptionAgreementStops.MarkStopped(sub, DateTime.UtcNow);
                        await db.SaveChangesAsync(stoppingToken);
                        _logger.LogWarning("ChargeScheduler: stopped subscription {SubId}, its account was deleted while its charge was posted", sub.Id);
                        await SubscriptionAgreementStops.StopAsync(db, vipps, _vippsOpts, [sub], _logger, stoppingToken);
                    }
                }

                // Subscriptions that reached the attempt limit through charges that failed at Vipps.
                await StopUnpaidAsync(db, vipps, stoppingToken);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ChargeScheduler: unexpected error during sweep.");
            }
            return true;
        }

        // Every active subscription is charged in the environment it was created in, whatever the current test mode.
        internal static Task<List<Subscription>> DueAsync(ApplicationDbContext db, DateTime cutoff, CancellationToken ct) =>
            db.Subscriptions
                .Include(s => s.Product)
                .Where(s => s.Status == SubscriptionStatus.Active
                            && s.FailedChargeAttempts < SubscriptionCharges.MaxAttempts
                            && s.NextChargeDate != null
                            && s.NextChargeDate <= cutoff
                            && s.Product != null
                            // An account that is deleted is never charged.
                            && !db.Users.Any(u => u.Id == s.UserId && u.IsDeleted))
                .ToListAsync(ct);

        // Tells the admins, so a charge Vipps does not take is not only in the log. Each kind of failure is reported
        // once for each charge key, so a failure that keeps coming back is not reported again with every run.
        private Task AlertAdminsAsync(ISecurityNotifier notifier, ApplicationDbContext db, Subscription sub,
            string kind, string key, int amountInOre, DateTime dueDate, string next, CancellationToken ct) =>
            AlertOnceAsync(notifier, db, $"{kind}:{key}", "Vipps refused a charge",
                $"Vipps did not take the charge of {MoneyFormat.Nok(amountInOre)} kr due {LocalTime.Format(dueDate, "yyyy-MM-dd")} for subscription #{sub.Id} ({sub.Product?.Name}). {next}",
                $"garge-charge-refused-{sub.Id}", sub.Id, ct);

        // Tells the admins that a marked agreement cannot be stopped from here. The time it reached an admin is saved,
        // so they are told once for each mark, across restarts. One time serves every kind of stop alert: a mark gets
        // the kind that fits its environment and agreement id, which do not change while it is set.
        private async Task AlertStopOnceAsync(ISecurityNotifier notifier, ApplicationDbContext db, Subscription sub, string message, CancellationToken ct)
        {
            if (sub.AgreementStopAlertedAt != null) return;
            try
            {
                if (await notifier.NotifyAdminsAsync(db, "A Vipps agreement cannot be stopped", message, $"garge-stop-{sub.Id}", ct))
                {
                    sub.AgreementStopAlertedAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                }
                else
                    _logger.LogError("ChargeScheduler: the alert for subscription {SubId} reached no admin", sub.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ChargeScheduler: could not tell the admins about subscription {SubId}", sub.Id);
            }
        }

        // Sends the alert unless one with this key already reached an admin. One that reached nobody is sent again. The
        // key is saved as a sent admin alert, so a failure that keeps coming back is reported once, also after a restart.
        private async Task AlertOnceAsync(ISecurityNotifier notifier, ApplicationDbContext db, string alertKey,
            string title, string message, string tag, int subscriptionId, CancellationToken ct)
        {
            var key = $"charge-alert:{alertKey}";
            try
            {
                if (await db.AdminAlerts.AnyAsync(a => a.Key == key, ct)) return;
                if (await notifier.NotifyAdminsAsync(db, title, message, tag, ct))
                {
                    var now = DateTime.UtcNow;
                    var sent = db.AdminAlerts.Add(new AdminAlert { Key = key, Title = title, Message = message, Attempts = 1, AttemptedAt = now, SentAt = now });
                    try
                    {
                        // Saved even while the instance stops, so the next one does not send it again.
                        await db.SaveChangesAsync(CancellationToken.None);
                    }
                    catch
                    {
                        sent.State = EntityState.Detached;
                        throw;
                    }
                }
                else
                    _logger.LogError("ChargeScheduler: the alert for subscription {SubId} reached no admin", subscriptionId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ChargeScheduler: could not tell the admins about subscription {SubId}", subscriptionId);
            }
        }

        // A 400 or a 404 may mean the agreement has ended, which the agreement itself then has to confirm. A 401 or a
        // 403 means credentials or merchant settings Vipps does not accept, which the subscriber is never stopped for.
        internal static bool IsChargeRefusal(Exception ex) =>
            ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotFound }
            && ex is not VippsAccessTokenException;

        // A posted charge is captured or fails by its due date plus its retry days, and a webhook says which. When
        // neither came two days after that, the agreement may have been stopped with its webhook lost. The posted
        // key then holds the subscription forever, so an agreement that has ended stops the subscription here. An
        // agreement that has not ended is reported once, so a charge that never gets a webhook is seen.
        private async Task CheckQuietChargeAsync(IVippsService vipps, ISecurityNotifier notifier, ApplicationDbContext db,
            Subscription sub, string key, DateTime dueDate, CancellationToken ct)
        {
            if (dueDate.AddDays(ChargeRetryDays + 2) > DateTime.UtcNow) return;
            var ended = await SubscriptionAgreementStops.EndedStatusAsync(vipps, sub, _logger);
            if (ended is not ("STOPPED" or "EXPIRED" or "UNKNOWN"))
            {
                await AlertOnceAsync(notifier, db, $"quiet-open:{key}", "A charge got no answer from Vipps",
                    $"Subscription #{sub.Id} ({sub.Product?.Name}) had a charge due {LocalTime.Format(dueDate, "yyyy-MM-dd")} that Vipps never reported as captured or failed, and Vipps does not report its agreement as ended. Check the charge in the Vipps portal.",
                    $"garge-quiet-open-{sub.Id}", sub.Id, ct);
                return;
            }
            sub.Status = SubscriptionStatus.Stopped;
            sub.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("ChargeScheduler: stopped subscription {SubId}, its posted charge got no answer and its Vipps agreement is {Status}", sub.Id, ended);
            await AlertOnceAsync(notifier, db, $"quiet-ended:{key}", "A subscription was stopped",
                $"Subscription #{sub.Id} ({sub.Product?.Name}) had a charge due {LocalTime.Format(dueDate, "yyyy-MM-dd")} that Vipps never reported on, and its agreement is {ended} at Vipps, so the subscription is stopped.",
                $"garge-quiet-ended-{sub.Id}", sub.Id, ct);
        }

        // An agreement Vipps keeps calling unknown is never charged. Once a charge due on that date would have been
        // settled, the subscription stops here instead of being tried for good.
        private static bool UnknownForLong(string? ended, DateTime dueDate) =>
            ended == "UNKNOWN" && dueDate.AddDays(ChargeRetryDays + 2) < DateTime.UtcNow;

        private async Task StopUnknownAsync(ISecurityNotifier notifier, ApplicationDbContext db, Subscription sub, string key,
            DateTime dueDate, CancellationToken ct)
        {
            sub.Status = SubscriptionStatus.Stopped;
            sub.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("ChargeScheduler: stopped subscription {SubId}, Vipps has not known its agreement since its charge due {DueDate}", sub.Id, dueDate);
            await AlertOnceAsync(notifier, db, $"agreement-unknown:{key}", "A subscription was stopped",
                $"Subscription #{sub.Id} ({sub.Product?.Name}) is stopped, because Vipps has not known its agreement since its charge due {LocalTime.Format(dueDate, "yyyy-MM-dd")}. Check the agreement in the Vipps portal.",
                $"garge-agreement-unknown-{sub.Id}", sub.Id, ct);
        }

        // Active subscriptions whose last charge attempt failed, where the webhook could not cancel the agreement.
        private async Task StopUnpaidAsync(ApplicationDbContext db, IVippsService vipps, CancellationToken stoppingToken)
        {
            var unpaid = await db.Subscriptions
                .Where(s => s.Status == SubscriptionStatus.Active && s.FailedChargeAttempts >= SubscriptionCharges.MaxAttempts)
                .ToListAsync(stoppingToken);

            foreach (var sub in unpaid)
            {
                if (!_vippsOpts.IsConfigured(sub.IsTest)) continue;
                if (!await SubscriptionAgreementStops.StopOneAsync(vipps, sub, _logger)
                    && !UnknownForLong(await SubscriptionAgreementStops.EndedStatusAsync(vipps, sub, _logger), sub.NextChargeDate ?? sub.UpdatedAt)) continue;
                sub.Status = SubscriptionStatus.Stopped;
                sub.UpdatedAt = DateTime.UtcNow;
                // The background work sends the stop email, in place of a payment failed email still owed.
                SubscriptionChargeNotices.Owe(db, sub, SubscriptionChargeNotice.StoppedForNonPayment);
                await db.SaveChangesAsync(stoppingToken);
                _logger.LogInformation("ChargeScheduler: stopped unpaid subscription {SubId}", sub.Id);
            }
        }
    }
}
