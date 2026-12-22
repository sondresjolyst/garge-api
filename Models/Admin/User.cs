using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;
using SjolystInnovation.AppKit.Auth;

public class User : IdentityUser, IPasswordResetUser, IEmailVerificationUser, IAppKitAccount, IRemovalReminderUser
{
    [Required]
    [MaxLength(50)]
    public required string FirstName { get; set; }
    [Required]
    [MaxLength(50)]
    public required string LastName { get; set; }
    public string? EmailVerificationCodeHash { get; set; }
    public DateTime? EmailVerificationCodeExpiration { get; set; }
    public int EmailVerificationAttempts { get; set; }
    public string? PasswordResetCodeHash { get; set; }
    public DateTime? PasswordResetCodeExpiration { get; set; }
    public int PasswordResetAttempts { get; set; } = 0;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public DateTime? RemovalReminderSentAt { get; set; }

    /// <summary>
    /// When set, the user has objected (GDPR Art. 21) to retention of their sensor history after their
    /// subscription lapses: once they have no subscription coverage, their suspended sensors become
    /// eligible for the 6-month purge. Null (default) keeps history for the lifetime of the claim under
    /// legitimate interest, so a returning seasonal user still has their year-over-year data.
    /// </summary>
    public DateTime? DataRetentionOptOutAt { get; set; }

    /// <summary>The user's profile. Null when it was not loaded.</summary>
    public UserProfile? Profile { get; set; }

    /// <summary>
    /// Attaches a profile with the defaults, so the save that creates the user creates the profile too. Every new user goes
    /// through this, whether they sign up or an admin creates them.
    /// </summary>
    public User WithDefaultProfile()
    {
        Profile = new UserProfile { Id = Id, User = this };
        return this;
    }
}
