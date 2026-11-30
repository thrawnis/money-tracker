using FluentAssertions;
using MoneyTracker.Models;
using MoneyTracker.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class InvestmentCsvParserTests
{
    private const string Fidelity = """
        Brokerage Account History
        Account: Individual ...1234

        Run Date,Action,Symbol,Description,Type,Quantity,Price ($),Commission ($),Fees ($),Amount ($),Settlement Date
        11/03/2026,YOU BOUGHT VANGUARD TOTAL BOND MARKET ETF (BND) (Cash),BND,VANGUARD TOTAL BOND MKT ETF,Cash,12,72.50,1.00,0.05,-871.05,11/04/2026
        11/10/2026,DIVIDEND RECEIVED VANGUARD TOTAL BOND (BND) (Cash),BND,VANGUARD TOTAL BOND MKT ETF,Cash,,,,,3.10,
        11/12/2026,REINVESTMENT VANGUARD TOTAL BOND (BND) (Cash),BND,VANGUARD TOTAL BOND MKT ETF,Cash,0.043,72.00,,,-3.10,
        11/14/2026,ELECTRONIC FUNDS TRANSFER RECEIVED (Cash),,No Description,Cash,,,,,500.00,
        11/20/2026,YOU SOLD MICROSOFT CORP (MSFT) (Cash),MSFT,MICROSOFT CORP,Cash,-2,410.00,0.00,0.02,819.98,11/21/2026

        "Disclaimer text here"
        """;

    [Fact]
    public void Reads_a_fidelity_style_export_after_its_preamble()
    {
        var rows = InvestmentCsvParser.Parse(Fidelity);
        rows.Should().HaveCount(5);
        rows[0].Should().Match<ParsedTradeRow>(r => r.Type == InvestmentTradeType.Buy && r.Symbol == "BND" && r.Shares == 12 && r.Price == 72.50m && r.Fees == 1.05m);
        rows[1].Should().Match<ParsedTradeRow>(r => r.Type == InvestmentTradeType.Dividend && r.Amount == 3.10m);
        rows[2].Should().Match<ParsedTradeRow>(r => r.Type == InvestmentTradeType.Reinvest && r.Shares == 0.043m && r.Amount == 3.10m);
        rows[3].Type.Should().BeNull();
        rows[3].Skip.Should().Contain("cash transfer");
        rows[4].Should().Match<ParsedTradeRow>(r => r.Type == InvestmentTradeType.Sell && r.Shares == 2 && r.Price == 410m && r.Fees == 0.02m);
    }

    [Fact]
    public void Reads_a_schwab_style_export_with_as_of_dates_and_dollar_signs()
    {
        var csv = """
            "Date","Action","Symbol","Description","Quantity","Price","Fees & Comm","Amount"
            "06/10/2024 as of 06/07/2024","Buy","AAPL","APPLE INC","10","$190.50","","-$1,905.00"
            "06/12/2024","Qualified Dividend","AAPL","APPLE INC","","","","$2.50"
            "06/14/2024","Sell","AAPL","APPLE INC","4","$200.00","$0.01","$799.99"
            """;
        var rows = InvestmentCsvParser.Parse(csv);
        rows.Select(r => r.Type).Should().Equal(InvestmentTradeType.Buy, InvestmentTradeType.Dividend, InvestmentTradeType.Sell);
        rows[0].Date.Should().Be(new DateOnly(2024, 6, 10));
        rows[0].Price.Should().Be(190.50m);
        rows[2].Fees.Should().Be(0.01m);
    }

    [Fact]
    public void Missing_price_is_worked_out_from_the_amount()
    {
        var rows = InvestmentCsvParser.Parse("Date,Action,Symbol,Quantity,Amount\n2024-01-05,Buy,VTI,4,-1000\n");
        rows.Single().Price.Should().Be(250m);
    }

    [Fact]
    public void Rejects_a_file_without_the_needed_columns()
    {
        var act = () => InvestmentCsvParser.Parse("Name,Value\nfoo,1\n");
        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Fingerprints_ignore_row_position_but_tell_identical_rows_apart()
    {
        var a = InvestmentCsvParser.Parse("Date,Action,Symbol,Quantity,Price\n2024-01-05,Buy,VTI,1,100\n2024-01-05,Buy,VTI,1,100\n");
        var b = InvestmentCsvParser.Parse("Date,Action,Symbol,Quantity,Price\n2024-02-01,Buy,BND,3,70\n2024-01-05,Buy,VTI,1,100\n2024-01-05,Buy,VTI,1,100\n");
        var ka = ParsedTradeRow.Keys(a);
        var kb = ParsedTradeRow.Keys(b);
        ka[0].Should().NotBe(ka[1]);          // two real identical buys
        kb.Skip(1).Should().Equal(ka);        // same trades in a longer, reordered export match
    }
}
