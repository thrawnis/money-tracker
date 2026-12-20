using System.ComponentModel.DataAnnotations;

namespace MoneyTracker.Models;

/// <summary>
/// A single sign-on identity (e.g. an Authelia user) linked to an account from
/// Settings → Security. Only linked identities can sign in with SSO — accounts
/// are never created or matched by email. Like passkeys, these are sign-in
/// credentials and are deliberately not part of backups.
/// </summary>
public class UserExternalLogin
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;

    /// <summary>The provider's issuer URL (the id token's "iss").</summary>
    [Required, MaxLength(500)]
    public string Issuer { get; set; } = null!;

    /// <summary>The provider's stable user id (the id token's "sub").</summary>
    [Required, MaxLength(255)]
    public string Subject { get; set; } = null!;

    /// <summary>Username shown in Settings so the user can tell which identity is linked.</summary>
    [MaxLength(255)]
    public string? DisplayName { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
}
