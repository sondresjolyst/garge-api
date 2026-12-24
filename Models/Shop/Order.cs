using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace garge_api.Models.Shop
{
    public enum OrderStatus
    {
        Pending = 0,
        Paid = 1,
        Failed = 2,
        Refunded = 3,
        Reserved = 4,
        Cancelled = 5
    }

    public class Order
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required]
        public required string UserId { get; set; }

        [ForeignKey(nameof(UserId))]
        public User? User { get; set; }

        [MaxLength(200)]
        public string? VippsOrderId { get; set; }

        [Required]
        public OrderStatus Status { get; set; } = OrderStatus.Pending;

        [Required]
        public int TotalInOre { get; set; }

        /// <summary>How much of the order Vipps has captured, in øre. Below the total while a capture is partial.</summary>
        public int CapturedInOre { get; set; }

        /// <summary>How much of the order Vipps has refunded, in øre.</summary>
        public int RefundedInOre { get; set; }

        [MaxLength(500)]
        public string? ShippingAddress { get; set; }

        /// <summary>
        /// The buyer's name, kept when the account is deleted while the order is still open, so an invoice issued
        /// later still names the buyer. Cleared with the address once the order is finished.
        /// </summary>
        [MaxLength(101)]
        public string? BuyerName { get; set; }

        public DateTime? ShippedAt { get; set; }

        public bool IsTest { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>When Brevo accepted the order confirmation. Null until it does, and the background work sends it.</summary>
        public DateTime? ConfirmationSentAt { get; set; }

        /// <summary>How many tries the order confirmation has had. Each try is claimed by raising it.</summary>
        public int ConfirmationAttempts { get; set; }

        /// <summary>When the last try of the order confirmation started.</summary>
        public DateTime? ConfirmationAttemptedAt { get; set; }

        public List<OrderItem> OrderItems { get; set; } = [];

        public Invoice? Invoice { get; set; }
    }
}
