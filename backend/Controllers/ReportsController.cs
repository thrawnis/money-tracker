using System.Security.Claims;
using System.Text.Json;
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
[Route("api/reports")]
public class ReportsController(
    AppDbContext db,
    IEncryptionService encryption,
    UserManager<ApplicationUser> userManager,
    ReportData reportData,
    InvestmentPortfolio portfolio) : ControllerBase
{
    private string? GetUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    // ── Monthly Income / Expense Comparison ───────────────────────────────────

    [HttpGet("monthly")]
    public async Task<IActionResult> MonthlyIncomeExpense(
        [FromQuery] int? fromYear,
        [FromQuery] int? fromMonth,
        [FromQuery] int? toYear,
        [FromQuery] int? toMonth,
        [FromQuery] int[]? accountIds,
        [FromQuery] int[]? categoryIds)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;

        // Default: last 6 months
        var today   = UserClock.Today(user);
        var dateTo  = new DateOnly(toYear   ?? today.Year, toMonth   ?? today.Month, 1).AddMonths(1).AddDays(-1);
        var dateFrom = new DateOnly(fromYear ?? today.AddMonths(-5).Year, fromMonth ?? today.AddMonths(-5).Month, 1);

        var query = db.Transactions
            .Where(t => t.Account.UserId == userId && !t.IsVoided)
            .Where(t => t.Date >= dateFrom && t.Date <= dateTo)
            .Include(t => t.Category)
            .Include(t => t.Splits).ThenInclude(s => s.Category)
            .AsQueryable();

        if (accountIds is { Length: > 0 })
            query = query.Where(t => accountIds.Contains(t.AccountId));

        var transactions = await query.ToListAsync();

        // All categories used across transactions (for decryption)
        var allCategories = await db.Categories
            .Where(c => c.UserId == userId)
            .ToListAsync();

        var categoryNames = allCategories.ToDictionary(
            c => c.Id,
            c => encryption.Decrypt(c.NameEncrypted, dek) ?? "(unnamed)");

        // Build month list
        var months = new List<string>();
        for (var d = dateFrom; d <= dateTo; d = d.AddMonths(1))
            months.Add($"{d.Year}-{d.Month:D2}");

        // Flatten each transaction into one line per split, or a single line
        // for non-split transactions — so a split's amount lands under its own
        // category instead of the whole transaction landing in one bucket.
        var lines = transactions.SelectMany(t =>
        {
            var month = $"{t.Date.Year}-{t.Date.Month:D2}";
            if (t.Splits.Count > 0)
                return t.Splits.Select(s => (Month: month, CategoryId: s.CategoryId, ParentId: s.Category?.ParentId, Amount: s.Amount));
            return [(Month: month, CategoryId: t.CategoryId, ParentId: t.Category?.ParentId, Amount: t.Amount)];
        });

        if (categoryIds is { Length: > 0 })
            lines = lines.Where(l => l.CategoryId != null &&
                (categoryIds.Contains(l.CategoryId.Value) || categoryIds.Contains(l.ParentId ?? -1)));

        var lineList = lines.ToList();

        var rows = lineList
            .GroupBy(l => l.CategoryId)
            .Select(g =>
            {
                var categoryName = g.Key.HasValue
                    ? categoryNames.GetValueOrDefault(g.Key.Value, "(uncategorized)")
                    : "(uncategorized)";
                var byMonth = g.GroupBy(l => l.Month).ToDictionary(mg => mg.Key, mg => mg.Sum(l => l.Amount));
                return new
                {
                    categoryId = g.Key,
                    categoryName,
                    months = byMonth,
                    total = g.Sum(l => l.Amount),
                };
            })
            .OrderBy(r => r.categoryName)
            .ToList();

        var totals = lineList
            .GroupBy(l => l.Month)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));

        return Ok(new { months, rows, totals });
    }

    // ── Transactions by Category ───────────────────────────────────────────────

    [HttpGet("category")]
    public async Task<IActionResult> TransactionsByCategory(
        [FromQuery] int?     categoryId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int[]?   accountIds,
        [FromQuery] int[]?   payeeIds)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;

        var today   = UserClock.Today(user);
        var dateFrom = from ?? new DateOnly(today.Year, 1, 1);
        var dateTo   = to   ?? today;

        var query = db.Transactions
            .Where(t => t.Account.UserId == userId && !t.IsVoided)
            .Where(t => t.Date >= dateFrom && t.Date <= dateTo)
            .Include(t => t.Payee)
            .Include(t => t.Account)
            .Include(t => t.Category)
            .Include(t => t.Splits).ThenInclude(s => s.Category)
            .AsQueryable();

        if (accountIds is { Length: > 0 })
            query = query.Where(t => accountIds.Contains(t.AccountId));

        if (payeeIds is { Length: > 0 })
            query = query.Where(t => t.PayeeId != null && payeeIds.Contains(t.PayeeId.Value));

        var transactions = await query
            .OrderByDescending(t => t.Date)
            .ToListAsync();

        // One row per split when the transaction is split (showing just that
        // split's portion/category), or one row per non-split transaction.
        // Split rows use a negative id (split PK) so they never collide with a
        // transaction id.
        var allRows = transactions.SelectMany(t =>
        {
            var payee = t.Payee is null ? null : encryption.Decrypt(t.Payee.NameEncrypted, dek);
            var memo  = encryption.Decrypt(t.MemoEncrypted, dek);

            if (t.Splits.Count > 0)
                return t.Splits.Select(s => new
                {
                    id          = -s.Id,
                    date        = t.Date,
                    accountId   = t.AccountId,
                    accountName = t.Account.Name,
                    payee,
                    categoryId  = s.CategoryId,
                    categoryParentId = s.Category?.ParentId,
                    memo        = string.IsNullOrEmpty(s.MemoEncrypted) ? memo : encryption.Decrypt(s.MemoEncrypted, dek),
                    amount      = s.Amount,
                });

            return
            [
                new
                {
                    id          = t.Id,
                    date        = t.Date,
                    accountId   = t.AccountId,
                    accountName = t.Account.Name,
                    payee,
                    categoryId  = t.CategoryId,
                    categoryParentId = t.Category?.ParentId,
                    memo,
                    amount      = t.Amount,
                },
            ];
        }).ToList();

        var filtered = categoryId.HasValue
            ? allRows.Where(r => r.categoryId == categoryId.Value || r.categoryParentId == categoryId.Value).ToList()
            : allRows;

        var items = filtered
            .OrderByDescending(r => r.date)
            .ToList();

        var total = items.Sum(r => r.amount);

        return Ok(new { total, count = items.Count, items });
    }

    // ── Tax year summary ──────────────────────────────────────────────────────
    //
    // For one calendar year: money in categories marked "Tax" (a line counts
    // when its category or that category's parent is marked; split lines count
    // under their own category), transactions with tags marked "Tax", and
    // investment results (realized gains short/long term, dividends) from the
    // investment ledger. Voided transactions are left out. A transaction can
    // appear under a category and a tag — the sections are separate lists.

    [HttpGet("tax")]
    public async Task<IActionResult> Tax([FromQuery] int? year)
    {
        var user = await userManager.FindByIdAsync(GetUserId() ?? "");
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;
        var y = year ?? UserClock.Today(user).Year;
        var from = new DateOnly(y, 1, 1);
        var to = new DateOnly(y, 12, 31);
        string Dn(string? c) => encryption.Decrypt(c, dek) ?? "";

        var cats = await db.Categories.Where(c => c.UserId == user.Id).ToListAsync();
        var byId = cats.ToDictionary(c => c.Id);
        // The marked category a line counts under: its own if marked, else its parent's.
        int? markedFor(int? catId)
        {
            if (catId is not int id || !byId.TryGetValue(id, out var c)) return null;
            if (c.IsTaxRelated) return c.Id;
            return c.ParentId is int p && byId.TryGetValue(p, out var parent) && parent.IsTaxRelated ? parent.Id : null;
        }
        string catLabel(int id) => byId[id].ParentId is int p && byId.TryGetValue(p, out var parent)
            ? $"{Dn(parent.NameEncrypted)}: {Dn(byId[id].NameEncrypted)}" : Dn(byId[id].NameEncrypted);

        var taxTags = await db.Tags.Where(t => t.UserId == user.Id && t.IsTaxRelated).ToListAsync();
        var taxTagIds = taxTags.Select(t => t.Id).ToList();
        var markedCatIds = cats.Where(c => c.IsTaxRelated).Select(c => c.Id).ToList();
        var anyCat = cats.Where(c => markedCatIds.Contains(c.Id) || (c.ParentId is int p && markedCatIds.Contains(p))).Select(c => c.Id).ToList();

        var txs = await db.Transactions
            .Where(t => t.Account.UserId == user.Id && !t.IsVoided && t.Date >= from && t.Date <= to
                && ((t.CategoryId != null && anyCat.Contains(t.CategoryId.Value))
                    || t.Splits.Any(sp => sp.CategoryId != null && anyCat.Contains(sp.CategoryId.Value))
                    || t.TransactionTags.Any(x => taxTagIds.Contains(x.TagId))))
            .Include(t => t.Payee).Include(t => t.Account).Include(t => t.Splits).Include(t => t.TransactionTags)
            .AsSplitQuery().OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync();

        object Item(Transaction t, decimal amount, string? memo = null) => new
        {
            id = t.Id, date = t.Date, accountId = t.AccountId, accountName = t.Account.Name,
            payee = t.Payee is null ? null : Dn(t.Payee.NameEncrypted), memo = memo ?? encryption.Decrypt(t.MemoEncrypted, dek), amount,
        };

        var catLines = txs.SelectMany(t => t.Splits.Count > 0
                ? t.Splits.Select(sp => (t, cat: markedFor(sp.CategoryId), amount: sp.Amount, memo: encryption.Decrypt(sp.MemoEncrypted, dek) ?? encryption.Decrypt(t.MemoEncrypted, dek)))
                : [(t, cat: markedFor(t.CategoryId), amount: t.Amount, memo: encryption.Decrypt(t.MemoEncrypted, dek))])
            .Where(x => x.cat is not null).ToList();
        var categories = catLines.GroupBy(x => x.cat!.Value).Select(g => new
        {
            id = g.Key, name = catLabel(g.Key), total = g.Sum(x => x.amount), count = g.Count(),
            items = g.Select(x => Item(x.t, x.amount, x.memo)).ToList(),
        }).OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase).ToList();

        var tags = taxTags.Select(tag =>
        {
            var mine = txs.Where(t => t.TransactionTags.Any(x => x.TagId == tag.Id)).ToList();
            return new { id = tag.Id, name = Dn(tag.NameEncrypted), total = mine.Sum(t => t.Amount), count = mine.Count, items = mine.Select(t => Item(t, t.Amount)).ToList() };
        }).OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase).ToList();

        var data = await portfolio.LoadAsync(user);
        var sales = data.Positions.Where(p => p.Ledger != null)
            .SelectMany(p => p.Ledger!.Realized.Where(r => r.SoldOn.Year == y).Select(r => (p, r))).OrderBy(x => x.r.SoldOn).ToList();
        var income = data.Positions.Where(p => p.Ledger != null)
            .SelectMany(p => p.Ledger!.Income.Where(i => i.Date.Year == y).Select(i => (p, i))).OrderBy(x => x.i.Date).ToList();

        return Ok(new
        {
            year = y,
            markedCategories = markedCatIds.Count,
            markedTags = taxTags.Count,
            categories,
            tags,
            investments = new
            {
                shortTerm = Math.Round(sales.Where(x => !x.r.LongTerm).Sum(x => x.r.Gain), 2),
                longTerm = Math.Round(sales.Where(x => x.r.LongTerm).Sum(x => x.r.Gain), 2),
                proceeds = Math.Round(sales.Sum(x => x.r.Proceeds), 2),
                cost = Math.Round(sales.Sum(x => x.r.Cost), 2),
                dividends = Math.Round(income.Sum(x => x.i.Amount), 2),
                sales = sales.Select(x => new { x.p.AccountName, x.p.Symbol, x.r.Acquired, x.r.SoldOn, x.r.Shares, x.r.Proceeds, x.r.Cost, x.r.Gain, x.r.LongTerm }),
                dividendList = income.Select(x => new { x.p.AccountName, x.p.Symbol, x.i.Date, x.i.Amount, x.i.Reinvested }),
            },
        });
    }

    // ── Tags ──────────────────────────────────────────────────────────────────
    //
    // Totals per tag for a date range (default: this year so far), each with a
    // breakdown by top-level category (split-aware: a split transaction's
    // lines count under their own categories) and its transactions. Voided
    // transactions are left out. Tagged transfers count under "Transfer".
    // Transactions with several tags count under each of them.

    [HttpGet("tags")]
    public async Task<IActionResult> Tags([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? tagId)
    {
        var user = await userManager.FindByIdAsync(GetUserId() ?? "");
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;
        var today = UserClock.Today(user);
        var dateFrom = from ?? new DateOnly(today.Year, 1, 1);
        var dateTo = to ?? today;

        var tags = await db.Tags.Where(t => t.UserId == user.Id && (tagId == null || t.Id == tagId)).ToListAsync();
        var tagIds = tags.Select(t => t.Id).ToList();
        var txs = await db.Transactions
            .Where(t => t.Account.UserId == user.Id && !t.IsVoided && t.Date >= dateFrom && t.Date <= dateTo
                && t.TransactionTags.Any(x => tagIds.Contains(x.TagId)))
            .Include(t => t.Payee).Include(t => t.Account)
            .Include(t => t.Category).ThenInclude(c => c!.Parent)
            .Include(t => t.Splits).ThenInclude(sp => sp.Category).ThenInclude(c => c!.Parent)
            .Include(t => t.TransactionTags)
            .AsSplitQuery()
            .OrderByDescending(t => t.Date).ToListAsync();

        string topName(Category? c) => c is null ? "Uncategorized" : encryption.Decrypt((c.Parent ?? c).NameEncrypted, dek) ?? "";
        IEnumerable<(string cat, decimal amount)> lines(Transaction t) =>
            t.TransferTransactionId != null ? [("Transfer", t.Amount)]
            : t.Splits.Count > 0 ? t.Splits.Select(sp => (topName(sp.Category), sp.Amount))
            : [(topName(t.Category), t.Amount)];

        var result = tags.Select(tag =>
        {
            var mine = txs.Where(t => t.TransactionTags.Any(x => x.TagId == tag.Id)).ToList();
            var byCat = mine.SelectMany(lines).GroupBy(l => l.cat)
                .Select(g => new { category = g.Key, amount = g.Sum(l => l.amount) })
                .OrderBy(g => g.amount).ToList();
            return new
            {
                id = tag.Id,
                name = encryption.Decrypt(tag.NameEncrypted, dek) ?? "",
                isTaxRelated = tag.IsTaxRelated,
                moneyIn = mine.Where(t => t.Amount > 0).Sum(t => t.Amount),
                moneyOut = mine.Where(t => t.Amount < 0).Sum(t => t.Amount),
                net = mine.Sum(t => t.Amount),
                count = mine.Count,
                byCategory = byCat,
                transactions = tagId == null ? null : mine.Select(t => new
                {
                    id = t.Id, date = t.Date, accountId = t.AccountId, accountName = t.Account.Name,
                    payee = t.Payee is null ? null : encryption.Decrypt(t.Payee.NameEncrypted, dek),
                    category = string.Join(", ", lines(t).Select(l => l.cat).Distinct()),
                    memo = encryption.Decrypt(t.MemoEncrypted, dek),
                    amount = t.Amount,
                }).ToList(),
            };
        }).OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase).ToList();

        return Ok(new { from = dateFrom, to = dateTo, tags = result });
    }

    // ── Spending trends ───────────────────────────────────────────────────────
    //
    // Spending per top-level category (subcategories roll up into their parent)
    // for the current month so far vs the average of the previous `months` full
    // months. Split-aware; transfers and voided transactions are left out;
    // refunds in a category reduce it. Because the current month is partial,
    // "expectedSoFar" is what was usually spent by this day of the month: the
    // average over the previous months of spending up to the same day. That
    // keeps bills paid early in the month (rent on the 1st) from looking like
    // overspending, as a straight-line share of the monthly average would.

    [HttpGet("spending-trends")]
    public async Task<IActionResult> SpendingTrends([FromQuery] int months = 6, [FromQuery] int[]? accountIds = null)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();
        return Ok(await reportData.SpendingTrendsAsync(user, months, accountIds));
    }

    // ── Saved Reports ─────────────────────────────────────────────────────────

    // ── Balances over time (net worth and per account) ───────────────────────

    // range: 3m | 1y | 5y | all (default 1y). accountId: one account only;
    // omitted means every account (active or not — a closed account's past
    // balance is still part of past net worth).
    [HttpGet("balance-history")]
    public async Task<IActionResult> BalanceHistoryReport([FromQuery] string? range, [FromQuery] int? accountId)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        var inputs = await reportData.BalanceInputsAsync(user, accountId);
        if (accountId.HasValue && inputs.Count == 0) return NotFound();
        var today = UserClock.Today(user);

        var earliest = BalanceHistory.EarliestDate(inputs) ?? today;
        var from = (range ?? "1y") switch
        {
            "3m" => today.AddMonths(-3),
            "5y" => today.AddYears(-5),
            "all" => earliest,
            _ => today.AddYears(-1),
        };
        if (from < earliest) from = earliest;

        var result = BalanceHistory.Build(inputs, from, today);
        return Ok(new
        {
            interval = result.Interval.ToString().ToLowerInvariant(),
            dates = result.Dates,
            netWorth = result.NetWorth,
            assets = result.Assets,
            debts = result.Debts,
            accounts = result.Accounts
                .OrderBy(a => a.Name)
                .Select(a => new
                {
                    id = a.Id, name = a.Name, type = a.Type,
                    reported = a.Reported, since = a.Since, values = a.Values,
                }),
        });
    }

    [HttpGet("saved")]
    public async Task<IActionResult> GetSaved()
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var reports = await db.SavedReports
            .Where(r => r.UserId == userId)
            .OrderBy(r => r.Name)
            .Select(r => new
            {
                r.Id, r.Name, r.Type, r.ParametersJson, r.IsDefault, r.CreatedAt, r.UpdatedAt,
            })
            .ToListAsync();

        return Ok(reports);
    }

    [HttpPost("saved")]
    public async Task<IActionResult> SaveReport(SaveReportRequest request)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var report = new SavedReport
        {
            UserId         = userId,
            Name           = request.Name,
            Type           = request.Type,
            ParametersJson = JsonSerializer.Serialize(request.Parameters),
            CreatedAt      = DateTime.UtcNow,
            UpdatedAt      = DateTime.UtcNow,
        };

        db.SavedReports.Add(report);
        await db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetSaved), new { }, new
        {
            report.Id, report.Name, report.Type, report.ParametersJson,
            report.IsDefault, report.CreatedAt, report.UpdatedAt,
        });
    }

    [HttpPut("saved/{id}")]
    public async Task<IActionResult> UpdateSavedReport(int id, SaveReportRequest request)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var report = await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);
        if (report is null) return NotFound();

        report.Name           = request.Name;
        report.Type           = request.Type;
        report.ParametersJson = JsonSerializer.Serialize(request.Parameters);
        report.UpdatedAt      = DateTime.UtcNow;

        await db.SaveChangesAsync();
        return Ok(new { report.Id, report.Name, report.Type, report.ParametersJson, report.UpdatedAt });
    }

    [HttpDelete("saved/{id}")]
    public async Task<IActionResult> DeleteSavedReport(int id)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var report = await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);
        if (report is null) return NotFound();

        db.SavedReports.Remove(report);
        await db.SaveChangesAsync();
        return NoContent();
    }
}

public record SaveReportRequest(
    string Name,
    ReportType Type,
    Dictionary<string, object?> Parameters);
