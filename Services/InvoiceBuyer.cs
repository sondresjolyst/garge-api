using garge_api.Models.Shop;

namespace garge_api.Services
{
    /// <summary>The buyer a sales document is made out to.</summary>
    internal sealed record InvoiceBuyer(string? Name, string? Email, string? Address)
    {
        /// <summary>Shown when the name is not known, as on a document of a deleted account.</summary>
        public const string UnknownName = "Customer";

        public string DisplayName => Name ?? UnknownName;

        /// <summary>
        /// The buyer as the account says now. A deleted account's name and email are placeholders, so they are left
        /// out, and the name the sale kept when the account was deleted is used instead.
        /// </summary>
        public static InvoiceBuyer Live(User? user, string? address, string? keptName = null) =>
            user is null or { IsDeleted: true }
                ? new(keptName, null, address)
                : new($"{user.FirstName} {user.LastName}", user.Email, address);

        public static InvoiceBuyer Live(Order order) => Live(order.User, order.ShippingAddress, order.BuyerName);

        public static InvoiceBuyer Live(Models.Subscription.Subscription subscription) =>
            Live(subscription.User, subscription.BillingAddress ?? subscription.BuyerAddress, subscription.BuyerName);

        /// <summary>
        /// The buyer kept on the document. A field that was not kept, on a document issued before the snapshot,
        /// comes from the account as it is now.
        /// </summary>
        public static InvoiceBuyer Of(Invoice invoice, InvoiceBuyer live) =>
            new(invoice.BuyerName ?? live.Name, invoice.BuyerEmail ?? live.Email, invoice.BuyerAddress ?? live.Address);

        /// <summary>The buyer of an order or subscription charge invoice, loaded with its order or subscription.</summary>
        public static InvoiceBuyer Of(Invoice invoice) =>
            Of(invoice, invoice.Order != null ? Live(invoice.Order)
                : invoice.Subscription != null ? Live(invoice.Subscription)
                : Live(null, null));

        public void KeepOn(Invoice invoice)
        {
            invoice.BuyerName = Name;
            invoice.BuyerEmail = Email;
            invoice.BuyerAddress = Address;
        }

        /// <summary>Copies the buyer kept on a sale to a credit note or an invoice that replaces it.</summary>
        public static void Copy(Invoice from, Invoice to)
        {
            to.BuyerName = from.BuyerName;
            to.BuyerEmail = from.BuyerEmail;
            to.BuyerAddress = from.BuyerAddress;
        }
    }
}
