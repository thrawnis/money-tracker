using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>
/// Projects account balances forward from today using what's already known
/// about the future: transactions already dated in the future (by effective
/// date, the same rule as current balances) and the occurrences of active
/// scheduled bills/transfers that haven't been created as transactions yet.
/// Bank-reported (balance-only / linked investment) accounts are left out,
/// since their balance isn't driven by transactions.
/// Used by the forecast report, the Dashboard tile and the email digest.
/// </summary>
public class CashFlowForecast(AppDbContext db, IEncryptionService encryption)
{
    /// <summary>Account types the Dashboard tile and digest watch for low balances.</summary>
    public static readonly AccountType[] WatchedTypes = [AccountType.Checking, AccountType.Savings, AccountType.Cash];

    /// <summary>Account types that can be forecast at all (excludes investments and loans).</summary>
    public static readonly AccountType[] ForecastTypes =
        [AccountType.Checking, AccountType.Savings, AccountType.Cash, AccountType.CreditCard, AccountType.Other];

    public record Event(DateOnly Date, string Description, decimal Amount, decimal Balance, bool Scheduled, bool Estimate = false);

    public record AccountForecast(
        int AccountId, string Name, string Type, decimal CurrentBalance, decimal? Threshold,
        decimal LowestBalance, DateOnly LowestDate, DateOnly? FirstBelowThreshold,
        decimal EndBalance, List<Event> Events,
        /// <summary>Typical unscheduled spending per week, when asked for (see includeEveryday).</summary>
        decimal? EverydayWeekly = null);

    /// <summary>How far back "typical everyday spending" looks.</summary>
    public const int EverydayLookbackDays = 90;

    /// <summary>
    /// Typical everyday spending per week from the last <see cref="EverydayLookbackDays"/> days of
    /// money out that isn't scheduled: a positive amount (0 when there's none).
    /// </summary>
    public static decimal WeeklyFromHistory(IEnumerable<decimal> outflows) =>
        Math.Round(Math.Abs(outflows.Where(a => a < 0).Sum()) / EverydayLookbackDays * 7m, 2);

    /// <summary>
    /// Spreads a weekly estimate over the horizon: one "Everyday spending (estimate)"
    /// item every 7 days after today, plus a part-week at the end.
    /// </summary>
    public static List<(DateOnly Date, decimal Amount)> EverydayEvents(decimal weekly, DateOnly today, DateOnly end)
    {
        var list = new List<(DateOnly, decimal)>();
        if (weekly <= 0) return list;
        var d = today;
        while (d.AddDays(7) <= end) { d = d.AddDays(7); list.Add((d, -weekly)); }
        var rest = end.DayNumber - d.DayNumber;
        if (rest > 0) list.Add((end, -Math.Round(weekly * rest / 7m, 2)));
        return list;
    }

    /// <param name="includeEveryday">
    /// Also subtract typical everyday spending (unscheduled money out over the last 90 days,
    /// leaving out transfers, loan charges and payees that have a bill on that account), so
    /// the projection isn't only bills and paydays.
    /// </param>
    public async Task<List<AccountForecast>> ForUserAsync(ApplicationUser user, int days, IEnumerable<AccountType>? types = null, bool includeEveryday = false)
    {
        var dek = user.EncryptedDataKey;
        var today = UserClock.Today(user);
        var end = today.AddDays(Math.Clamp(days, 1, 366));
        var typeList = (types ?? ForecastTypes).ToList();

        var reported = await ReportedBalances.ForUserAsync(db, user.Id);
        var accounts = (await db.Accounts
                .Where(a => a.UserId == user.Id && a.IsActive && typeList.Contains(a.Type))
                .ToListAsync())
            .Where(a => !reported.ContainsKey(a.Id))
            .ToList();
        if (accounts.Count == 0) return [];
        var ids = accounts.Select(a => a.Id).ToList();

        var sums = await db.Transactions
            .Where(t => ids.Contains(t.AccountId) && !t.IsVoided && (t.PostDate ?? t.Date) <= today)
            .GroupBy(t => t.AccountId)
            .Select(g => new { g.Key, Sum = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Sum);

        var future = await db.Transactions
            .Where(t => ids.Contains(t.AccountId) && !t.IsVoided && (t.PostDate ?? t.Date) > today && (t.PostDate ?? t.Date) <= end)
            .Include(t => t.Payee)
            .Select(t => new { t.AccountId, Date = t.PostDate ?? t.Date, t.Amount, t.Payee, t.MemoEncrypted, t.TransferAccountId, t.ScheduledTransactionId })
            .ToListAsync();

        var schedules = await db.ScheduledTransactions
            .Where(s => s.UserId == user.Id && s.IsActive && s.NextDueDate <= end
                && (ids.Contains(s.AccountId) || (s.TransferAccountId != null && ids.Contains(s.TransferAccountId.Value))))
            .ToListAsync();
        var scheduleIds = schedules.Select(s => s.Id).ToList();
        // Occurrences already created as transactions (ahead of time, or just posted).
        var materialized = (await db.Transactions
                .Where(t => t.ScheduledTransactionId != null && scheduleIds.Contains(t.ScheduledTransactionId.Value) && t.Date >= today.AddDays(-31))
                .Select(t => new { Id = t.ScheduledTransactionId!.Value, t.Date })
                .ToListAsync())
            .Select(x => (x.Id, x.Date)).ToHashSet();

        var names = accounts.ToDictionary(a => a.Id, a => a.Name);
        var allNames = await db.Accounts.Where(a => a.UserId == user.Id).ToDictionaryAsync(a => a.Id, a => a.Name);
        var events = ids.ToDictionary(id => id, _ => new List<(DateOnly Date, string Desc, decimal Amount, bool Scheduled)>());

        foreach (var t in future)
        {
            var desc = t.Payee is not null ? encryption.Decrypt(t.Payee.NameEncrypted, dek) ?? ""
                : t.TransferAccountId is int other ? $"Transfer {(t.Amount < 0 ? "to" : "from")} {allNames.GetValueOrDefault(other, "account")}"
                : encryption.Decrypt(t.MemoEncrypted, dek) ?? "Transaction";
            events[t.AccountId].Add((t.Date, desc, t.Amount, false));
        }

        foreach (var s in schedules)
        {
            var date = s.NextDueDate;
            for (var guard = 0; date <= end && guard < 400; guard++)
            {
                if (!materialized.Contains((s.Id, date)))
                {
                    // Due today or overdue but not posted yet: it's about to land.
                    var when = date < today ? today : date;
                    if (s.TransferAccountId is int to)
                    {
                        var amt = Math.Abs(s.Amount);
                        if (events.ContainsKey(s.AccountId)) events[s.AccountId].Add((when, s.Name, -amt, true));
                        if (events.ContainsKey(to)) events[to].Add((when, s.Name, amt, true));
                    }
                    else if (events.ContainsKey(s.AccountId))
                        events[s.AccountId].Add((when, s.Name, s.Amount, true));
                }
                var next = ScheduledTransactionPostingService.Advance(date, s);
                if (next <= date) break;
                date = next;
            }
        }

        var weekly = new Dictionary<int, decimal>();
        if (includeEveryday)
        {
            var since = today.AddDays(-EverydayLookbackDays);
            var billPayees = (await db.ScheduledTransactions
                    .Where(s => s.UserId == user.Id && s.IsActive && s.PayeeId != null && ids.Contains(s.AccountId))
                    .Select(s => new { s.AccountId, PayeeId = s.PayeeId!.Value }).ToListAsync())
                .Select(x => (x.AccountId, x.PayeeId)).ToHashSet();
            var past = await db.Transactions
                .Where(t => ids.Contains(t.AccountId) && !t.IsVoided && t.Amount < 0
                    && t.TransferTransactionId == null && t.ScheduledTransactionId == null && t.LoanChargeForTransactionId == null
                    && (t.PostDate ?? t.Date) > since && (t.PostDate ?? t.Date) <= today)
                .Select(t => new { t.AccountId, t.PayeeId, t.Amount }).ToListAsync();
            foreach (var g in past.Where(t => t.PayeeId is not int p || !billPayees.Contains((t.AccountId, p))).GroupBy(t => t.AccountId))
            {
                var w = WeeklyFromHistory(g.Select(t => t.Amount));
                if (w <= 0) continue;
                weekly[g.Key] = w;
                foreach (var (date, amount) in EverydayEvents(w, today, end))
                    events[g.Key].Add((date, "Everyday spending (estimate)", amount, false));
            }
        }

        return accounts.Select(a =>
        {
            var balance = a.OpeningBalance + sums.GetValueOrDefault(a.Id);
            var current = balance;
            // Default warning level: $0 for checking, savings and cash; none for
            // credit cards and other accounts, which normally run negative.
            decimal? threshold = a.LowBalanceThreshold ?? (WatchedTypes.Contains(a.Type) ? 0m : null);
            decimal lowest = balance; var lowestDate = today; DateOnly? firstBelow = balance < threshold ? today : null;
            var list = new List<Event>();
            // Money in before money out on the same day, so a payday and a bill
            // due the same day don't show a dip that wouldn't happen.
            foreach (var e in events[a.Id].OrderBy(e => e.Date).ThenByDescending(e => e.Amount))
            {
                balance += e.Amount;
                list.Add(new Event(e.Date, e.Desc, e.Amount, balance, e.Scheduled, Estimate: e.Desc == "Everyday spending (estimate)" && !e.Scheduled));
                if (balance < lowest) { lowest = balance; lowestDate = e.Date; }
                if (firstBelow is null && balance < threshold) firstBelow = e.Date;
            }
            return new AccountForecast(a.Id, names[a.Id], a.Type.ToString(), current, threshold,
                lowest, lowestDate, firstBelow, balance, list, weekly.TryGetValue(a.Id, out var w) ? w : (includeEveryday ? 0 : null));
        })
        .OrderBy(f => f.Name)
        .ToList();
    }
}
