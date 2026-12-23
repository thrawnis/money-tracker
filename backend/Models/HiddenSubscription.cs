using System.ComponentModel.DataAnnotations;

namespace MoneyTracker.Models;

/// <summary>A payee the user said isn't a subscription; the Subscriptions report hides it.</summary>
public class HiddenSubscription
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;

    public int PayeeId { get; set; }
    public Payee Payee { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
