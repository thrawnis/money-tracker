using MoneyTracker.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class CashFlowEverydayTests
{
    [Fact]
    public void Weekly_estimate_is_ninety_days_of_spending_scaled_to_a_week()
    {
        // $900 out over 90 days = $10/day = $70/week; money in is ignored.
        Assert.Equal(70m, CashFlowForecast.WeeklyFromHistory([-400m, -500m, 250m]));
        Assert.Equal(0m, CashFlowForecast.WeeklyFromHistory([]));
    }

    [Fact]
    public void Spreads_weekly_items_with_a_part_week_at_the_end()
    {
        var today = new DateOnly(2026, 12, 1);
        var ev = CashFlowForecast.EverydayEvents(70m, today, today.AddDays(30));
        Assert.Equal(5, ev.Count);
        Assert.All(ev.Take(4), e => Assert.Equal(-70m, e.Amount));
        Assert.Equal(new DateOnly(2026, 12, 29), ev[3].Date);
        Assert.Equal(-20m, ev[4].Amount);           // 2 days of $10
        Assert.Equal(-300m, ev.Sum(e => e.Amount)); // 30 days of $10
    }

    [Fact]
    public void No_items_without_spending() =>
        Assert.Empty(CashFlowForecast.EverydayEvents(0m, new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 1)));
}
