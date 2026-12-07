using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;
using MoneyTracker.Services;

namespace MoneyTracker.Controllers;

/// <summary>
/// Reconciliation checkpoints for one account (balancing the checkbook against a
/// bank statement) and the review flags they raise. All of it the signed-in user's own.
/// </summary>
[ApiController]
[Authorize]
[Route("api/accounts/{accountId:int}/checkpoints")]
public class CheckpointsController(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    IEncryptionService encryption,
    CheckpointService checkpoints,
    IAuditService audit) : ControllerBase
{
    private async Task<(ApplicationUser? User, Account? Account)> LoadAsync(int accountId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return (null, null);
        var user = await userManager.FindByIdAsync(userId);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId && a.UserId == userId);
        return (user, account);
    }

    /// <summary>Every checkpoint, newest first, each re-checked against the records as they are now; plus how many transactions are flagged.</summary>
    [HttpGet]
    public async Task<IActionResult> List(int accountId)
    {
        var (user, account) = await LoadAsync(accountId);
        if (user is null) return Unauthorized();
        if (account is null) return NotFound();
        var rows = await db.AccountCheckpoints.AsNoTracking().Where(c => c.AccountId == accountId && c.UserId == user.Id)
            .OrderByDescending(c => c.Date).ThenByDescending(c => c.CreatedAt).ToListAsync();
        var list = new List<object>();
        foreach (var c in rows)
        {
            var app = await checkpoints.BalanceOnAsync(accountId, c.Date);
            list.Add(new
            {
                c.Id, c.Date, c.StatementBalance, appBalance = app, difference = Math.Round(app - c.StatementBalance, 2),
                matches = Math.Round(app - c.StatementBalance, 2) == 0, c.MarkedReconciled,
                notes = encryption.Decrypt(c.NotesEncrypted, user.EncryptedDataKey), c.CreatedAt,
            });
        }
        var flagged = await checkpoints.FlaggedIdsAsync(user.Id, accountId);
        return Ok(new { checkpoints = list, flaggedCount = flagged.Count });
    }

    /// <summary>For the reconcile dialog: Money Tracker's balance on a date, and how many transactions up to it aren't Reconciled yet.</summary>
    [HttpGet("preview")]
    public async Task<IActionResult> Preview(int accountId, [FromQuery] DateOnly date)
    {
        var (user, account) = await LoadAsync(accountId);
        if (user is null) return Unauthorized();
        if (account is null) return NotFound();
        var unreconciled = await db.Transactions.CountAsync(t => t.AccountId == accountId && !t.IsVoided
            && (t.PostDate ?? t.Date) <= date && t.Status != TransactionStatus.Reconciled);
        return Ok(new { date, appBalance = await checkpoints.BalanceOnAsync(accountId, date), unreconciled });
    }

    public record CheckpointDto(DateOnly Date, decimal StatementBalance, bool MarkReconciled, string? Notes);

    [HttpPost]
    public async Task<IActionResult> Create(int accountId, CheckpointDto dto)
    {
        var (user, account) = await LoadAsync(accountId);
        if (user is null) return Unauthorized();
        if (account is null) return NotFound();
        if (dto.Date > UserClock.Today(user)) return BadRequest(new { message = "The statement date can't be in the future." });
        if (Math.Abs(dto.StatementBalance) > 1_000_000_000_000m) return BadRequest(new { message = "That balance is too large." });

        var statement = Math.Round(dto.StatementBalance, 2, MidpointRounding.AwayFromZero);
        var app = await checkpoints.BalanceOnAsync(accountId, dto.Date);
        var matches = Math.Round(app - statement, 2) == 0;
        // Reconciled means "checked against the bank": only when the balances agree.
        if (dto.MarkReconciled && !matches)
            return BadRequest(new { message = $"The balances don't match (off by {Math.Abs(app - statement).ToString("C", System.Globalization.CultureInfo.GetCultureInfo("en-US"))}), so the transactions can't be marked Reconciled. Fix the difference first, or save without marking." });

        await using var tx = await db.Database.BeginTransactionAsync();
        var marked = 0;
        if (dto.MarkReconciled)
            marked = await db.Transactions
                .Where(t => t.AccountId == accountId && !t.IsVoided && (t.PostDate ?? t.Date) <= dto.Date && t.Status != TransactionStatus.Reconciled)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TransactionStatus.Reconciled).SetProperty(t => t.UpdatedAt, DateTime.UtcNow));
        // Reconciling again covers anything flagged up to this date: those were counted in the balance just checked.
        var flagged = await checkpoints.FlaggedIdsAsync(user.Id, accountId);
        if (flagged.Count > 0)
            await db.Transactions.Where(t => flagged.Contains(t.Id) && (t.PostDate ?? t.Date) <= dto.Date)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CheckpointReviewed, true));
        var row = new AccountCheckpoint
        {
            UserId = user.Id, AccountId = accountId, Date = dto.Date, StatementBalance = statement, MarkedReconciled = dto.MarkReconciled,
            NotesEncrypted = string.IsNullOrWhiteSpace(dto.Notes) ? null : encryption.Encrypt(dto.Notes.Trim(), user.EncryptedDataKey),
        };
        db.AccountCheckpoints.Add(row);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await audit.LogAsync("CHECKPOINT_CREATED", "Account", accountId, new { date = dto.Date, statement, app, matches, marked });
        return Ok(new { row.Id, matches, difference = Math.Round(app - statement, 2), marked });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int accountId, int id)
    {
        var (user, account) = await LoadAsync(accountId);
        if (user is null) return Unauthorized();
        if (account is null) return NotFound();
        var row = await db.AccountCheckpoints.FirstOrDefaultAsync(c => c.Id == id && c.AccountId == accountId && c.UserId == user.Id);
        if (row is null) return NotFound();
        db.AccountCheckpoints.Remove(row);
        await db.SaveChangesAsync();
        await audit.LogAsync("CHECKPOINT_DELETED", "Account", accountId, new { date = row.Date });
        return NoContent();
    }

    public record ReviewedDto(List<int>? TransactionIds);

    /// <summary>The user checked these flagged transactions and they're fine (none given = every flagged one in the account).</summary>
    [HttpPost("reviewed")]
    public async Task<IActionResult> Reviewed(int accountId, ReviewedDto dto)
    {
        var (user, account) = await LoadAsync(accountId);
        if (user is null) return Unauthorized();
        if (account is null) return NotFound();
        var flagged = await checkpoints.FlaggedIdsAsync(user.Id, accountId);
        var ids = dto.TransactionIds is { Count: > 0 } ? flagged.Intersect(dto.TransactionIds).ToList() : [.. flagged];
        var n = ids.Count == 0 ? 0 : await db.Transactions.Where(t => ids.Contains(t.Id) && t.AccountId == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CheckpointReviewed, true));
        return Ok(new { reviewed = n });
    }
}
