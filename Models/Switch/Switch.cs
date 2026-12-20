using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Swashbuckle.AspNetCore.Annotations;

namespace garge_api.Models.Switch
{
    public class Switch
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        [SwaggerSchema(ReadOnly = true)]
        public int Id { get; set; }

        [Required]
        [MaxLength(50)]
        public required string Name { get; set; }

        [Required]
        [MaxLength(50)]
        public required string Type { get; set; }

        [Required]
        [MaxLength(50)]
        public required string Role { get; set; }

        [MaxLength(20)]
        public string? RegistrationCode { get; set; }

        /// <summary>
        /// Set when someone first claims the switch and never cleared. Only the first claim sees the history from
        /// before it, even after a deletion removed every ownership period.
        /// </summary>
        public bool HasBeenClaimed { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
