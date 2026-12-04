using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>One holding in one account, with everything the Investments page shows about it.</summary>
public record Position(
    int AccountId, string AccountName, string Symbol, string? Name,
    decimal Shares, decimal? Cost, decimal? Price, DateOnly? PriceDate, decimal? PreviousClose,
    decimal? Value, string Source, string PriceSource,
    decimal? BankShares, decimal? BankValue, decimal? BankCost,
    LedgerResult? Ledger, string? PriceError,
    /// <summary>When the price is an intraday quote: the time it traded (UTC). Null for a daily close.</summary>
    DateTime? PriceTime = null)
{
    public decimal? Gain => Value is decimal v && Cost is decimal c ? v - c : null;
    public decimal? GainPct => Gain is decimal g && Cost is decimal c && c != 0 ? Math.Round(g / Math.Abs(c) * 100, 2) : null;
    public decimal? DayChange => PreviousClose is decimal p && Price is decimal x && PriceSource == "market" ? Math.Round((x - p) * Shares, 2) : null;
    public decimal? AvgCost => Cost is decimal c && Shares != 0 ? Math.Round(c / Shares, 4) : null;
}

public record InvestmentAccountInfo(int Id, string Name, bool Synced, decimal? BankValue, DateOnly? BankValueDate);

public record PortfolioData(
    List<InvestmentAccountInfo> Accounts,
    List<Position> Positions,
    /// <summary>Cash and anything the bank reports beyond the listed holdings, per synced account.</summary>
    Dictionary<int, decimal> Cash,
    Dictionary<string, Security> Securities,
    Dictionary<(int AccountId, string Symbol), List<InvestmentTrade>> Trades,
    Dictionary<string, List<(DateOnly Date, decimal Close, decimal? Adj)>> PriceHistory);

/// <summary>
/// Builds the user's investment picture: every holding in every investment
/// account, from recorded trades where there are any (lots, cost basis, gains
/// via InvestmentLedger) and from the brokerage's reported holdings (bank
/// sync) otherwise; valued at the latest market close (PriceService), else the
/// bank's reported value, else the last trade price.
/// </summary>
public class InvestmentPortfolio(AppDbContext db, IEncryptionService encryption)
{
    public async Task<PortfolioData> LoadAsync(ApplicationUser user, int? accountId = null, DateOnly? historyFrom = null)
    {
        var uid = user.Id;
        var dek = user.EncryptedDataKey;
        string? D(string? s) => encryption.Decrypt(s, dek);

        var tradeRows = await db.InvestmentTrades.AsNoTracking().Include(t => t.LotPicks)
            .Where(t => t.UserId == uid && (accountId == null || t.AccountId == accountId)).OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync();
        var tradeAccountIds = tradeRows.Select(t => t.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.UserId == uid && (accountId == null || a.Id == accountId)
                && ((a.Type == AccountType.Investment && a.IsActive) || tradeAccountIds.Contains(a.Id)))
            .OrderBy(a => a.Name).ToListAsync();
        var ids = accounts.Select(a => a.Id).ToList();
        var synced = await db.SimpleFinAccounts.AsNoTracking()
            .Where(s => s.LinkedAccountId != null && ids.Contains(s.LinkedAccountId.Value)).Select(s => s.LinkedAccountId!.Value).ToListAsync();

        // The bank's latest reported holdings and account value, per account.
        var holdingRows = await db.HoldingSnapshots.AsNoTracking().Where(h => h.UserId == uid && ids.Contains(h.AccountId)).ToListAsync();
        var latestHoldingDate = holdingRows.GroupBy(h => h.AccountId).ToDictionary(g => g.Key, g => g.Max(h => h.Date));
        var bankHoldings = holdingRows.Where(h => latestHoldingDate[h.AccountId] == h.Date)
            .Select(h => (h.AccountId, Symbol: PriceService.Normalize(D(h.SymbolEncrypted) ?? D(h.HoldingKeyEncrypted) ?? "?"),
                Name: D(h.DescriptionEncrypted), h.Shares, h.MarketValue, h.CostBasis))
            .ToList();
        var values = await db.AccountValueSnapshots.AsNoTracking().Where(v => v.UserId == uid && ids.Contains(v.AccountId))
            .GroupBy(v => v.AccountId).Select(g => g.OrderByDescending(v => v.Date).First()).ToDictionaryAsync(v => v.AccountId);

        var trades = tradeRows.Where(t => ids.Contains(t.AccountId))
            .GroupBy(t => (t.AccountId, Symbol: PriceService.Normalize(D(t.SymbolEncrypted) ?? "?")))
            .ToDictionary(g => g.Key, g => g.ToList());

        var symbols = trades.Keys.Select(k => k.Symbol).Concat(bankHoldings.Select(b => b.Symbol)).Distinct().ToList();
        var securities = await db.Securities.AsNoTracking().Where(s => symbols.Contains(s.Symbol)).ToDictionaryAsync(s => s.Symbol);
        var secIds = securities.Values.Select(s => s.Id).ToList();
        // Prices: the whole requested history, or just the last couple of weeks (latest close and the one before).
        var since = historyFrom ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-14);
        var priceRows = await db.SecurityPrices.AsNoTracking().Where(p => secIds.Contains(p.SecurityId) && p.Date >= since.AddDays(-10))
            .OrderBy(p => p.Date).Select(p => new { p.SecurityId, p.Date, p.Close, p.AdjClose }).ToListAsync();
        var bySecId = securities.Values.ToDictionary(s => s.Id, s => s.Symbol);
        var history = priceRows.GroupBy(p => bySecId[p.SecurityId])
            .ToDictionary(g => g.Key, g => g.Select(p => (p.Date, p.Close, p.AdjClose)).ToList());
        // Latest close and the one before it, even when the history window is older.
        var latest = new Dictionary<string, (DateOnly Date, decimal Close, decimal? Prev)>();
        foreach (var s in securities.Values.Where(s => s.PricesThrough != null))
        {
            var last2 = await db.SecurityPrices.AsNoTracking().Where(p => p.SecurityId == s.Id).OrderByDescending(p => p.Date).Take(2).ToListAsync();
            if (last2.Count > 0) latest[s.Symbol] = (last2[0].Date, last2[0].Close, last2.Count > 1 ? last2[1].Close : null);
        }
        // Intraday quotes (IntradayQuoteService): used when they're for a later trading day than the
        // last close, or the same day before the close is in. The trading day is New York's.
        var quotes = new Dictionary<string, (decimal Price, DateTime At, decimal? Prev)>();
        var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        foreach (var s in securities.Values.Where(s => s.LastPrice is > 0 && s.LastPriceAt != null))
        {
            var quoteDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.LastPriceAt!.Value, DateTimeKind.Utc), ny));
            if (latest.TryGetValue(s.Symbol, out var close) && close.Date >= quoteDay) continue;   // the official close is as new or newer
            var prev = s.PreviousClose ?? (latest.TryGetValue(s.Symbol, out var c) ? c.Close : (decimal?)null);
            quotes[s.Symbol] = (s.LastPrice!.Value, s.LastPriceAt.Value, prev);
        }

        var positions = new List<Position>();
        var cash = new Dictionary<int, decimal>();
        foreach (var a in accounts)
        {
            var bank = bankHoldings.Where(b => b.AccountId == a.Id).ToList();
            var keys = trades.Keys.Where(k => k.AccountId == a.Id).Select(k => k.Symbol)
                .Concat(bank.Select(b => b.Symbol)).Distinct();
            foreach (var sym in keys)
            {
                var b = bank.Where(x => x.Symbol == sym).ToList();
                decimal? bShares = b.Count > 0 ? b.Sum(x => x.Shares ?? 0) : null;
                decimal? bValue = b.Count > 0 && b.All(x => x.MarketValue != null) ? b.Sum(x => x.MarketValue!.Value) : null;
                decimal? bCost = b.Count > 0 && b.All(x => x.CostBasis != null) ? b.Sum(x => x.CostBasis!.Value) : null;
                securities.TryGetValue(sym, out var sec);
                var name = sec?.Name ?? b.Select(x => x.Name).FirstOrDefault(n => n != null);

                LedgerResult? ledger = null;
                decimal shares; decimal? cost; string source;
                if (trades.TryGetValue((a.Id, sym), out var ts))
                {
                    ledger = InvestmentLedger.Run(ts.Select(ToLedger));
                    shares = ledger.Shares; cost = ledger.Cost;
                    source = b.Count > 0 ? "both" : "trades";
                    name ??= ts.Select(t => D(t.NameEncrypted)).LastOrDefault(n => n != null);
                }
                else { shares = bShares ?? 0; cost = bCost; source = "bank"; }

                decimal? price = null; DateOnly? priceDate = null; decimal? prev = null; string priceSource = "none";
                DateTime? priceTime = null;
                if (quotes.TryGetValue(sym, out var q)) { price = q.Price; priceDate = DateOnly.FromDateTime(q.At); priceTime = q.At; prev = q.Prev; priceSource = "market"; }
                else if (latest.TryGetValue(sym, out var lp)) { price = lp.Close; priceDate = lp.Date; prev = lp.Prev; priceSource = "market"; }
                else if (bValue is decimal bv && bShares is decimal bs && bs != 0) { price = Math.Round(bv / bs, 4); priceDate = latestHoldingDate.GetValueOrDefault(a.Id); priceSource = "bank"; }
                else if (ledger is not null && trades[(a.Id, sym)].LastOrDefault(t => t.Price is > 0) is { } lastTrade)
                { price = lastTrade.Price; priceDate = lastTrade.Date; priceSource = "trade"; }

                decimal? value = price is decimal px ? Math.Round(px * shares, 2) : (source == "bank" ? bValue : null);
                if (shares == 0 && ledger is not null && ledger.Realized.Count == 0 && ledger.Income.Count == 0 && b.Count == 0) continue;
                positions.Add(new Position(a.Id, a.Name, sym, name, shares, cost, price, priceDate, prev, value, source, priceSource,
                    bShares, bValue, bCost, ledger, sec?.LastError, priceTime));
            }
            // Cash: what the bank says the account is worth beyond its holdings.
            if (values.TryGetValue(a.Id, out var av) && bank.Count > 0 && bank.All(x => x.MarketValue != null))
            {
                var rest = Math.Round(av.Balance - bank.Sum(x => x.MarketValue!.Value), 2);
                if (Math.Abs(rest) >= 0.01m) cash[a.Id] = rest;
            }
            else if (values.TryGetValue(a.Id, out var only) && bank.Count == 0 && !trades.Keys.Any(k => k.AccountId == a.Id))
                cash[a.Id] = only.Balance;   // balance only, no holdings reported: the whole value
        }

        var infos = accounts.Select(a => new InvestmentAccountInfo(a.Id, a.Name, synced.Contains(a.Id),
            values.TryGetValue(a.Id, out var v) ? v.Balance : null, values.TryGetValue(a.Id, out var v2) ? v2.Date : null)).ToList();
        return new PortfolioData(infos, positions, cash, securities, trades, history);
    }

    public LedgerTrade ToLedger(InvestmentTrade t) =>
        new(t.Id, t.Date, t.Type, t.Shares, t.Price, t.Fees, t.Amount, t.SplitRatio, t.AcquiredDate,
            t.LotPicks.Select(p => (p.LotTradeId, p.Shares)).ToList());

    /// <summary>
    /// Value and cost basis over time: traded holdings from their shares on each
    /// day × that day's close (else cost basis, when there are no prices); bank-only
    /// holdings and cash from the bank's daily records. Points are daily for up to
    /// six months, weekly up to three years, then month ends; always ending today.
    /// </summary>
    public async Task<(List<DateOnly> Dates, List<decimal?> Value, List<decimal?> Cost, List<(string Account, DateOnly Since)> LateStarts)> HistoryAsync(
        ApplicationUser user, DateOnly from, DateOnly to, int? accountId = null, string? symbol = null)
    {
        var data = await LoadAsync(user, accountId, from);
        var positions = data.Positions.Where(p => symbol == null || p.Symbol == symbol).ToList();
        var ids = data.Accounts.Select(a => a.Id).ToList();

        // Start no earlier than the first thing we know about.
        var firstTrade = positions.Where(p => p.Ledger != null).SelectMany(p => data.Trades[(p.AccountId, p.Symbol)]).Select(t => t.Date).DefaultIfEmpty(DateOnly.MaxValue).Min();
        var bankDaily = await db.HoldingSnapshots.AsNoTracking().Where(h => h.UserId == user.Id && ids.Contains(h.AccountId) && h.Date <= to).ToListAsync();
        var valueDaily = symbol == null
            ? await db.AccountValueSnapshots.AsNoTracking().Where(v => v.UserId == user.Id && ids.Contains(v.AccountId) && v.Date <= to).OrderBy(v => v.Date).ToListAsync()
            : [];
        var firstBank = bankDaily.Select(h => h.Date).Concat(valueDaily.Select(v => v.Date)).DefaultIfEmpty(DateOnly.MaxValue).Min();
        var start = new[] { from, Min(firstTrade, firstBank) }.Max();
        if (start > to) return ([], [], [], []);

        var dates = Sample(start, to);
        var dek = user.EncryptedDataKey;
        // Bank-only holdings per account per day (carried forward).
        var tradedKeys = data.Trades.Keys.ToHashSet();
        var bankByAccountDay = bankDaily
            .Select(h => (h.AccountId, h.Date, Sym: PriceService.Normalize(encryption.Decrypt(h.SymbolEncrypted, dek) ?? encryption.Decrypt(h.HoldingKeyEncrypted, dek) ?? "?"), h.MarketValue, h.CostBasis))
            .Where(h => !tradedKeys.Contains((h.AccountId, h.Sym)) && (symbol == null || h.Sym == symbol))
            .GroupBy(h => (h.AccountId, h.Date))
            .ToDictionary(g => g.Key, g => (Value: g.Sum(x => x.MarketValue ?? 0), Cost: g.All(x => x.CostBasis != null) ? g.Sum(x => x.CostBasis!.Value) : (decimal?)null,
                Total: g.Sum(x => x.MarketValue ?? 0)));
        var allBankByAccountDay = bankDaily.GroupBy(h => (h.AccountId, h.Date)).ToDictionary(g => g.Key, g => g.Sum(x => x.MarketValue ?? 0));

        var value = new List<decimal?>(); var cost = new List<decimal?>();
        foreach (var d in dates)
        {
            decimal v = 0, c = 0; var any = false;
            foreach (var p in positions.Where(p => p.Ledger != null))
            {
                var sh = InvestmentLedger.SharesOn(p.Ledger!.Timeline, d);
                var co = InvestmentLedger.CostOn(p.Ledger!.Timeline, d);
                if (sh == 0 && co == 0) continue;
                any = true;
                var close = CloseOn(data.PriceHistory.GetValueOrDefault(p.Symbol), d);
                v += close is decimal px ? px * sh : co;
                c += co;
            }
            foreach (var aid in ids)
            {
                // The latest bank record on or before this day.
                var last = bankByAccountDay.Keys.Where(k => k.AccountId == aid && k.Date <= d).Select(k => k.Date).DefaultIfEmpty(DateOnly.MinValue).Max();
                if (last != DateOnly.MinValue) { var b = bankByAccountDay[(aid, last)]; v += b.Value; c += b.Cost ?? b.Value; any = true; }
                if (symbol != null) continue;
                // Cash / balance-only value beyond the holdings.
                var lastVal = valueDaily.LastOrDefault(x => x.AccountId == aid && x.Date <= d);
                if (lastVal is not null)
                {
                    var holdingsThatDay = allBankByAccountDay.Keys.Where(k => k.AccountId == aid && k.Date <= d).Select(k => k.Date).DefaultIfEmpty(DateOnly.MinValue).Max();
                    var held = holdingsThatDay == DateOnly.MinValue ? 0 : allBankByAccountDay[(aid, holdingsThatDay)];
                    var hasTrades = data.Trades.Keys.Any(k => k.AccountId == aid);
                    if (!hasTrades) { var extra = lastVal.Balance - held; v += extra; c += extra; any = true; }
                }
            }
            value.Add(any ? Math.Round(v, 2) : null);
            cost.Add(any ? Math.Round(c, 2) : null);
        }
        // Accounts whose records begin after the chart does (bank sync started recording later):
        // their value only joins the line from then, which can look like a jump.
        var late = new List<(string, DateOnly)>();
        foreach (var acc in data.Accounts)
        {
            var firsts = positions.Where(p => p.AccountId == acc.Id && p.Ledger != null)
                .SelectMany(p => data.Trades[(p.AccountId, p.Symbol)]).Select(t => t.Date)
                .Concat(bankDaily.Where(h => h.AccountId == acc.Id).Select(h => h.Date))
                .Concat(valueDaily.Where(v => v.AccountId == acc.Id).Select(v => v.Date)).ToList();
            var hasTrades = data.Trades.Keys.Any(k => k.AccountId == acc.Id);
            if (!hasTrades && firsts.Count > 0 && firsts.Min() > dates[0]) late.Add((acc.Name, firsts.Min()));
        }
        return (dates, value, cost, late);
    }

    public static decimal? CloseOn(List<(DateOnly Date, decimal Close, decimal? Adj)>? prices, DateOnly d)
    {
        if (prices is null || prices.Count == 0) return null;
        // Binary search for the last close on or before d.
        int lo = 0, hi = prices.Count - 1, found = -1;
        while (lo <= hi) { var mid = (lo + hi) / 2; if (prices[mid].Date <= d) { found = mid; lo = mid + 1; } else hi = mid - 1; }
        return found < 0 ? null : prices[found].Close;
    }

    public static List<DateOnly> Sample(DateOnly start, DateOnly end)
    {
        var days = end.DayNumber - start.DayNumber;
        var list = new List<DateOnly>();
        if (days <= 190) for (var d = start; d <= end; d = d.AddDays(1)) list.Add(d);
        else if (days <= 3 * 366) for (var d = start; d <= end; d = d.AddDays(7)) list.Add(d);
        else
        {
            list.Add(start);
            for (var d = new DateOnly(start.Year, start.Month, 1).AddMonths(1).AddDays(-1); d < end; d = new DateOnly(d.Year, d.Month, 1).AddMonths(2).AddDays(-1))
                if (d > start) list.Add(d);
        }
        if (list.Count == 0 || list[^1] != end) list.Add(end);
        return list;
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
