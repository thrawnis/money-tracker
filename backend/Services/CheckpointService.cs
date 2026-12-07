using Microsoft.EntityFrameworkCore;
using MoneyTracker.Data;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>
/// Reconciliation checkpoints: the app's balance on a statement date, and the
/// transactions that need a second look because they were added after a
/// checkpoint was saved but are dated on or before it (a likely duplicate or
/// mistake — the reconciled balance no longer holds).
/// </summary>
public class CheckpointService(AppDbContext db)
{
    /// <summary>Opening balance plus every non-voided transaction effective on or before the day (the register's rule).</summary>
    public async Task<decimal> BalanceOnAsync(int accountId, DateOnly day)
    {
        var opening = await db.Accounts.Where(a => a.Id == accountId).Select(a => a.OpeningBalance).FirstAsync();
        var sum = await db.Transactions
            .Where(t => t.AccountId == accountId && !t.IsVoided && (t.PostDate ?? t.Date) <= day)
            .SumAsync(t => (decimal?)t.Amount) ?? 0;
        return opening + sum;
    }

    /// <summary>
    /// Ids of transactions flagged for review: added after one of the account's
    /// checkpoints was saved, dated (effective) on or before it, not voided, not an
    /// automatic loan charge, and not marked reviewed.
    /// </summary>
    public async Task<HashSet<int>> FlaggedIdsAsync(string userId, int? accountId = null)
    {
        var checkpoints = await db.AccountCheckpoints.AsNoTracking()
            .Where(c => c.UserId == userId && (accountId == null || c.AccountId == accountId))
            .Select(c => new { c.AccountId, c.Date, c.CreatedAt }).ToListAsync();
        if (checkpoints.Count == 0) return [];
        var ids = checkpoints.Select(c => c.AccountId).Distinct().ToList();
        var earliest = checkpoints.Min(c => c.CreatedAt);
        var candidates = await db.Transactions.AsNoTracking()
            .Where(t => ids.Contains(t.AccountId) && !t.CheckpointReviewed && !t.IsVoided
                && t.LoanChargeForTransactionId == null && t.CreatedAt > earliest)
            .Select(t => new { t.Id, t.AccountId, Day = t.PostDate ?? t.Date, t.CreatedAt }).ToListAsync();
        return candidates
            .Where(t => checkpoints.Any(c => c.AccountId == t.AccountId && c.CreatedAt < t.CreatedAt && c.Date >= t.Day))
            .Select(t => t.Id).ToHashSet();
    }
}
