using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Services
{
    /// <summary>Applies Vipps Recurring agreement and charge events to subscriptions.</summary>
    public class SubscriptionWebhookHandler(
        ApplicationDbContext db,
        IVippsService vipps,
        ShopWorkSignal work,
        IWebPushService push,
        ISecurityNotifier notifier,
        ILogger<SubscriptionWebhookHandler> logger) : IVippsRecurringWebhookHandler
    {
        public async Task<VippsWebhookOutcome> HandleAsync(VippsWebhookDelivery<VippsRecurringEvent> delivery, CancellationToken cancellationToken)
        {
            var payload = delivery.Event;
            var eventId = delivery.EventKey;
            // A time without an offset counts as UTC. The database stores UTC.
            var occurred = payload.Occurred?.UtcDateTime;

            // Subscriptions waiting for their agreement id have an empty one, which no event may match.
            if (string.IsNullOrEmpty(payload.AgreementId))
            {
                logger.LogWarning("Webhook {EventId} rejected: no agreementId", eventId);
                return VippsWebhookOutcome.Rejected;
            }

            var subscription = await db.Subscriptions
                .FirstOrDefaultAsync(s => s.VippsAgreementId == payload.AgreementId, cancellationToken);
            if (subscription == null)
            {
                logger.LogWarning("Webhook: unknown agreementId {AgreementId}", payload.AgreementId);
                return VippsWebhookOutcome.Rejected;
            }

            if (!VippsPaymentEventChecks.EnvironmentMatches(delivery, subscription.IsTest))
            {
                logger.LogError("Subscription webhook {EventId} rejected: sent from the {Sent} environment for a {Subscription} subscription {SubscriptionId}",
                    eventId, delivery.IsTest ? "test" : "production", subscription.IsTest ? "test" : "production", subscription.Id);
                return VippsWebhookOutcome.Rejected;
            }

            var wasActive = subscription.Status == SubscriptionStatus.Active;
            var wasStopped = subscription.Status == SubscriptionStatus.Stopped;
            var chargeFailureCounted = false;
            // An event that starts or charges the subscription of a deleted account is treated as one for a stopped
            // subscription.
            var ownerDeleted = payload.EventType is VippsEvents.AgreementActivated or VippsEvents.ChargeCaptured
                && await db.Users.AnyAsync(u => u.Id == subscription.UserId && u.IsDeleted, cancellationToken);

            switch (payload.EventType)
            {
                case VippsEvents.AgreementActivated when subscription.Status == SubscriptionStatus.Stopped || ownerDeleted:
                    // A stopped subscription, or one of a deleted account, is not started. Its agreement is stopped in
                    // Vipps instead, by the charge scheduler.
                    SubscriptionAgreementStops.MarkStopped(subscription, DateTime.UtcNow);
                    logger.LogWarning("Webhook: agreement {AgreementId} activated for stopped subscription {SubscriptionId}, stopping it",
                        payload.AgreementId, subscription.Id);
                    break;
                case VippsEvents.AgreementActivated:
                    subscription.Status = SubscriptionStatus.Active;
                    if (subscription.StartDate == null)
                        subscription.StartDate = occurred ?? DateTime.UtcNow;
                    if (string.IsNullOrEmpty(subscription.BillingAddress))
                        await TryPopulateBillingAddressAsync(subscription, payload.AgreementId);
                    break;
                case VippsEvents.AgreementStopped:
                case VippsEvents.AgreementRejected:
                    subscription.Status = SubscriptionStatus.Stopped;
                    ClearStopMark(subscription);
                    break;
                case VippsEvents.AgreementExpired:
                    subscription.Status = SubscriptionStatus.Expired;
                    ClearStopMark(subscription);
                    break;
                case VippsEvents.ChargeCaptured when occurred.HasValue:
                    var product = await db.Products.FindAsync([subscription.ProductId], cancellationToken);
                    if (product == null) break;
                    // Billing days follow the Norwegian calendar date the subscription started on.
                    var anchor = LocalTime.Date(subscription.StartDate ?? occurred.Value);
                    if (SubscriptionCharges.TryParse(payload.ChargeId, out var capturedSubId, out var capturedDue, out _)
                        && capturedSubId == subscription.Id)
                    {
                        // A scheduled charge moves billing on from the date it was due, never backwards.
                        var next = SubscriptionCharges.NextDue(anchor, capturedDue, product.Interval);
                        if (subscription.NextChargeDate == null || next > subscription.NextChargeDate)
                        {
                            subscription.NextChargeDate = next;
                            subscription.FailedChargeAttempts = 0;
                            subscription.LastChargeFailureReason = null;
                            // The charge went through, so an email about its failure is no longer owed.
                            subscription.ChargeNotice = SubscriptionChargeNotice.None;
                        }
                    }
                    else if (subscription.NextChargeDate == null)
                    {
                        // The initial charge, captured when the agreement is accepted, starts billing.
                        subscription.NextChargeDate = SubscriptionCharges.NextDue(anchor, LocalTime.Date(occurred.Value), product.Interval);
                    }
                    break;
                case VippsEvents.ChargeFailed:
                    if (SubscriptionCharges.TryParse(payload.ChargeId, out var failedSubId, out var failedDue, out var failedAttempt)
                        && failedSubId == subscription.Id
                        && failedDue == subscription.NextChargeDate
                        && failedAttempt == subscription.FailedChargeAttempts)
                    {
                        subscription.FailedChargeAttempts++;
                        subscription.LastChargeFailureReason = payload.FailureReason is { Length: > 0 and <= 50 } reason ? reason : null;
                        chargeFailureCounted = true;
                        logger.LogWarning("Charge attempt {Attempt} of {Max} failed for subscription {SubId} agreement {AgreementId}",
                            subscription.FailedChargeAttempts, SubscriptionCharges.MaxAttempts, subscription.Id, payload.AgreementId);
                        subscription.ChargeNotice = SubscriptionChargeNotice.ChargeFailed;
                        subscription.ChargeNoticeAttempts = 0;
                        subscription.ChargeNoticeAttemptedAt = null;
                        if (subscription.FailedChargeAttempts >= SubscriptionCharges.MaxAttempts)
                        {
                            // The failure is saved either way. A subscription left active here is stopped by
                            // the charge scheduler, which retries the cancel.
                            try
                            {
                                await vipps.CancelAgreementAsync(subscription.VippsAgreementId, $"cancel-{subscription.Id}", subscription.IsTest);
                                subscription.Status = SubscriptionStatus.Stopped;
                                subscription.ChargeNotice = SubscriptionChargeNotice.StoppedForNonPayment;
                            }
                            catch (Exception ex)
                            {
                                logger.LogError(ex, "Vipps agreement cancel failed for subscription {SubscriptionId} after its last failed charge", subscription.Id);
                            }
                        }
                    }
                    else
                    {
                        logger.LogWarning("Charge {ChargeId} failed for subscription {SubId} agreement {AgreementId}, not the current attempt",
                            payload.ChargeId, subscription.Id, payload.AgreementId);
                    }
                    break;
                case VippsEvents.ChargeCreationFailed:
                    logger.LogWarning("Charge creation failed for subscription {SubId} agreement {AgreementId}",
                        subscription.Id, payload.AgreementId);
                    break;
            }

            // The charge's invoice is recorded with the event, and the background work makes its PDF and emails it.
            if (payload.EventType == VippsEvents.ChargeCaptured && !string.IsNullOrEmpty(payload.ChargeId))
                await RecordChargeInvoiceAsync(subscription, payload.ChargeId, payload.AmountCaptured ?? payload.Amount, occurred ?? DateTime.UtcNow, cancellationToken);

            subscription.UpdatedAt = DateTime.UtcNow;
            return VippsWebhookOutcome.Applied(async _ =>
            {
                AfterCommit(subscription, payload, wasActive, chargeFailureCounted);
                if ((wasStopped || ownerDeleted) && payload.EventType is VippsEvents.AgreementActivated or VippsEvents.ChargeCaptured)
                    await AlertStoppedAsync(subscription, payload, ownerDeleted);
            });
        }

        // The emails and the invoice PDF are sent by the background work, so the webhook answers at once. It finds them
        // from the subscription's state, also after a crash between the commit and this nudge.
        private void AfterCommit(Subscription subscription, VippsRecurringEvent payload, bool wasActive, bool chargeFailureCounted)
        {
            logger.LogInformation("Webhook: agreement {AgreementId} -> {EventType}",
                payload.AgreementId, payload.EventType);
            work.Nudge();

            if (!wasActive && subscription.Status == SubscriptionStatus.Active)
            {
                _ = SafePushAsync(subscription.UserId, "Subscription active",
                    "Your Garge subscription is confirmed.");
            }

            if (chargeFailureCounted && subscription.Status == SubscriptionStatus.Stopped)
            {
                _ = SafePushAsync(subscription.UserId, "Subscription stopped",
                    subscription.LastChargeFailureReason == SubscriptionCharges.AmountTooHigh
                        ? "The charge was above the maximum amount approved in Vipps, so your Garge subscription has been stopped. You can subscribe again under Billing."
                        : "We couldn't charge your Garge subscription, so it has been stopped. You can subscribe again under Billing.");
            }
            else if (chargeFailureCounted)
            {
                _ = SafePushAsync(subscription.UserId, "Payment failed",
                    subscription.LastChargeFailureReason == SubscriptionCharges.AmountTooHigh
                        ? "The charge for your Garge subscription is above the maximum amount you approved. Approve the new amount in the Vipps app."
                        : "We couldn't charge your Garge subscription. Please update your payment method in Vipps.");
            }
        }

        // Adds the invoice of a captured charge, without its PDF, unless the charge has one.
        private async Task RecordChargeInvoiceAsync(Subscription subscription, string chargeId, int? amountInOre, DateTime occurredAt, CancellationToken ct)
        {
            if (await db.Invoices.AnyAsync(i => i.VippsChargeId == chargeId, ct)) return;
            var product = await db.Products.FindAsync([subscription.ProductId], ct);
            if (product == null) return;

            // The invoice shows what Vipps captured. Without an amount in the event it falls back to what the
            // scheduler charges for this subscription on the capture date.
            if (amountInOre == null)
            {
                var notices = await db.PriceChangeNotices
                    .Include(n => n.PriceChange)
                    .Where(n => n.SubscriptionId == subscription.Id && n.AppliedAt == null)
                    .ToListAsync(ct);
                amountInOre = SubscriptionPricing.UnitPriceFor(subscription, notices, occurredAt) * subscription.Quantity;
            }

            await db.Entry(subscription).Reference(s => s.User).LoadAsync(ct);
            // A charge that comes before the activation filled in the address fetches it now. A deleted account's
            // address was erased, and a late charge must not bring it back.
            if (string.IsNullOrEmpty(subscription.BillingAddress) && subscription.User is { IsDeleted: false })
                await TryPopulateBillingAddressAsync(subscription, subscription.VippsAgreementId);

            var settings = await db.AppSettings.FindAsync([1], ct) ?? new AppSettings();
            db.Invoices.Add(InvoiceService.NewChargeInvoice(subscription, chargeId, amountInOre.Value, occurredAt, settings));
        }

        // A stopped subscription, or one of a deleted account, should never be activated or charged again. The
        // admins are told, so a captured charge can be refunded by hand. Nothing is refunded here.
        private async Task AlertStoppedAsync(Subscription subscription, VippsRecurringEvent payload, bool ownerDeleted)
        {
            // An activation after a stop that went through needs no one. The alert goes out when the agreement is
            // active at Vipps, or cannot be read.
            if (payload.EventType == VippsEvents.AgreementActivated)
            {
                try
                {
                    var status = (await vipps.GetAgreementAsync(subscription.VippsAgreementId, subscription.IsTest))?.Status;
                    if (status is not null and not "ACTIVE") return;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Reading the agreement of stopped subscription {SubscriptionId} failed", subscription.Id);
                }
            }
            var amount = payload.AmountCaptured ?? payload.Amount;
            var which = ownerDeleted ? "whose account is deleted" : "which is stopped";
            var message = payload.EventType == VippsEvents.ChargeCaptured
                ? $"Vipps captured {(amount is int ore ? $"{MoneyFormat.Nok(ore)} kr" : "a charge")} for subscription #{subscription.Id}, {which}. Check whether it has to be refunded."
                : $"Vipps activated the agreement of subscription #{subscription.Id}, {which}. The agreement is being stopped. Check whether its initial charge has to be refunded.";
            try
            {
                if (!await notifier.NotifyAdminsAsync(db, "Vipps event for a stopped subscription", message, $"garge-stopped-sub-{subscription.Id}"))
                    logger.LogError("The alert for stopped subscription {SubscriptionId} reached no admin", subscription.Id);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not tell the admins about stopped subscription {SubscriptionId}", subscription.Id);
            }
        }

        // The agreement has ended in Vipps, so a stop still waiting here is done, however it was stopped.
        private static void ClearStopMark(Subscription subscription)
        {
            subscription.AgreementStopRequestedAt = null;
            subscription.AgreementStopAlertedAt = null;
        }

        private async Task SafePushAsync(string userId, string title, string body)
        {
            try { await push.SendAsync(userId, title, body); }
            catch (Exception ex) { logger.LogWarning(ex, "Push send failed for user {UserId}", userId); }
        }

        private async Task TryPopulateBillingAddressAsync(Subscription subscription, string agreementId)
        {
            try
            {
                var details = await vipps.GetAgreementAsync(agreementId, subscription.IsTest);
                if (string.IsNullOrEmpty(details?.Sub)) return;

                var info = await vipps.GetUserInfoAsync(details.Sub, subscription.IsTest);
                var formatted = VippsAddressFormatter.Format(info?.Address);
                if (!string.IsNullOrEmpty(formatted))
                    subscription.BillingAddress = formatted;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to fetch Vipps user info for subscription {SubscriptionId}", subscription.Id);
            }
        }
    }
}
