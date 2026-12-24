using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace garge_api.Models.Subscription
{
    public enum SubscriptionStatus
    {
        Pending = 0,
        Active = 1,
        Stopped = 2,
        Expired = 3
    }

    /// <summary>The email a counted failed charge owes the subscriber.</summary>
    public enum SubscriptionChargeNotice
    {
        None = 0,
        ChargeFailed = 1,
        StoppedForNonPayment = 2
    }

    public class Subscription
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required]
        public required string UserId { get; set; }

        [ForeignKey(nameof(UserId))]
        public User? User { get; set; }

        [Required]
        public int ProductId { get; set; }

        [ForeignKey(nameof(ProductId))]
        public Product? Product { get; set; }

        [Required]
        [MaxLength(200)]
        public required string VippsAgreementId { get; set; }

        [Column(TypeName = "text")]
        public string? VippsConfirmationUrl { get; set; }

        [Required]
        [Range(1, 50)]
        public int Quantity { get; set; } = 1;

        /// <summary>
        /// The unit price the subscriber agreed to, at signup or at the last price change they were
        /// told of. Charges use it, not the product's current price.
        /// </summary>
        public int UnitPriceInOre { get; set; }

        [Required]
        public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Pending;

        public DateTime? StartDate { get; set; }

        public DateTime? NextChargeDate { get; set; }

        public DateTime? ConsentAcceptedAt { get; set; }

        [MaxLength(45)]
        public string? ConsentIp { get; set; }

        [MaxLength(500)]
        public string? BillingAddress { get; set; }

        /// <summary>
        /// The buyer's name, kept when the account is deleted while a charge can still be captured, so its invoice
        /// still names the buyer. Cleared once no charge can come.
        /// </summary>
        [MaxLength(101)]
        public string? BuyerName { get; set; }

        /// <summary>The billing address kept with <see cref="BuyerName"/>.</summary>
        [MaxLength(500)]
        public string? BuyerAddress { get; set; }

        /// <summary>
        /// When <see cref="BuyerName"/> and <see cref="BuyerAddress"/> go, once no charge can come on the subscription of
        /// a deleted account. Null while a charge can still come.
        /// </summary>
        public DateTime? BuyerKeptUntil { get; set; }

        public bool IsTest { get; set; }

        /// <summary>Failed charge attempts for the period due at <see cref="NextChargeDate"/>.</summary>
        public int FailedChargeAttempts { get; set; }

        /// <summary>The key of the last charge posted to Vipps, so a charge is posted once.</summary>
        [MaxLength(64)]
        public string? LastChargeKey { get; set; }

        /// <summary>The Vipps failureReason of the last counted failed charge, cleared when a charge is captured.</summary>
        [MaxLength(50)]
        public string? LastChargeFailureReason { get; set; }

        /// <summary>
        /// When the subscription was stopped here while its Vipps agreement still had to be stopped, or null. Set when
        /// the account is deleted, or when Vipps activates the agreement of a stopped subscription. Cleared once the
        /// agreement is stopped, or has ended in Vipps without being active.
        /// </summary>
        public DateTime? AgreementStopRequestedAt { get; set; }

        /// <summary>
        /// When the admins were told that the agreement marked by <see cref="AgreementStopRequestedAt"/> cannot be
        /// stopped from here, so they are told once. Cleared with the mark.
        /// </summary>
        public DateTime? AgreementStopAlertedAt { get; set; }

        /// <summary>When Brevo accepted the activation email. Null until it does, and the background work sends it.</summary>
        public DateTime? ActivationEmailedAt { get; set; }

        /// <summary>How many tries the activation email has had. Each try is claimed by raising it.</summary>
        public int ActivationEmailAttempts { get; set; }

        /// <summary>When the last try of the activation email started.</summary>
        public DateTime? ActivationEmailAttemptedAt { get; set; }

        /// <summary>The email the last counted failed charge owes the subscriber, until Brevo accepts it.</summary>
        public SubscriptionChargeNotice ChargeNotice { get; set; }

        /// <summary>
        /// Raised each time <see cref="ChargeNotice"/> is set, so a try claimed for an earlier notice never clears a newer one.
        /// </summary>
        public int ChargeNoticeGeneration { get; set; }

        /// <summary>How many tries <see cref="ChargeNotice"/> has had. A new counted failure starts it over.</summary>
        public int ChargeNoticeAttempts { get; set; }

        /// <summary>When the last try of <see cref="ChargeNotice"/> started.</summary>
        public DateTime? ChargeNoticeAttemptedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public List<PriceChangeNotice> PriceChangeNotices { get; set; } = [];
    }
}
