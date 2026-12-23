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
/// Repeating charges found in the last 15 months of payments (SubscriptionFinder),
/// with their yearly cost and price changes. Payees the user marked "Not a
/// subscription" are hidden unless asked for.
/// </summary>
[ApiController]
[Authorize]
[Route("api/subscriptions")]
public class SubscriptionsController(
    AppDbContext db,
    IEncryptionService encryption,
    UserManager<ApplicationUser> userManager,
    IAuditService audit) : ControllerBase
{
    private string? GetUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] bool includeHidden = false)
    {
        var user = await userManager.FindByIdAsync(GetUserId() ?? "");
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;
        var today = UserClock.Today(user);
        var since = today.AddMonths(-15);

        // Money out to a payee: not transfers, not voided, not loan charges, not future-dated.
        var rows = await db.Transactions
            .Where(t => t.Account.UserId == user.Id && !t.IsVoided && t.Amount < 0 && t.PayeeId != null
                && t.TransferTransactionId == null && t.LoanChargeForTransactionId == null
                && t.Date >= since && t.Date <= today)
            .Select(t => new { t.Id, PayeeId = t.PayeeId!.Value, PayeeName = t.Payee!.NameEncrypted, t.Date, t.Amount, t.AccountId, AccountName = t.Account.Name })
            .ToListAsync();
        var names = rows.Select(r => r.PayeeId).Distinct()
            .ToDictionary(id => id, id => encryption.Decrypt(rows.First(r => r.PayeeId == id).PayeeName, dek) ?? "");
        var found = SubscriptionFinder.Find(
            rows.Select(r => new SubscriptionFinder.Charge(r.Id, r.PayeeId, names[r.PayeeId], r.Date, r.Amount, r.AccountId, r.AccountName)), today);

        var hidden = (await db.HiddenSubscriptions.Where(h => h.UserId == user.Id).Select(h => h.PayeeId).ToListAsync()).ToHashSet();
        var billPayees = (await db.ScheduledTransactions.Where(s => s.UserId == user.Id && s.PayeeId != null).Select(s => s.PayeeId!.Value).ToListAsync()).ToHashSet();

        var list = found.Where(f => includeHidden || !hidden.Contains(f.PayeeId)).Select(f => new
        {
            payeeId = f.PayeeId, payee = f.Payee, cadence = f.Cadence.ToString(), amount = f.Amount,
            previousAmount = f.PreviousAmount, changedOn = f.ChangedOn, priceUp = f.PriceUp,
            yearlyCost = f.YearlyCost, firstSeen = f.FirstSeen, lastCharged = f.LastCharged, nextExpected = f.NextExpected,
            count = f.Count, active = f.Active, accountId = f.AccountId, account = f.Account,
            hidden = hidden.Contains(f.PayeeId), hasBill = billPayees.Contains(f.PayeeId),
        }).ToList();
        var active = list.Where(x => x.active && !x.hidden).ToList();
        return Ok(new
        {
            asOf = today,
            yearlyTotal = active.Sum(x => x.yearlyCost),
            monthlyTotal = Math.Round(active.Sum(x => x.yearlyCost) / 12m, 2),
            hiddenCount = found.Count(f => hidden.Contains(f.PayeeId)),
            subscriptions = list,
        });
    }

    /// <summary>"Not a subscription": hide this payee from the report.</summary>
    [HttpPost("{payeeId:int}/hide")]
    public async Task<IActionResult> Hide(int payeeId)
    {
        var userId = GetUserId();
        if (!await db.Payees.AnyAsync(p => p.Id == payeeId && p.UserId == userId)) return NotFound();
        if (!await db.HiddenSubscriptions.AnyAsync(h => h.UserId == userId && h.PayeeId == payeeId))
        {
            db.HiddenSubscriptions.Add(new HiddenSubscription { UserId = userId!, PayeeId = payeeId });
            await db.SaveChangesAsync();
            await audit.LogAsync("HIDE_SUBSCRIPTION", "Payee", payeeId);
        }
        return NoContent();
    }

    [HttpPost("{payeeId:int}/unhide")]
    public async Task<IActionResult> Unhide(int payeeId)
    {
        var userId = GetUserId();
        await db.HiddenSubscriptions.Where(h => h.UserId == userId && h.PayeeId == payeeId).ExecuteDeleteAsync();
        await audit.LogAsync("UNHIDE_SUBSCRIPTION", "Payee", payeeId);
        return NoContent();
    }
}
