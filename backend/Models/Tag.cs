using System.ComponentModel.DataAnnotations;

namespace MoneyTracker.Models;

/// <summary>
/// A label that cuts across categories ("Hawaii trip 2027", "Tax deductible").
/// A transaction can carry any number of them. Names are encrypted, so
/// uniqueness (case-insensitive, per user) is checked in memory.
/// </summary>
public class Tag
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;

    /// <summary>Stored encrypted with the user's DEK.</summary>
    public string NameEncrypted { get; set; } = string.Empty;

    /// <summary>Counted on the year-end tax report.</summary>
    public bool IsTaxRelated { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<TransactionTag> TransactionTags { get; set; } = [];
}

/// <summary>A tag on a transaction (whole transaction, not per split).</summary>
public class TransactionTag
{
    public int TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;
}
