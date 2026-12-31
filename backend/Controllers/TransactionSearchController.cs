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

[ApiController]
[Authorize]
[Route("api/transactions")]
public class TransactionSearchController(
    AppDbContext db,
    IEncryptionService encryption,
    UserManager<ApplicationUser> userManager) : ControllerBase
{
    private string? GetUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] int?    categoryId,
        [FromQuery] int?    payeeId,
        [FromQuery] int?    tagId,
        [FromQuery] string? payeeName,
        [FromQuery] string? memo,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int[]?  accountIds,
        [FromQuery] bool?   uncategorized, // true = no category assigned, and not a transfer leg (transfers never carry one)
        [FromQuery] int     page     = 1,
        [FromQuery] int     pageSize = 100)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;

        var query = db.Transactions
            .Where(t => t.Account.UserId == userId && !t.IsVoided)
            .Include(t => t.Payee)
            .Include(t => t.Category)
            .Include(t => t.Account)
            .Include(t => t.Splits)
            .AsQueryable();

        if (accountIds is { Length: > 0 })
            query = query.Where(t => accountIds.Contains(t.AccountId));
        if (categoryId.HasValue)
            query = query.Where(t =>
                t.CategoryId == categoryId.Value || t.Category!.ParentId == categoryId.Value ||
                t.Splits.Any(s => s.CategoryId == categoryId.Value || s.Category!.ParentId == categoryId.Value));
        if (payeeId.HasValue)
            query = query.Where(t => t.PayeeId == payeeId.Value);
        if (tagId.HasValue)
            query = query.Where(t => t.TransactionTags.Any(x => x.TagId == tagId.Value));
        if (from.HasValue) query = query.Where(t => t.Date >= from.Value);
        if (to.HasValue)   query = query.Where(t => t.Date <= to.Value);
        // Matches DashboardController's definition exactly, since this filter's
        // main entry point is clicking the Dashboard's "Uncategorized
        // Transactions" heading — the count shown there and what this returns
        // need to agree, or the click-through would look like it lost rows.
        if (uncategorized == true)
            query = query.Where(t => t.CategoryId == null && t.TransferTransactionId == null && !t.Splits.Any());

        var loaded = await query
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.Id)
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(payeeName))
        {
            var rx = WildcardPattern.Build(payeeName);
            loaded = loaded.Where(t =>
                t.Payee is not null &&
                WildcardPattern.Matches(rx, encryption.Decrypt(t.Payee.NameEncrypted, dek))).ToList();
        }

        if (!string.IsNullOrWhiteSpace(memo))
        {
            var rx = WildcardPattern.Build(memo);
            loaded = loaded.Where(t =>
                WildcardPattern.Matches(rx, encryption.Decrypt(t.MemoEncrypted, dek))).ToList();
        }

        var total = loaded.Count;
        var transferNames = await db.Accounts.Where(a => a.UserId == userId).ToDictionaryAsync(a => a.Id, a => a.Name);
        var items = loaded
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new
            {
                id          = t.Id,
                accountId   = t.AccountId,
                accountName = t.Account.Name, // Account.Name is stored as plaintext
                date        = t.Date,
                payee       = t.Payee is null ? null : encryption.Decrypt(t.Payee.NameEncrypted, dek),
                category    = t.Category is null ? null : encryption.Decrypt(t.Category.NameEncrypted, dek),
                categoryParentId = t.Category?.ParentId,
                splitCount  = t.Splits.Count,
                memo        = encryption.Decrypt(t.MemoEncrypted, dek),
                amount      = t.Amount,
                status      = t.Status,
                // Transfers have no payee: say which account the money went to / came from.
                transferAccountName = t.TransferAccountId is int ta ? transferNames.GetValueOrDefault(ta) : null,
            })
            .ToList();

        return Ok(new { total, page, pageSize, items });
    }
}
