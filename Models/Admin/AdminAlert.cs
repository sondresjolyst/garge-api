using System.ComponentModel.DataAnnotations;

namespace garge_api.Models.Admin
{
    /// <summary>
    /// A message to the admins, saved first and sent by the background work, so it survives a crash and goes out once
    /// per <see cref="Key"/>.
    /// </summary>
    public class AdminAlert
    {
        /// <summary>What the alert is about, such as the job that gave up. A second alert with the same key is not saved.</summary>
        [Key]
        [MaxLength(200)]
        public required string Key { get; set; }

        [MaxLength(200)]
        public required string Title { get; set; }

        [MaxLength(2000)]
        public required string Message { get; set; }

        /// <summary>
        /// When set, the alert goes out only while the Vipps agreement of this subscription is active, or cannot be read.
        /// </summary>
        public int? AgreementOfSubscriptionId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>When an admin was reached, or the alert was found not needed. Null until then.</summary>
        public DateTime? SentAt { get; set; }

        /// <summary>How many tries the alert has had. Each try is claimed by raising it.</summary>
        public int Attempts { get; set; }

        /// <summary>When the last try started.</summary>
        public DateTime? AttemptedAt { get; set; }
    }
}
