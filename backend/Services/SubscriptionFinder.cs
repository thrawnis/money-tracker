namespace MoneyTracker.Services;

/// <summary>
/// Spots repeating charges ("subscriptions") in a list of payments: the same
/// payee charging at a steady rhythm — weekly, monthly, quarterly or yearly —
/// for a similar amount. Pure and deterministic (no database), so it's unit
/// tested directly; SubscriptionsController feeds it the user's transactions.
/// </summary>
public static class SubscriptionFinder
{
    /// <summary>One payment (money out), already decrypted.</summary>
    public record Charge(int TransactionId, int PayeeId, string Payee, DateOnly Date, decimal Amount, int AccountId, string Account);

    public enum Cadence { Weekly, Monthly, Quarterly, Yearly }

    public record Found(
        int PayeeId, string Payee, Cadence Cadence,
        /// <summary>The latest charge (a positive number).</summary>
        decimal Amount,
        /// <summary>The charge before it changed, when the latest one differs by more than 1%.</summary>
        decimal? PreviousAmount,
        DateOnly? ChangedOn,
        decimal YearlyCost, DateOnly FirstSeen, DateOnly LastCharged, DateOnly NextExpected,
        int Count, bool Active, int AccountId, string Account, List<int> TransactionIds)
    {
        public bool PriceUp => PreviousAmount is decimal p && Amount > p;
    }

    private static (int Min, int Max, int Days, decimal PerYear) Window(Cadence c) => c switch
    {
        Cadence.Weekly => (5, 9, 7, 52m),
        Cadence.Monthly => (25, 36, 30, 12m),
        Cadence.Quarterly => (80, 100, 91, 4m),
        _ => (340, 390, 365, 1m),
    };

    /// <param name="today">The user's today, to tell active from stopped.</param>
    public static List<Found> Find(IEnumerable<Charge> charges, DateOnly today)
    {
        var result = new List<Found>();
        foreach (var g in charges.Where(c => c.Amount != 0).GroupBy(c => c.PayeeId))
        {
            // Several charges on one day (e.g. two family plans) are one billing.
            var byDay = g.GroupBy(c => c.Date).OrderBy(d => d.Key)
                .Select(d => (Date: d.Key, Amount: Math.Abs(d.Sum(c => c.Amount)), Items: d.ToList())).ToList();
            if (byDay.Count < 2) continue;

            var gaps = byDay.Zip(byDay.Skip(1), (a, b) => b.Date.DayNumber - a.Date.DayNumber).ToList();
            var median = gaps.OrderBy(x => x).ElementAt(gaps.Count / 2);
            Cadence? cadence = null;
            foreach (var c in Enum.GetValues<Cadence>())
            {
                var w = Window(c);
                if (median >= w.Min && median <= w.Max) { cadence = c; break; }
            }
            if (cadence is not Cadence cad) continue;
            var win = Window(cad);

            // Enough billings for the rhythm to mean something, and most gaps fit it.
            var needed = cad == Cadence.Yearly ? 2 : 3;
            if (byDay.Count < needed) continue;
            var fitting = gaps.Count(x => x >= win.Min && x <= win.Max);
            if (fitting < Math.Ceiling(gaps.Count * 0.7)) continue;

            // Similar amounts: most within 25% of the typical (median) charge.
            var amounts = byDay.Select(d => d.Amount).OrderBy(a => a).ToList();
            var typical = amounts[amounts.Count / 2];
            if (typical == 0) continue;
            var similar = byDay.Count(d => Math.Abs(d.Amount - typical) <= typical * 0.25m);
            if (similar < Math.Ceiling(byDay.Count * 0.7)) continue;

            var last = byDay[^1];
            // Price change: the latest charge vs the one before it.
            var prev = byDay[^2];
            decimal? previousAmount = Math.Abs(last.Amount - prev.Amount) > prev.Amount * 0.01m ? prev.Amount : null;

            var next = last.Date.AddDays(win.Days);
            if (cad == Cadence.Monthly) next = last.Date.AddMonths(1);
            else if (cad == Cadence.Quarterly) next = last.Date.AddMonths(3);
            else if (cad == Cadence.Yearly) next = last.Date.AddYears(1);
            // Active while the next charge isn't overdue by more than half a period.
            var active = today.DayNumber - next.DayNumber <= win.Days / 2;

            var lastItem = last.Items[^1];
            result.Add(new Found(g.Key, lastItem.Payee, cad, last.Amount, previousAmount,
                previousAmount is null ? null : last.Date,
                Math.Round(last.Amount * win.PerYear, 2), byDay[0].Date, last.Date, next, byDay.Count, active,
                lastItem.AccountId, lastItem.Account, byDay.SelectMany(d => d.Items.Select(i => i.TransactionId)).ToList()));
        }
        return result.OrderByDescending(f => f.Active).ThenByDescending(f => f.YearlyCost).ToList();
    }
}
