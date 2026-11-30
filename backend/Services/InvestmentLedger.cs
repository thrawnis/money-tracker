using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>A trade as the ledger sees it (decrypted, one account + one symbol).</summary>
public record LedgerTrade(
    int Id, DateOnly Date, InvestmentTradeType Type, decimal Shares, decimal? Price, decimal Fees,
    decimal? Amount, decimal? SplitRatio, DateOnly? AcquiredDate, IReadOnlyList<(int LotTradeId, decimal Shares)> LotPicks);

/// <summary>Shares still held from one purchase (or reinvestment / transfer in).</summary>
public record OpenLot(int LotTradeId, DateOnly Acquired, decimal Shares, decimal Cost)
{
    public decimal CostPerShare => Shares == 0 ? 0 : Cost / Shares;
}

/// <summary>Part of a sale, matched to the lot it came from.</summary>
public record RealizedPart(int SellTradeId, DateOnly SoldOn, int LotTradeId, DateOnly Acquired, decimal Shares,
    decimal Proceeds, decimal Cost, bool LongTerm)
{
    public decimal Gain => Proceeds - Cost;
}

public record LedgerResult(
    List<OpenLot> Lots,
    List<RealizedPart> Realized,
    /// <summary>Dividends paid (cash and reinvested), by date.</summary>
    List<(DateOnly Date, decimal Amount, bool Reinvested)> Income,
    /// <summary>Total shares held after each trade date, for value-over-time.</summary>
    List<(DateOnly Date, decimal Shares, decimal Cost)> Timeline,
    List<string> Warnings)
{
    public decimal Shares => Lots.Sum(l => l.Shares);
    public decimal Cost => Lots.Sum(l => l.Cost);
}

/// <summary>
/// Works out one holding's lots, cost basis, realized gains and dividends from
/// its trades. A sale takes the lots chosen for it (specific identification),
/// and any shares beyond those from the oldest lots first (FIFO). Splits
/// multiply every open lot's shares and keep its cost. A holding period over
/// one year is long-term. Pure and deterministic: no database, no prices.
/// </summary>
public static class InvestmentLedger
{
    // Same day: a split takes effect first, then shares arrive, then leave.
    private static int DayOrder(InvestmentTradeType t) => t switch
    {
        InvestmentTradeType.Split => 0,
        InvestmentTradeType.Buy or InvestmentTradeType.Reinvest or InvestmentTradeType.TransferIn => 1,
        InvestmentTradeType.Dividend => 2,
        _ => 3,
    };

    /// <summary>Lots smaller than this are treated as used up (rounding from splits).</summary>
    private const decimal Dust = 0.0000001m;

    public static LedgerResult Run(IEnumerable<LedgerTrade> trades)
    {
        var lots = new List<(int Id, DateOnly Acquired, decimal Shares, decimal Cost)>();
        var realized = new List<RealizedPart>();
        var income = new List<(DateOnly, decimal, bool)>();
        var timeline = new List<(DateOnly, decimal, decimal)>();
        var warnings = new List<string>();

        foreach (var t in trades.OrderBy(t => t.Date).ThenBy(t => DayOrder(t.Type)).ThenBy(t => t.Id))
        {
            switch (t.Type)
            {
                case InvestmentTradeType.Buy:
                    lots.Add((t.Id, t.Date, t.Shares, t.Shares * (t.Price ?? 0) + t.Fees));
                    break;
                case InvestmentTradeType.Reinvest:
                {
                    var cost = t.Amount ?? t.Shares * (t.Price ?? 0);
                    lots.Add((t.Id, t.Date, t.Shares, cost + t.Fees));
                    income.Add((t.Date, cost, true));
                    break;
                }
                case InvestmentTradeType.TransferIn:
                    lots.Add((t.Id, t.AcquiredDate ?? t.Date, t.Shares, t.Shares * (t.Price ?? 0) + t.Fees));
                    break;
                case InvestmentTradeType.Dividend:
                    income.Add((t.Date, t.Amount ?? 0, false));
                    break;
                case InvestmentTradeType.Split:
                    if (t.SplitRatio is not decimal r || r <= 0) { warnings.Add($"Split on {t.Date:yyyy-MM-dd} has no ratio and was ignored."); break; }
                    for (var i = 0; i < lots.Count; i++) lots[i] = lots[i] with { Shares = lots[i].Shares * r };
                    break;
                case InvestmentTradeType.Sell:
                case InvestmentTradeType.TransferOut:
                {
                    var sale = t.Type == InvestmentTradeType.Sell;
                    var want = t.Shares;
                    var proceedsTotal = sale ? t.Shares * (t.Price ?? 0) - t.Fees : 0;
                    var taken = new List<(int Index, decimal Shares)>();

                    // The lots chosen for this sale first…
                    foreach (var (lotId, pickShares) in t.LotPicks)
                    {
                        if (want <= Dust) break;
                        var i = lots.FindIndex(l => l.Id == lotId);
                        if (i < 0) { warnings.Add($"Sale on {t.Date:yyyy-MM-dd}: a chosen lot isn't held any more; the oldest shares were used instead."); continue; }
                        var already = taken.Where(x => x.Index == i).Sum(x => x.Shares);
                        var n = Math.Min(Math.Min(pickShares, lots[i].Shares - already), want);
                        if (n <= 0) continue;
                        taken.Add((i, n));
                        want -= n;
                    }
                    // …then the oldest.
                    foreach (var i in Enumerable.Range(0, lots.Count).OrderBy(i => lots[i].Acquired).ThenBy(i => lots[i].Id))
                    {
                        if (want <= Dust) break;
                        var left = lots[i].Shares - taken.Where(x => x.Index == i).Sum(x => x.Shares);
                        if (left <= Dust) continue;
                        var n = Math.Min(left, want);
                        taken.Add((i, n));
                        want -= n;
                    }
                    if (want > Dust)
                        warnings.Add($"{(sale ? "Sale" : "Transfer out")} on {t.Date:yyyy-MM-dd} is for {Fmt(t.Shares)} shares, but only {Fmt(t.Shares - want)} were held then.");

                    foreach (var (i, n) in taken)
                    {
                        var lot = lots[i];
                        var cost = lot.Shares == 0 ? 0 : lot.Cost * n / lot.Shares;
                        lots[i] = lot with { Shares = lot.Shares - n, Cost = lot.Cost - cost };
                        if (sale)
                        {
                            // Proceeds per share of the whole sale: if it's for more shares than are on
                            // record (a purchase is missing), only the known shares' part counts.
                            var proceeds = t.Shares == 0 ? 0 : proceedsTotal * n / t.Shares;
                            realized.Add(new RealizedPart(t.Id, t.Date, lot.Id, lot.Acquired, n, Round(proceeds), Round(cost),
                                LongTerm: t.Date > lot.Acquired.AddYears(1)));
                        }
                    }
                    lots.RemoveAll(l => l.Shares <= Dust);
                    break;
                }
            }
            var (sh, co) = (lots.Sum(l => l.Shares), lots.Sum(l => l.Cost));
            if (timeline.Count > 0 && timeline[^1].Item1 == t.Date) timeline[^1] = (t.Date, sh, co);
            else timeline.Add((t.Date, sh, co));
        }

        return new LedgerResult(
            lots.Select(l => new OpenLot(l.Id, l.Acquired, l.Shares, Round(l.Cost))).ToList(),
            realized, income, timeline, warnings);
    }

    /// <summary>Shares held at the end of a day, from the timeline.</summary>
    public static decimal SharesOn(IReadOnlyList<(DateOnly Date, decimal Shares, decimal Cost)> timeline, DateOnly day)
    {
        decimal shares = 0;
        foreach (var p in timeline) { if (p.Date > day) break; shares = p.Shares; }
        return shares;
    }

    /// <summary>Cost basis held at the end of a day, from the timeline.</summary>
    public static decimal CostOn(IReadOnlyList<(DateOnly Date, decimal Shares, decimal Cost)> timeline, DateOnly day)
    {
        decimal cost = 0;
        foreach (var p in timeline) { if (p.Date > day) break; cost = p.Cost; }
        return cost;
    }

    private static decimal Round(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);
    private static string Fmt(decimal d) => d.ToString("0.####");
}
