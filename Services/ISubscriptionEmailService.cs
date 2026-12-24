namespace garge_api.Services
{
    public interface ISubscriptionEmailService
    {
        Task<bool> SendActivatedAsync(int subscriptionId);
        Task<bool> SendChargeFailedAsync(int subscriptionId);
        Task<bool> SendStoppedForNonPaymentAsync(int subscriptionId);

        /// <summary>
        /// Tries once to send the activation email of an active subscription that is still unsent and has had
        /// <paramref name="attemptsSeen"/> tries. The try is claimed on the subscription first. Returns true when Brevo accepted it.
        /// </summary>
        Task<bool> TrySendActivatedAsync(int subscriptionId, int attemptsSeen, CancellationToken ct = default);

        /// <summary>
        /// Tries once to send the email <paramref name="notice"/> that a counted failed charge owes the subscriber, while it
        /// is still owed as generation <paramref name="generation"/> and has had <paramref name="attemptsSeen"/> tries.
        /// Returns true when Brevo accepted it.
        /// </summary>
        Task<bool> TrySendChargeNoticeAsync(int subscriptionId, Models.Subscription.SubscriptionChargeNotice notice, int generation, int attemptsSeen, CancellationToken ct = default);

        /// <summary>
        /// Tells the subscriber of a price increase, and of their right to cancel at no cost.
        /// Returns whether the email was sent, as the notice counts only once it is.
        /// </summary>
        Task<bool> SendPriceChangeNoticeAsync(int subscriptionId, int oldUnitPriceInOre, int newUnitPriceInOre, DateTime effectiveFrom);
    }
}
