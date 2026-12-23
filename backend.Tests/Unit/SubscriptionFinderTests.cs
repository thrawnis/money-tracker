using MoneyTracker.Services;
using Xunit;
using static MoneyTracker.Services.SubscriptionFinder;

namespace MoneyTracker.Tests.Unit;

public class SubscriptionFinderTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static int _id;

    private static IEnumerable<Charge> Monthly(int payee, string name, DateOnly start, int count, decimal amount, decimal? from = null, int changeAt = int.MaxValue) =>
        Enumerable.Range(0, count).Select(i => new Charge(++_id, payee, name, start.AddMonths(i), -(i >= changeAt ? from!.Value : amount), 1, "Checking"));

    [Fact]
    public void Finds_a_monthly_subscription_with_yearly_cost_and_next_date()
    {
        var f = Find(Monthly(1, "Netflix", new DateOnly(2026, 1, 15), 12, 15.49m), Today).Single();
        Assert.Equal(Cadence.Monthly, f.Cadence);
        Assert.Equal(15.49m, f.Amount);
        Assert.Equal(185.88m, f.YearlyCost);
        Assert.Equal(new DateOnly(2027, 1, 15), f.NextExpected);
        Assert.True(f.Active);
        Assert.Null(f.PreviousAmount);
    }

    [Fact]
    public void Flags_a_price_increase()
    {
        var f = Find(Monthly(2, "Spotify", new DateOnly(2026, 1, 3), 12, 10.99m, 11.99m, changeAt: 11), Today).Single();
        Assert.True(f.PriceUp);
        Assert.Equal(10.99m, f.PreviousAmount);
        Assert.Equal(11.99m, f.Amount);
        Assert.Equal(new DateOnly(2026, 12, 3), f.ChangedOn);
    }

    [Fact]
    public void Marks_a_stopped_subscription_inactive()
    {
        var f = Find(Monthly(3, "Gym", new DateOnly(2025, 6, 1), 6, 40m), Today).Single();
        Assert.False(f.Active);
    }

    [Fact]
    public void Finds_yearly_from_two_charges()
    {
        var charges = new[]
        {
            new Charge(1, 4, "Domain", new DateOnly(2025, 3, 10), -20m, 1, "Card"),
            new Charge(2, 4, "Domain", new DateOnly(2026, 3, 11), -20m, 1, "Card"),
        };
        var f = Find(charges, Today).Single();
        Assert.Equal(Cadence.Yearly, f.Cadence);
        Assert.Equal(20m, f.YearlyCost);
        Assert.True(f.Active);
    }

    [Fact]
    public void Ignores_irregular_spending()
    {
        // Groceries: frequent, varied amounts and gaps.
        var days = new[] { 1, 4, 9, 11, 20, 23, 31, 40, 44, 58 };
        var amounts = new[] { 82m, 15m, 140m, 33m, 61m, 9m, 120m, 47m, 210m, 18m };
        var charges = days.Select((d, i) => new Charge(i + 1, 5, "Grocer", new DateOnly(2026, 10, 1).AddDays(d), -amounts[i], 1, "Checking"));
        Assert.Empty(Find(charges, Today));
    }

    [Fact]
    public void Needs_three_monthly_charges()
    {
        Assert.Empty(Find(Monthly(6, "Trial", new DateOnly(2026, 10, 1), 2, 9.99m), Today));
    }
}
