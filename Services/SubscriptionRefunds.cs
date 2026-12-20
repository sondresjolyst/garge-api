using garge_api.Models;
using garge_api.Models.Shop;

namespace garge_api.Services
{
    /// <summary>Refunds captured subscription charges through Vipps.</summary>
    public static class SubscriptionRefunds
    {
        /// <summary>
        /// Refunds part or all of the charge an invoice is for, records it and makes the credit note. The invoice
        /// comes with its subscription. False when Vipps did not take the refund, and then nothing is recorded.
        /// The credit note id is null when it is made later.
        /// </summary>
        public static async Task<(bool Refunded, int? CreditNoteId)> RefundAsync(ApplicationDbContext db, IVippsService vipps,
            IInvoiceService invoices, Invoice invoice, int amountInOre, ILogger logger, CancellationToken ct = default)
        {
            var subscription = invoice.Subscription!;
            // Each refund of the charge has its own key, so a retried request never refunds twice.
            var key = $"refund-inv-{invoice.Id}-{invoice.RefundedInOre}";
            try
            {
                await vipps.RefundChargeAsync(subscription.VippsAgreementId, invoice.VippsChargeId!, amountInOre,
                    $"Refund, {subscription.Product?.Name ?? "subscription"}", key, subscription.IsTest);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Refund of {Amount} øre on subscription invoice {InvoiceId} failed at Vipps", amountInOre, invoice.Id);
                return (false, null);
            }

            invoice.RefundedInOre += amountInOre;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Refunded {Amount} øre on subscription invoice {InvoiceId}", amountInOre, invoice.Id);

            int? creditNoteId = null;
            try { creditNoteId = await invoices.CreditRefundsAsync(invoice.Id, ct); }
            catch (Exception ex) { logger.LogError(ex, "The credit note for the refund on invoice {InvoiceId} is made later", invoice.Id); }
            return (true, creditNoteId);
        }
    }
}
