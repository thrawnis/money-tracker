using FluentAssertions;
using MoneyTracker.Models;
using MoneyTracker.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class InvestmentLedgerTests
{
    private static readonly IReadOnlyList<(int, decimal)> NoPicks = [];
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static LedgerTrade Buy(int id, string date, decimal shares, decimal price, decimal fees = 0) =>
        new(id, D(date), InvestmentTradeType.Buy, shares, price, fees, null, null, null, NoPicks);
    private static LedgerTrade Sell(int id, string date, decimal shares, decimal price, decimal fees = 0, params (int, decimal)[] picks) =>
        new(id, D(date), InvestmentTradeType.Sell, shares, price, fees, null, null, null, picks);

    [Fact]
    public void Buys_open_lots_with_fees_in_the_cost()
    {
        var r = InvestmentLedger.Run([Buy(1, "2024-01-10", 10, 100, fees: 5), Buy(2, "2024-03-01", 5, 120)]);
        r.Shares.Should().Be(15);
        r.Cost.Should().Be(1605);
        r.Lots.Should().HaveCount(2);
        r.Lots[0].CostPerShare.Should().Be(100.5m);
    }

    [Fact]
    public void Sale_without_picks_takes_the_oldest_shares_first()
    {
        var r = InvestmentLedger.Run([Buy(1, "2023-01-10", 10, 100), Buy(2, "2024-03-01", 10, 150), Sell(3, "2024-06-01", 12, 200)]);
        r.Shares.Should().Be(8);
        r.Cost.Should().Be(1200);                         // 8 left of the $150 lot
        r.Realized.Should().HaveCount(2);
        r.Realized[0].Should().Match<RealizedPart>(p => p.LotTradeId == 1 && p.Shares == 10 && p.Cost == 1000 && p.Proceeds == 2000 && p.LongTerm);
        r.Realized[1].Should().Match<RealizedPart>(p => p.LotTradeId == 2 && p.Shares == 2 && p.Cost == 300 && p.Proceeds == 400 && !p.LongTerm);
        r.Realized.Sum(p => p.Gain).Should().Be(1100);
    }

    [Fact]
    public void Chosen_lots_are_used_first_then_the_oldest()
    {
        var r = InvestmentLedger.Run([Buy(1, "2023-01-10", 10, 100), Buy(2, "2024-03-01", 10, 150), Sell(3, "2024-06-01", 12, 200, 0, (2, 10))]);
        r.Realized.Select(p => (p.LotTradeId, p.Shares)).Should().Equal((2, 10m), (1, 2m));
        r.Lots.Should().ContainSingle().Which.Should().Match<OpenLot>(l => l.LotTradeId == 1 && l.Shares == 8 && l.Cost == 800);
    }

    [Fact]
    public void Sale_fees_come_off_the_proceeds_split_across_lots()
    {
        var r = InvestmentLedger.Run([Buy(1, "2024-01-01", 5, 10), Buy(2, "2024-01-02", 5, 10), Sell(3, "2024-02-01", 10, 20, fees: 10)]);
        r.Realized.Sum(p => p.Proceeds).Should().Be(190);
        r.Realized.Select(p => p.Proceeds).Should().Equal(95m, 95m);
    }

    [Fact]
    public void Split_multiplies_shares_and_keeps_cost()
    {
        var r = InvestmentLedger.Run([
            Buy(1, "2024-01-01", 10, 300),
            new LedgerTrade(2, D("2024-06-10"), InvestmentTradeType.Split, 0, null, 0, null, 3, null, NoPicks),
            Sell(3, "2024-07-01", 15, 120)]);
        r.Shares.Should().Be(15);
        r.Cost.Should().Be(1500);
        r.Realized.Single().Cost.Should().Be(1500);
        r.Realized.Single().Gain.Should().Be(300);
    }

    [Fact]
    public void Reinvested_dividends_are_income_and_a_new_lot()
    {
        var r = InvestmentLedger.Run([
            Buy(1, "2024-01-01", 10, 50),
            new LedgerTrade(2, D("2024-03-31"), InvestmentTradeType.Reinvest, 0.4m, 50, 0, 20, null, null, NoPicks),
            new LedgerTrade(3, D("2024-06-30"), InvestmentTradeType.Dividend, 0, null, 0, 22, null, null, NoPicks)]);
        r.Shares.Should().Be(10.4m);
        r.Cost.Should().Be(520);
        r.Income.Select(i => i.Amount).Should().Equal(20m, 22m);
        r.Income[0].Reinvested.Should().BeTrue();
    }

    [Fact]
    public void Transfer_in_keeps_its_original_purchase_date_for_holding_period()
    {
        var r = InvestmentLedger.Run([
            new LedgerTrade(1, D("2024-05-01"), InvestmentTradeType.TransferIn, 10, 40, 0, null, null, D("2020-02-02"), NoPicks),
            Sell(2, "2024-06-01", 10, 60)]);
        r.Realized.Single().LongTerm.Should().BeTrue();
        r.Realized.Single().Gain.Should().Be(200);
    }

    [Fact]
    public void Transfer_out_removes_shares_without_a_gain()
    {
        var r = InvestmentLedger.Run([
            Buy(1, "2024-01-01", 10, 10),
            new LedgerTrade(2, D("2024-02-01"), InvestmentTradeType.TransferOut, 4, null, 0, null, null, null, NoPicks)]);
        r.Shares.Should().Be(6);
        r.Cost.Should().Be(60);
        r.Realized.Should().BeEmpty();
    }

    [Fact]
    public void Selling_more_than_held_warns_and_sells_what_there_is()
    {
        var r = InvestmentLedger.Run([Buy(1, "2024-01-01", 5, 10), Sell(2, "2024-02-01", 8, 20)]);
        r.Shares.Should().Be(0);
        r.Realized.Single().Shares.Should().Be(5);
        r.Realized.Single().Proceeds.Should().Be(100);
        r.Warnings.Should().ContainSingle().Which.Should().Contain("only 5");
    }

    [Fact]
    public void A_same_day_split_applies_before_that_days_sale()
    {
        var r = InvestmentLedger.Run([
            Buy(1, "2024-01-01", 10, 100),
            Sell(3, "2024-06-10", 20, 50),
            new LedgerTrade(2, D("2024-06-10"), InvestmentTradeType.Split, 0, null, 0, null, 2, null, NoPicks)]);
        r.Shares.Should().Be(0);
        r.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Timeline_gives_shares_and_cost_on_any_day()
    {
        var r = InvestmentLedger.Run([Buy(1, "2024-01-10", 10, 100), Sell(2, "2024-03-01", 4, 120)]);
        InvestmentLedger.SharesOn(r.Timeline, D("2024-01-09")).Should().Be(0);
        InvestmentLedger.SharesOn(r.Timeline, D("2024-02-01")).Should().Be(10);
        InvestmentLedger.SharesOn(r.Timeline, D("2024-03-01")).Should().Be(6);
        InvestmentLedger.CostOn(r.Timeline, D("2024-12-31")).Should().Be(600);
    }
}
