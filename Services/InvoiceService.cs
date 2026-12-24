using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Admin;
using garge_api.Models.Shop;
using garge_api.Models.Subscription;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;
using SjolystInnovation.AppKit.Pdf;
using System.Web;

namespace garge_api.Services
{
    public class InvoiceService : IInvoiceService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IEmailService _emailService;
        private readonly IPdfRenderer _pdfRenderer;
        private readonly ILogger<InvoiceService> _logger;

        public InvoiceService(
            IServiceScopeFactory scopeFactory,
            IEmailService emailService,
            IPdfRenderer pdfRenderer,
            ILogger<InvoiceService> logger)
        {
            _scopeFactory = scopeFactory;
            _emailService = emailService;
            _pdfRenderer = pdfRenderer;
            _logger = logger;
        }

        public async Task<int> GenerateAndStoreAsync(int orderId, bool skipRetryWait = false)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var order = await db.Orders
                .Include(o => o.User)
                .Include(o => o.OrderItems).ThenInclude(i => i.ShopItem)
                .FirstOrDefaultAsync(o => o.Id == orderId)
                ?? throw new InvalidOperationException($"Order {orderId} not found");

            var settings = await db.AppSettings.FindAsync(1) ?? new AppSettings();

            var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.OrderId == orderId);
            // An issued invoice is kept as it is. A correction goes through a credit note.
            if (invoice is { PdfData.Length: > 0 })
            {
                _logger.LogInformation("Invoice {InvoiceId} for order {OrderId} is issued and kept as it is", invoice.Id, orderId);
                return invoice.Id;
            }
            if (invoice != null && !skipRetryWait && !NeedsPdf(invoice))
            {
                _logger.LogInformation("Invoice {InvoiceId} already exists or is in progress for order {OrderId}, skipped", invoice.Id, orderId);
                return invoice.Id;
            }

            var wasNewRow = invoice == null;
            if (invoice == null)
            {
                invoice = new Invoice
                {
                    OrderId = orderId, AmountInOre = order.TotalInOre, IssuedAt = DateTime.UtcNow, PdfData = [],
                    VatPercentage = order.OrderItems.Select(i => i.VatPercentage).DefaultIfEmpty(0).Max()
                };
                InvoiceBuyer.Live(order).KeepOn(invoice);
                db.Invoices.Add(invoice);
                await db.SaveChangesAsync();
            }

            if (wasNewRow) await CheckVatThresholdAsync(scope);

            var html = BuildInvoiceHtml(order, InvoiceBuyer.Of(invoice, InvoiceBuyer.Live(order)), settings, invoice.Id, invoice.IssuedAt);
            if (!await RenderAsync(db, invoice, html)) return invoice.Id;

            await EmailInvoiceAsync(db, invoice, Recipient(order.User), settings, html);

            _logger.LogInformation("Invoice {InvoiceId} generated for order {OrderId}", invoice.Id, orderId);
            return invoice.Id;
        }

        public async Task<int> GenerateForSubscriptionChargeAsync(
            int subscriptionId, string vippsChargeId, int amountInOre, DateTime occurredAt)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var existing = await db.Invoices.FirstOrDefaultAsync(i => i.VippsChargeId == vippsChargeId);
            // The webhook records the charge's invoice without its PDF, so its first render counts it as a new sale.
            var recordedByWebhook = existing is { PdfAttemptedAt: null, PdfData.Length: 0 };
            if (existing != null && !NeedsPdf(existing))
            {
                _logger.LogInformation("Invoice {InvoiceId} already exists for charge {ChargeId}, skipped",
                    existing.Id, vippsChargeId);
                return existing.Id;
            }

            var subscription = await db.Subscriptions
                .Include(s => s.User)
                .Include(s => s.Product)
                .FirstOrDefaultAsync(s => s.Id == subscriptionId)
                ?? throw new InvalidOperationException($"Subscription {subscriptionId} not found");

            // Fallback: if the agreement-activated webhook hasn't populated
            // BillingAddress yet (race with first charge), fetch from Vipps now.
            // Vipps service may be absent in test setups; skip silently then.
            // A deleted account's address was erased, and a late charge must not bring it back.
            if (existing == null && string.IsNullOrEmpty(subscription.BillingAddress) && subscription.User is { IsDeleted: false })
            {
                var vipps = scope.ServiceProvider.GetService<IVippsService>();
                if (vipps != null)
                {
                    try
                    {
                        var details = await vipps.GetAgreementAsync(subscription.VippsAgreementId, subscription.IsTest);
                        if (!string.IsNullOrEmpty(details?.Sub))
                        {
                            var info = await vipps.GetUserInfoAsync(details.Sub, subscription.IsTest);
                            var formatted = VippsAddressFormatter.Format(info?.Address);
                            if (!string.IsNullOrEmpty(formatted))
                            {
                                subscription.BillingAddress = formatted;
                                await db.SaveChangesAsync();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Invoice fallback: failed to fetch Vipps billing address for subscription {SubscriptionId}", subscription.Id);
                    }
                }
            }

            var settings = await db.AppSettings.FindAsync(1) ?? new AppSettings();

            var invoice = existing;
            if (invoice == null)
            {
                invoice = NewChargeInvoice(subscription, vippsChargeId, amountInOre, occurredAt, settings);
                db.Invoices.Add(invoice);
                await db.SaveChangesAsync();
                await CheckVatThresholdAsync(scope);
            }
            else if (recordedByWebhook)
            {
                await CheckVatThresholdAsync(scope);
            }

            var html = BuildSubscriptionInvoiceHtml(subscription, InvoiceBuyer.Of(invoice, InvoiceBuyer.Live(subscription)),
                settings, invoice.Id, invoice.IssuedAt, invoice.AmountInOre, invoice.VatPercentage);
            if (!await RenderAsync(db, invoice, html)) return invoice.Id;

            await EmailInvoiceAsync(db, invoice, Recipient(subscription.User), settings, html);

            _logger.LogInformation("Invoice {InvoiceId} generated for subscription {SubscriptionId} charge {ChargeId}",
                invoice.Id, subscriptionId, vippsChargeId);
            return invoice.Id;
        }

        /// <summary>
        /// The invoice of a captured subscription charge, without its PDF. The subscription is loaded with its user. The
        /// caller adds and saves it.
        /// </summary>
        internal static Invoice NewChargeInvoice(Subscription subscription, string vippsChargeId, int amountInOre, DateTime occurredAt, AppSettings settings)
        {
            var invoice = new Invoice
            {
                SubscriptionId = subscription.Id,
                VippsChargeId = vippsChargeId,
                AmountInOre = amountInOre,
                IssuedAt = occurredAt,
                PdfData = [],
                // The capture is the sale, so its date decides the rate however late the webhook is handled.
                VatPercentage = Pricing.VatPercentFor(settings, occurredAt)
            };
            InvoiceBuyer.Live(subscription).KeepOn(invoice);
            return invoice;
        }

        // Where a sales document is emailed. A deleted account has no address, so its documents are stored and not sent.
        private static string? Recipient(User? user) => user is { IsDeleted: false } ? user.Email : null;

        /// <summary>
        /// How long the background work keeps trying the email of an invoice, credit note or VAT correction, at most six
        /// hours apart. Then the admins are told to send it by hand.
        /// </summary>
        internal static readonly TimeSpan EmailRetryFor = TimeSpan.FromDays(7);

        // Claims the next try of a document's email, so two instances never send it twice. On an invoice that replaces
        // another it claims the VAT correction email.
        private static Task<bool> ClaimEmailAsync(ApplicationDbContext db, Invoice invoice, CancellationToken ct)
        {
            var id = invoice.Id;
            var seen = invoice.EmailAttempts;
            return WorkRetry.ClaimAsync<Invoice>(db, i => i.Id == id && i.EmailedAt == null && i.EmailAttempts == seen,
                i => i.EmailAttempts, i => i.EmailAttemptedAt, seen, ct);
        }

        // The documents whose email is due, of the candidates read with their tries. A sales document has to reach the
        // buyer (bokføringsforskriften § 5-2-1), so its email is tried by age, never given up on by count.
        private static List<int> EmailDue(IEnumerable<(int Id, int Attempts, DateTime? AttemptedAt)> candidates, DateTime now) =>
            candidates.Where(c => WorkRetry.BackedOff(c.Attempts, c.AttemptedAt, now)).Select(c => c.Id).ToList();

        // Emails an invoice with its PDF, and records it once Brevo accepts it. A failed email never fails the invoice.
        private async Task EmailInvoiceAsync(ApplicationDbContext db, Invoice invoice, string? buyerEmail, AppSettings settings, string html)
        {
            if (string.IsNullOrEmpty(buyerEmail)) return;
            if (!await ClaimEmailAsync(db, invoice, CancellationToken.None))
            {
                _logger.LogInformation("Invoice {InvoiceId} email is sent or being sent elsewhere, skipped", invoice.Id);
                return;
            }
            try
            {
                var attachment = new EmailAttachment
                {
                    FileName = $"invoice-{invoice.Id:D4}.pdf",
                    Content = invoice.PdfData,
                    ContentType = "application/pdf"
                };
                if (await _emailService.SendEmailAsync(buyerEmail, $"Invoice #{invoice.Id:D4} — {settings.CompanyName}", html, [attachment]))
                {
                    invoice.EmailedAt = DateTime.UtcNow;
                    await db.SaveChangesAsync();
                }
                else
                {
                    _logger.LogWarning("Invoice {InvoiceId} email was not accepted, it is retried later", invoice.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to email invoice {InvoiceId}, it is retried later", invoice.Id);
            }
        }

        // Sends an invoice email again from the stored PDF.
        private async Task ResendInvoiceEmailAsync(int invoiceId, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invoice = await db.Invoices
                .Include(i => i.Order).ThenInclude(o => o!.User)
                .Include(i => i.Order).ThenInclude(o => o!.OrderItems).ThenInclude(oi => oi.ShopItem)
                .Include(i => i.Subscription).ThenInclude(s => s!.User)
                .Include(i => i.Subscription).ThenInclude(s => s!.Product)
                .FirstAsync(i => i.Id == invoiceId, ct);
            var settings = await db.AppSettings.FindAsync([1], ct) ?? new AppSettings();
            if (invoice.Order != null)
                await EmailInvoiceAsync(db, invoice, Recipient(invoice.Order.User), settings,
                    BuildInvoiceHtml(invoice.Order, InvoiceBuyer.Of(invoice), settings, invoice.Id, invoice.IssuedAt));
            else if (invoice.Subscription != null)
                await EmailInvoiceAsync(db, invoice, Recipient(invoice.Subscription.User), settings,
                    BuildSubscriptionInvoiceHtml(invoice.Subscription, InvoiceBuyer.Of(invoice), settings, invoice.Id, invoice.IssuedAt, invoice.AmountInOre, invoice.VatPercentage));
        }

        /// <summary>How long a PDF counts as being made before the retry job tries it again.</summary>
        internal static readonly TimeSpan PdfRetryAfter = TimeSpan.FromMinutes(5);

        // The wait before a PDF is tried again: never shorter than a render in progress, and growing to six hours.
        private static TimeSpan PdfWait(int attempts) => WorkRetry.Backoff(attempts) > PdfRetryAfter ? WorkRetry.Backoff(attempts) : PdfRetryAfter;

        private static bool NeedsPdf(Invoice invoice) =>
            invoice.PdfData.Length == 0
            && (invoice.PdfAttemptedAt == null || DateTime.UtcNow - invoice.PdfAttemptedAt >= PdfWait(invoice.PdfAttempts));

        // The invoice row stays when the PDF fails, so the sale is never lost. The retry job makes it later.
        // Returns false when another caller stored the PDF first. That PDF is kept and loaded into the invoice.
        private async Task<bool> RenderAsync(ApplicationDbContext db, Invoice invoice, string html)
        {
            invoice.PdfAttemptedAt = DateTime.UtcNow;
            invoice.PdfAttempts++;
            await db.SaveChangesAsync();
            byte[] pdf;
            try
            {
                pdf = await _pdfRenderer.RenderAsync(html);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PDF for invoice {InvoiceId} failed, it is retried later", invoice.Id);
                throw;
            }
            if (!await StoreIfMissingAsync(db, invoice, pdf))
            {
                _logger.LogInformation("PDF for invoice {InvoiceId} was stored by another caller and is kept", invoice.Id);
                await db.Entry(invoice).ReloadAsync();
                return false;
            }
            return true;
        }

        // On Postgres one conditional update writes the PDF, so of two writers only the first stores it.
        // The in-memory test provider has no bulk update, so there the tracked invoice is saved after a check.
        private static async Task<bool> StoreIfMissingAsync(ApplicationDbContext db, Invoice invoice, byte[] pdf)
        {
            if (db.Database.IsRelational())
            {
                var stored = await db.Invoices
                    .Where(i => i.Id == invoice.Id && i.PdfData.Length == 0)
                    .ExecuteUpdateAsync(u => u.SetProperty(i => i.PdfData, pdf)) == 1;
                if (stored)
                {
                    var entry = db.Entry(invoice).Property(i => i.PdfData);
                    entry.CurrentValue = pdf;
                    entry.OriginalValue = pdf;
                    entry.IsModified = false;
                }
                return stored;
            }
            if (await db.Invoices.AsNoTracking().AnyAsync(i => i.Id == invoice.Id && i.PdfData.Length > 0))
                return false;
            invoice.PdfData = pdf;
            await db.SaveChangesAsync();
            return true;
        }

        public async Task<int> RetryMissingPdfsAsync(CancellationToken ct = default)
        {
            List<(int Id, int? OrderId, int? SubscriptionId, string? ChargeId, int Amount, DateTime IssuedAt)> pending;
            List<int> corrections;
            List<int> unsent;
            List<int> refundNotes;
            List<int> uncredited;
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var now = DateTime.UtcNow;
                var cutoff = now - PdfRetryAfter;
                var since = now - EmailRetryFor;
                // A sale's PDF is tried for as long as its email is. Then the admins are told, and an admin can still
                // make it from the order.
                pending = (await db.Invoices.AsNoTracking()
                        .Where(i => i.PdfData.Length == 0 && i.CreditsInvoiceId == null && i.ReplacesInvoiceId == null
                                    && i.IssuedAt >= since && (i.PdfAttemptedAt == null || i.PdfAttemptedAt <= cutoff))
                        .Select(i => new { i.Id, i.OrderId, i.SubscriptionId, i.VippsChargeId, i.AmountInOre, i.IssuedAt, i.PdfAttempts, i.PdfAttemptedAt })
                        .ToListAsync(ct))
                    .Where(i => i.PdfAttemptedAt == null || now - i.PdfAttemptedAt >= PdfWait(i.PdfAttempts))
                    .Select(i => (i.Id, i.OrderId, i.SubscriptionId, i.VippsChargeId, i.AmountInOre, i.IssuedAt))
                    .ToList();
                // VAT corrections whose PDFs or email did not go through.
                // The tries of a correction email are counted on its new invoice.
                corrections = EmailDue((await db.Invoices.AsNoTracking()
                    .Where(i => i.VatCorrectedAt != null && i.VatCorrectionEmailedAt == null && i.VatCorrectedAt <= cutoff && i.VatCorrectedAt >= since)
                    .Join(db.Invoices.AsNoTracking(), o => (int?)o.Id, r => r.ReplacesInvoiceId,
                        (o, r) => new { o.Id, r.EmailAttempts, r.EmailAttemptedAt })
                    .ToListAsync(ct)).Select(i => (i.Id, i.EmailAttempts, i.EmailAttemptedAt)), now);
                // Refund credit notes whose PDF or email did not go through.
                refundNotes = EmailDue((await db.Invoices.AsNoTracking()
                    .Where(i => i.ForRefund && (i.PdfData.Length == 0 || i.EmailedAt == null) && i.IssuedAt >= since && i.IssuedAt <= cutoff)
                    .Select(i => new { i.Id, i.EmailAttempts, i.EmailAttemptedAt })
                    .ToListAsync(ct)).Select(i => (i.Id, i.EmailAttempts, i.EmailAttemptedAt)), now);
                // Sales with refunds that have no credit note yet, such as when making it failed.
                uncredited = await UncreditedRefundsAsync(db, ct);
                // Invoices with a PDF whose email Brevo did not accept.
                unsent = EmailDue((await db.Invoices.AsNoTracking()
                    .Where(i => i.PdfData.Length > 0 && i.EmailedAt == null && i.CreditsInvoiceId == null && i.ReplacesInvoiceId == null
                                && i.IssuedAt >= since && i.IssuedAt <= cutoff)
                    .Select(i => new { i.Id, i.EmailAttempts, i.EmailAttemptedAt })
                    .ToListAsync(ct)).Select(i => (i.Id, i.EmailAttempts, i.EmailAttemptedAt)), now);
            }

            var made = 0;
            foreach (var p in pending)
            {
                try
                {
                    if (p.OrderId is { } orderId)
                        await GenerateAndStoreAsync(orderId);
                    else if (p.SubscriptionId is { } subscriptionId && p.ChargeId != null)
                        await GenerateForSubscriptionChargeAsync(subscriptionId, p.ChargeId, p.Amount, p.IssuedAt);
                    else
                        continue;
                    made++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Retrying the PDF for invoice {InvoiceId} failed", p.Id);
                }
            }
            foreach (var noteId in refundNotes)
            {
                try
                {
                    await FinishRefundCreditNoteAsync(noteId, ct);
                    made++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Retrying the refund credit note {InvoiceId} failed", noteId);
                }
            }
            foreach (var saleId in uncredited)
            {
                try
                {
                    if (await CreditRefundsAsync(saleId, ct) != null) made++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Crediting the refunds of invoice {InvoiceId} failed", saleId);
                }
            }
            foreach (var originalId in corrections)
            {
                try
                {
                    await FinishVatCorrectionAsync(originalId, ct);
                    made++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Retrying the VAT correction for invoice {InvoiceId} failed", originalId);
                }
            }
            foreach (var invoiceId in unsent)
            {
                try
                {
                    await ResendInvoiceEmailAsync(invoiceId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Resending the email for invoice {InvoiceId} failed", invoiceId);
                }
            }
            return made;
        }

        // A new sale may bring turnover up to a warning level. A failed check never fails the invoice.
        private async Task CheckVatThresholdAsync(IServiceScope scope)
        {
            var vat = scope.ServiceProvider.GetService<IVatThresholdService>();
            if (vat == null) return;
            try { await vat.CheckAsync(DateTime.UtcNow); }
            catch (Exception ex) { _logger.LogError(ex, "VAT threshold check failed"); }
        }

        public async Task<int> GenerateVatCorrectionsAsync(CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vat = scope.ServiceProvider.GetRequiredService<IVatThresholdService>();

            var settings = await db.AppSettings.FindAsync([1], ct) ?? new AppSettings();
            if (!settings.VatEnabled)
                throw new InvalidOperationException("VAT corrections are made after VAT registration, with VAT on.");

            await CorrectionGate.WaitAsync(ct);
            try
            {
                var status = await vat.GetStatusAsync(DateTime.UtcNow, ct);
                var made = 0;
                foreach (var sale in status.Owed.Where(o => o.CorrectedAt == null).OrderBy(o => o.IssuedAt).ThenBy(o => o.InvoiceId))
                {
                    var original = await db.Invoices.FirstAsync(i => i.Id == sale.InvoiceId, ct);
                    if (original.VatCorrectedAt != null) continue;

                    // The credit note, the new invoice and the mark on the original are saved together.
                    // Both cover what is left of the original after its refund credit notes. Refunds not
                    // credited yet are credited against the new invoice afterwards.
                    var refundCredited = -await db.Invoices
                        .Where(i => i.ForRefund && i.CreditsInvoiceId == original.Id)
                        .SumAsync(i => i.AmountInOre, ct);
                    var remaining = original.AmountInOre - refundCredited;
                    var now = DateTime.UtcNow;
                    var creditNote = new Invoice
                    {
                        Kind = InvoiceKind.CreditNote, CreditsInvoiceId = original.Id,
                        AmountInOre = -remaining, VatPercentage = 0, IssuedAt = now, PdfData = []
                    };
                    var replacement = new Invoice
                    {
                        Kind = InvoiceKind.Invoice, ReplacesInvoiceId = original.Id,
                        AmountInOre = remaining, VatPercentage = Pricing.VatPercent, IssuedAt = now, PdfData = []
                    };
                    InvoiceBuyer.Copy(original, creditNote);
                    InvoiceBuyer.Copy(original, replacement);
                    db.Invoices.AddRange(creditNote, replacement);
                    original.VatCorrectedAt = now;
                    await db.SaveChangesAsync(ct);
                    made++;

                    try { await FinishVatCorrectionAsync(original.Id, ct); }
                    catch (Exception ex) { _logger.LogError(ex, "VAT correction for invoice {InvoiceId} is retried later", original.Id); }
                    try { await CreditRefundsAsync(original.Id, ct); }
                    catch (Exception ex) { _logger.LogError(ex, "The refunds of corrected invoice {InvoiceId} are credited later", original.Id); }
                }
                _logger.LogInformation("Made {Count} VAT corrections", made);
                return made;
            }
            finally
            {
                CorrectionGate.Release();
            }
        }

        // Refunds are credited one at a time, so the same amount is never credited twice.
        private static readonly SemaphoreSlim RefundGate = new(1, 1);

        public async Task<int?> CreditOrderRefundsAsync(int orderId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var saleId = await db.Invoices.AsNoTracking()
                .Where(i => i.OrderId == orderId && i.Kind == InvoiceKind.Invoice && i.ReplacesInvoiceId == null)
                .Select(i => (int?)i.Id)
                .FirstOrDefaultAsync(ct);
            return saleId is { } id ? await CreditRefundsAsync(id, ct) : null;
        }

        public async Task<int?> CreditRefundsAsync(int saleInvoiceId, CancellationToken ct = default)
        {
            int noteId;
            await RefundGate.WaitAsync(ct);
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
                // The gate covers this instance only. Raw SQL, since EF has no row lock: locking the sale makes another
                // instance crediting it wait until this credit note is saved, and then see it.
                if (tx != null)
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Invoices\" WHERE \"Id\" = {saleInvoiceId} FOR UPDATE", ct);
                var original = await db.Invoices.Include(i => i.Order)
                    .FirstAsync(i => i.Id == saleInvoiceId && i.Kind == InvoiceKind.Invoice && i.ReplacesInvoiceId == null, ct);
                var refunded = original.Order?.RefundedInOre ?? original.RefundedInOre;
                var replacement = await db.Invoices.FirstOrDefaultAsync(i => i.ReplacesInvoiceId == original.Id, ct);
                var current = replacement ?? original;
                var credited = -await db.Invoices
                    .Where(i => i.ForRefund && (i.CreditsInvoiceId == original.Id || (replacement != null && i.CreditsInvoiceId == replacement.Id)))
                    .SumAsync(i => i.AmountInOre, ct);
                var toCredit = refunded - credited;
                if (toCredit <= 0) return null;

                var note = new Invoice
                {
                    Kind = InvoiceKind.CreditNote, ForRefund = true, CreditsInvoiceId = current.Id,
                    AmountInOre = -toCredit, VatPercentage = current.VatPercentage, IssuedAt = DateTime.UtcNow, PdfData = []
                };
                InvoiceBuyer.Copy(original, note);
                db.Invoices.Add(note);
                await db.SaveChangesAsync(ct);
                if (tx != null) await tx.CommitAsync(ct);
                noteId = note.Id;
                _logger.LogInformation("Credit note {CreditNoteId} credits {Amount} øre refunded on invoice {InvoiceId}", note.Id, toCredit, current.Id);
            }
            finally
            {
                RefundGate.Release();
            }

            try { await FinishRefundCreditNoteAsync(noteId, ct); }
            catch (Exception ex) { _logger.LogError(ex, "The refund credit note {CreditNoteId} is finished later", noteId); }
            return noteId;
        }

        // Originals in the last two years with more refunded than credited.
        private static async Task<List<int>> UncreditedRefundsAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddMonths(-24);
            var refundedSales = await db.Invoices.AsNoTracking()
                .Where(i => i.Kind == InvoiceKind.Invoice && i.ReplacesInvoiceId == null && i.IssuedAt >= since
                            && ((i.Order != null && i.Order.RefundedInOre > 0) || i.RefundedInOre > 0))
                .Select(i => new { i.Id, Refunded = i.Order != null ? i.Order.RefundedInOre : i.RefundedInOre })
                .ToListAsync(ct);
            if (refundedSales.Count == 0) return [];
            var ids = refundedSales.Select(s => s.Id).ToList();
            var replacements = await db.Invoices.AsNoTracking()
                .Where(i => i.ReplacesInvoiceId != null && ids.Contains(i.ReplacesInvoiceId.Value))
                .Select(i => new { i.Id, Of = i.ReplacesInvoiceId!.Value })
                .ToListAsync(ct);
            var credits = await db.Invoices.AsNoTracking()
                .Where(i => i.ForRefund && i.CreditsInvoiceId != null)
                .Select(i => new { Of = i.CreditsInvoiceId!.Value, i.AmountInOre })
                .ToListAsync(ct);
            return refundedSales
                .Where(s =>
                {
                    var docs = replacements.Where(r => r.Of == s.Id).Select(r => r.Id).Append(s.Id).ToHashSet();
                    return s.Refunded > -credits.Where(c => docs.Contains(c.Of)).Sum(c => c.AmountInOre);
                })
                .Select(s => s.Id)
                .ToList();
        }

        /// <summary>Makes a refund credit note's missing PDF and emails it to the customer once.</summary>
        private async Task FinishRefundCreditNoteAsync(int noteId, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = await db.AppSettings.FindAsync([1], ct) ?? new AppSettings();
            var note = await db.Invoices.FirstAsync(i => i.Id == noteId && i.ForRefund, ct);
            if (note.PdfData.Length > 0 && note.EmailedAt != null) return;
            var credited = await db.Invoices.FirstAsync(i => i.Id == note.CreditsInvoiceId, ct);
            var originalId = credited.ReplacesInvoiceId ?? credited.Id;
            var original = await db.Invoices
                .Include(i => i.Order).ThenInclude(o => o!.User)
                .Include(i => i.Order).ThenInclude(o => o!.OrderItems).ThenInclude(oi => oi.ShopItem)
                .Include(i => i.Subscription).ThenInclude(s => s!.User)
                .Include(i => i.Subscription).ThenInclude(s => s!.Product)
                .FirstAsync(i => i.Id == originalId, ct);

            var html = BuildRefundCreditNoteHtml(original, credited, note, settings);
            // A caller that stored the PDF first sends the email, or the retry job does when it was not accepted.
            if (note.PdfData.Length == 0 && !await RenderAsync(db, note, html)) return;
            if (note.EmailedAt != null) return;

            var buyerEmail = Recipient(original.Order?.User ?? original.Subscription?.User);
            if (!string.IsNullOrEmpty(buyerEmail))
            {
                if (!await ClaimEmailAsync(db, note, ct)) return;
                var accepted = await _emailService.SendEmailAsync(
                    buyerEmail,
                    $"{settings.CompanyName}: credit note #{note.Id:D4} for your refund",
                    html,
                    [new EmailAttachment { FileName = $"credit-note-{note.Id:D4}.pdf", Content = note.PdfData, ContentType = "application/pdf" }]);
                if (!accepted)
                    throw new InvalidOperationException($"The email for refund credit note {noteId} was not accepted.");
            }
            note.EmailedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        // Corrections are made one run at a time, so no sale is corrected twice.
        private static readonly SemaphoreSlim CorrectionGate = new(1, 1);

        /// <summary>
        /// Makes the missing PDFs of a sale's credit note and new invoice, then emails both to the customer
        /// once. A salgsdokument has to be sent to the buyer (bokføringsforskriften § 5-2-1).
        /// </summary>
        private async Task FinishVatCorrectionAsync(int originalId, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = await db.AppSettings.FindAsync([1], ct) ?? new AppSettings();

            var original = await db.Invoices
                .Include(i => i.Order).ThenInclude(o => o!.User)
                .Include(i => i.Order).ThenInclude(o => o!.OrderItems).ThenInclude(oi => oi.ShopItem)
                .Include(i => i.Subscription).ThenInclude(s => s!.User)
                .Include(i => i.Subscription).ThenInclude(s => s!.Product)
                .FirstAsync(i => i.Id == originalId, ct);
            if (original.VatCorrectionEmailedAt != null) return;
            var creditNote = await db.Invoices.FirstAsync(i => i.CreditsInvoiceId == originalId && !i.ForRefund, ct);
            var replacement = await db.Invoices.FirstAsync(i => i.ReplacesInvoiceId == originalId, ct);

            var creditHtml = BuildCreditNoteHtml(original, creditNote, replacement, settings);
            var invoiceHtml = BuildReplacementInvoiceHtml(original, replacement, creditNote, settings);
            var storedHere = true;
            if (creditNote.PdfData.Length == 0) storedHere &= await RenderAsync(db, creditNote, creditHtml);
            if (replacement.PdfData.Length == 0) storedHere &= await RenderAsync(db, replacement, invoiceHtml);
            // A caller that stored a PDF first sends the email. The retry job sends it while it is not marked sent.
            if (!storedHere) return;

            var buyerEmail = Recipient(original.Order?.User ?? original.Subscription?.User);
            if (!string.IsNullOrEmpty(buyerEmail))
            {
                if (!await ClaimEmailAsync(db, replacement, ct)) return;
                var accepted = await _emailService.SendEmailAsync(
                    buyerEmail,
                    $"{settings.CompanyName}: invoice #{replacement.Id:D4} with VAT replaces invoice #{original.Id:D4}, nothing more to pay",
                    invoiceHtml,
                    [
                        new EmailAttachment { FileName = $"credit-note-{creditNote.Id:D4}.pdf", Content = creditNote.PdfData, ContentType = "application/pdf" },
                        new EmailAttachment { FileName = $"invoice-{replacement.Id:D4}.pdf", Content = replacement.PdfData, ContentType = "application/pdf" }
                    ]);
                if (!accepted)
                    throw new InvalidOperationException($"The VAT correction email for invoice {originalId} was not accepted.");
            }
            original.VatCorrectionEmailedAt = DateTime.UtcNow;
            replacement.EmailedAt = original.VatCorrectionEmailedAt;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        // The buyer kept on the original sale, which its credit notes and new invoice are made out to as well.
        private static (string Name, List<string> Lines) Buyer(Invoice original)
        {
            var buyer = InvoiceBuyer.Of(original);
            return (buyer.DisplayName, [buyer.Email ?? string.Empty, buyer.Address ?? string.Empty]);
        }

        // What was sold, from the original sale.
        private static List<(string Description, int Quantity)> Goods(Invoice original) =>
            original.Order != null
                ? original.Order.OrderItems.Select(i => (i.ShopItem?.Name ?? "Item", i.Quantity)).ToList()
                : [($"{original.Subscription?.Product?.Name ?? "Subscription"}, recurring charge ({(original.Subscription?.Product?.Interval == BillingInterval.Yearly ? "year" : "month")})", 1)];

        private static string Parties(AppSettings s, Invoice original)
        {
            var (name, lines) = Buyer(original);
            var to = new EmailLayout.Party { Label = "Bill to", Name = name };
            foreach (var line in lines) to.Lines.Add(line);
            return EmailLayout.RenderParties(
                from: new EmailLayout.Party { Label = "From", Name = s.CompanyLegalName, Lines = { s.FormattedAddress, s.PublicEmail } },
                to: to);
        }

        private static string BuildCreditNoteHtml(Invoice original, Invoice creditNote, Invoice replacement, AppSettings s)
        {
            static string Nok(int ore) => MoneyFormat.Nok(ore);
            static string H(string? v) => HttpUtility.HtmlEncode(v ?? string.Empty);
            var saleDate = LocalTime.Date(original.IssuedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var goods = string.Join(", ", Goods(original).Select(g => $"{g.Quantity} x {g.Description}"));

            var body = $$"""
                {{Parties(s, original)}}

                <table>
                  <thead>
                    <tr>
                      <th>Description</th>
                      <th class="r">Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr>
                      <td>Credit for invoice #{{original.Id.ToString("D4", CultureInfo.InvariantCulture)}} of {{saleDate}}: {{H(goods)}}</td>
                      <td class="r">NOK {{Nok(creditNote.AmountInOre)}}</td>
                    </tr>
                  </tbody>
                </table>

                <div class="totals-section">
                  <table>
                    <tbody>
                      <tr class="grand">
                        <td>Total credited</td>
                        <td class="r">NOK {{Nok(creditNote.AmountInOre)}}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>

                <div class="footer">
                  <p>This credit note cancels invoice #{{original.Id.ToString("D4", CultureInfo.InvariantCulture)}}, which was issued without VAT before VAT registration. Invoice #{{replacement.Id.ToString("D4", CultureInfo.InvariantCulture)}} replaces it with VAT included in the same price. Nothing is paid back and nothing more is owed.</p>
                </div>
                """;

            return EmailLayout.Render(s, new EmailLayout.Meta
            {
                Number = $"#{creditNote.Id:D4}",
                Subtitle = $"CREDIT NOTE  ·  {LocalTime.Date(creditNote.IssuedAt):yyyy-MM-dd}",
                FootNote = $"Credits invoice #{original.Id:D4}"
            }, body, vatRegistered: true);
        }

        private static string BuildRefundCreditNoteHtml(Invoice original, Invoice credited, Invoice note, AppSettings s)
        {
            static string Nok(int ore) => MoneyFormat.Nok(ore);
            static string H(string? v) => HttpUtility.HtmlEncode(v ?? string.Empty);
            var saleDate = LocalTime.Date(credited.IssuedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var goods = string.Join(", ", Goods(original).Select(g => $"{g.Quantity} x {g.Description}"));
            var (exclVat, vatAmount) = Pricing.Split(note.AmountInOre, note.VatPercentage);
            var creditedNumber = credited.Id.ToString("D4", CultureInfo.InvariantCulture);

            var body = $$"""
                {{Parties(s, original)}}

                <table>
                  <thead>
                    <tr>
                      <th>Description</th>
                      <th class="r">Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr>
                      <td>Refund on invoice #{{creditedNumber}} of {{saleDate}}: {{H(goods)}}</td>
                      <td class="r">NOK {{Nok(note.AmountInOre)}}</td>
                    </tr>
                  </tbody>
                </table>

                <div class="totals-section">
                  <table>
                    <tbody>{{BuildVatSubRows(note.VatPercentage, exclVat, vatAmount)}}</tbody>
                    <tbody>
                      <tr class="grand">
                        <td>Total credited</td>
                        <td class="r">NOK {{Nok(note.AmountInOre)}}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>

                <div class="footer">
                  <p>This credit note covers money paid back on invoice #{{creditedNumber}}. It goes back to the card or account the purchase was paid with.</p>
                </div>
                """;

            return EmailLayout.Render(s, new EmailLayout.Meta
            {
                Number = $"#{note.Id:D4}",
                Subtitle = $"CREDIT NOTE  ·  {LocalTime.Date(note.IssuedAt):yyyy-MM-dd}",
                FootNote = $"Credits invoice #{credited.Id:D4}"
            }, body, vatRegistered: note.VatPercentage > 0);
        }

        private static string BuildReplacementInvoiceHtml(Invoice original, Invoice replacement, Invoice creditNote, AppSettings s)
        {
            static string Nok(int ore) => MoneyFormat.Nok(ore);
            static string H(string? v) => HttpUtility.HtmlEncode(v ?? string.Empty);
            var saleDate = LocalTime.Date(original.IssuedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var (exclVat, vatAmount) = Pricing.Split(replacement.AmountInOre, replacement.VatPercentage);
            var goodsRows = string.Join("", Goods(original).Select(g => $"""
                    <tr>
                      <td>{H(g.Description)}</td>
                      <td class="c">{g.Quantity}</td>
                    </tr>
                """));

            var body = $$"""
                {{Parties(s, original)}}

                <table>
                  <thead>
                    <tr>
                      <th>Description</th>
                      <th class="c">Qty</th>
                    </tr>
                  </thead>
                  <tbody>{{goodsRows}}</tbody>
                </table>

                <div class="totals-section">
                  <table>
                    <tbody>{{BuildVatSubRows(replacement.VatPercentage, exclVat, vatAmount)}}</tbody>
                    <tbody>
                      <tr class="grand">
                        <td>Total, already paid</td>
                        <td class="r">NOK {{Nok(replacement.AmountInOre)}}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>

                <div class="footer">
                  <p>Delivered {{saleDate}}. This invoice replaces invoice #{{original.Id.ToString("D4", CultureInfo.InvariantCulture)}}, credited by credit note #{{creditNote.Id.ToString("D4", CultureInfo.InvariantCulture)}}. The sale was made after turnover passed the VAT registration threshold, so the price that was paid includes 25% VAT. It was paid in full and there is nothing more to pay.</p>
                </div>
                """;

            return EmailLayout.Render(s, new EmailLayout.Meta
            {
                Number = $"#{replacement.Id:D4}",
                Subtitle = $"INVOICE  ·  {LocalTime.Date(replacement.IssuedAt):yyyy-MM-dd}",
                Badge = "Paid",
                FootNote = $"Replaces invoice #{original.Id:D4}"
            }, body, vatRegistered: true);
        }

        private static string BuildSubscriptionInvoiceHtml(
            Subscription subscription, InvoiceBuyer buyer, AppSettings s, int invoiceId, DateTime issuedAt, int amountInOre, int vatPercent)
        {
            static string Nok(int ore) => MoneyFormat.Nok(ore);
            static string H(string? v) => HttpUtility.HtmlEncode(v ?? string.Empty);

            var product = subscription.Product;
            var productName = product?.Name ?? "Subscription";
            var period = product?.Interval == BillingInterval.Yearly ? "year" : "month";
            var (net, vatAmount) = Pricing.Split(amountInOre, vatPercent);
            var subRows = BuildVatSubRows(vatPercent, net, vatAmount);

            var partiesHtml = EmailLayout.RenderParties(
                from: new EmailLayout.Party
                {
                    Label = "From",
                    Name = s.CompanyLegalName,
                    Lines = { s.FormattedAddress, s.PublicEmail }
                },
                to: new EmailLayout.Party
                {
                    Label = "Bill to",
                    Name = buyer.DisplayName,
                    Lines = { buyer.Email ?? string.Empty, buyer.Address ?? string.Empty }
                });

            var body = $$"""
                {{partiesHtml}}

                <table>
                  <thead>
                    <tr>
                      <th>Description</th>
                      <th class="r">Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr>
                      <td>{{H(productName)}} — recurring charge ({{period}})</td>
                      <td class="r">NOK {{Nok(amountInOre)}}</td>
                    </tr>
                  </tbody>
                </table>

                <div class="totals-section">
                  <table>
                    <tbody>{{subRows}}</tbody>
                    <tbody>
                      <tr class="grand">
                        <td>Total</td>
                        <td class="r">NOK {{Nok(amountInOre)}}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>

                <div class="footer">
                  <p>Charged via Vipps recurring agreement.</p>
                  <p>Charge date: {{issuedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}}.</p>
                </div>
                """;

            return EmailLayout.Render(s, new EmailLayout.Meta
            {
                Number = $"#{invoiceId:D4}",
                Subtitle = $"INVOICE  ·  {issuedAt:yyyy-MM-dd}",
                Badge = "Paid",
                FootNote = $"Vipps agreement {subscription.VippsAgreementId}"
            }, body, vatRegistered: vatPercent > 0);
        }

        private static string BuildInvoiceHtml(Order order, InvoiceBuyer buyer, AppSettings s, int invoiceId, DateTime issuedAt)
        {
            static string Nok(int ore) => MoneyFormat.Nok(ore);
            static string H(string? v) => HttpUtility.HtmlEncode(v ?? string.Empty);

            // VAT columns follow the rate each line was sold at, not today's setting.
            var vatPercent = order.OrderItems.Select(i => i.VatPercentage).DefaultIfEmpty(0).Max();
            var showVat = vatPercent > 0;
            var vatHeaders = showVat
                ? """<th class="r">VAT %</th><th class="r">VAT</th>"""
                : string.Empty;

            var linesSb = new StringBuilder();
            int totalExcl = 0, totalVat = 0;

            foreach (var item in order.OrderItems)
            {
                int lineIncl = item.PriceAtPurchaseInOre * item.Quantity;
                var (lineExcl, lineVat) = Pricing.Split(lineIncl, item.VatPercentage);
                totalExcl   += lineExcl;
                totalVat    += lineVat;

                var vatCols = showVat
                    ? $"""<td class="r">{item.VatPercentage}%</td><td class="r">NOK {Nok(lineVat)}</td>"""
                    : string.Empty;

                linesSb.Append($"""
                    <tr>
                      <td>{H(item.ShopItem?.Name)}</td>
                      <td class="c">{item.Quantity}</td>
                      <td class="r">NOK {Nok(item.UnitPriceExclVatInOre)}</td>
                      {vatCols}
                      <td class="r">NOK {Nok(lineIncl)}</td>
                    </tr>
                    """);
            }

            var subRows = BuildVatSubRows(vatPercent, totalExcl, totalVat);

            var deliveryNote = order.ShippedAt.HasValue
                ? $"Shipped on {order.ShippedAt.Value:yyyy-MM-dd}."
                : "Estimated delivery: 3–5 business days from shipment.";

            var partiesHtml = EmailLayout.RenderParties(
                from: new EmailLayout.Party
                {
                    Label = "From",
                    Name = s.CompanyLegalName,
                    Lines = { s.FormattedAddress, s.PublicEmail }
                },
                to: new EmailLayout.Party
                {
                    Label = "Bill to",
                    Name = buyer.DisplayName,
                    Lines = { buyer.Email ?? string.Empty, buyer.Address ?? string.Empty }
                });

            var body = $$"""
                {{partiesHtml}}

                <table>
                  <thead>
                    <tr>
                      <th>Description</th>
                      <th class="c">Qty</th>
                      <th class="r">Unit price</th>
                      {{vatHeaders}}
                      <th class="r">Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    {{linesSb}}
                  </tbody>
                </table>

                <div class="totals-section">
                  <table>
                    <tbody>{{subRows}}</tbody>
                    <tbody>
                      <tr class="grand">
                        <td>Total</td>
                        <td class="r">NOK {{Nok(order.TotalInOre)}}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>

                <div class="footer">
                  <p>Paid via Vipps.</p>
                  <p>Delivery address: {{H(buyer.Address)}} — {{deliveryNote}}</p>
                </div>
                """;

            return EmailLayout.Render(s, new EmailLayout.Meta
            {
                Number = $"#{invoiceId:D4}",
                Subtitle = $"INVOICE  ·  {issuedAt:yyyy-MM-dd}",
                Badge = "Paid",
                FootNote = $"Vipps order #{order.Id}"
            }, body, vatRegistered: vatPercent > 0);
        }

        private static string BuildVatSubRows(int vatPercent, int netInOre, int vatInOre)
        {
            if (vatPercent == 0) return string.Empty;
            return $"""
                    <tr class="sub"><td class="r">Subtotal excl. VAT</td><td class="r">NOK {MoneyFormat.Nok(netInOre)}</td></tr>
                    <tr class="sub"><td class="r">VAT {vatPercent}%</td><td class="r">NOK {MoneyFormat.Nok(vatInOre)}</td></tr>
                """;
        }
    }
}
