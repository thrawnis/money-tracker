using System.ComponentModel.DataAnnotations;

namespace MoneyTracker.Models;

/// <summary>
/// A reconciliation checkpoint, like balancing a checkbook: on <see cref="Date"/>
/// the bank statement said the account held <see cref="StatementBalance"/>. The
/// register shows it as a row and whether Money Tracker's balance for that date
/// still agrees. Transactions added afterwards but dated on or before it are
/// flagged for review (Transaction.CheckpointReviewed clears the flag).
/// </summary>
public class AccountCheckpoint
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;

    public int AccountId { get; set; }
    public Account Account { get; set; } = null!;

    /// <summary>The statement date: transactions effective on or before it are covered.</summary>
    public DateOnly Date { get; set; }
    public decimal StatementBalance { get; set; }
    /// <summary>The user chose to mark the transactions up to the date as Reconciled when saving.</summary>
    public bool MarkedReconciled { get; set; }
    public string? NotesEncrypted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
