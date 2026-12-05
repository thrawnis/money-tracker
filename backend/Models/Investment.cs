using System.ComponentModel.DataAnnotations;

namespace MoneyTracker.Models;

public enum InvestmentTradeType
{
    /// <summary>Bought shares: opens a lot (cost = shares × price + fees).</summary>
    Buy,
    /// <summary>Sold shares: closes shares from lots (chosen ones, else oldest first) and realizes a gain or loss.</summary>
    Sell,
    /// <summary>Cash dividend or distribution paid out (income; no shares change).</summary>
    Dividend,
    /// <summary>Dividend reinvested: income, and a new lot of the shares it bought.</summary>
    Reinvest,
    /// <summary>Stock split (or reverse split): every open lot's shares × ratio, same total cost.</summary>
    Split,
    /// <summary>Shares moved in from elsewhere, with their original cost and purchase date.</summary>
    TransferIn,
    /// <summary>Shares moved out (to another brokerage): closed like a sale, but no gain is realized.</summary>
    TransferOut,
}

/// <summary>
/// One investment trade or event in an account (buy, sell, dividend, split…).
/// The symbol, security name and notes are encrypted (they say what the user
/// owns); shares, prices and amounts are plaintext like Transaction.Amount.
/// </summary>
public class InvestmentTrade
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;

    public int AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public DateOnly Date { get; set; }
    public InvestmentTradeType Type { get; set; }

    /// <summary>Ticker, upper-case (encrypted).</summary>
    [Required]
    public string SymbolEncrypted { get; set; } = "";
    /// <summary>Security name, e.g. "Vanguard Total Stock Market ETF" (encrypted, optional).</summary>
    public string? NameEncrypted { get; set; }

    /// <summary>Shares bought/sold/reinvested/moved (always positive). Unused for dividends and splits.</summary>
    public decimal Shares { get; set; }
    /// <summary>Price per share (buys, sells, reinvests; a transfer-in's original cost per share).</summary>
    public decimal? Price { get; set; }
    /// <summary>Commission and fees: added to a buy's cost, taken off a sale's proceeds.</summary>
    public decimal Fees { get; set; }
    /// <summary>Cash amount for dividends and reinvested dividends.</summary>
    public decimal? Amount { get; set; }
    /// <summary>Splits: new shares per old share (2 for a 2-for-1, 0.1 for a 1-for-10 reverse split).</summary>
    public decimal? SplitRatio { get; set; }
    /// <summary>Transfer-in: when the shares were originally bought (for holding periods); defaults to Date.</summary>
    public DateOnly? AcquiredDate { get; set; }

    public string? NotesEncrypted { get; set; }

    /// <summary>A fingerprint of the CSV row it was imported from (so the same row isn't imported twice).</summary>
    [MaxLength(64)]
    public string? ImportKey { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Sells/transfers out: the lots chosen (specific identification). Empty = oldest first (FIFO).</summary>
    public List<InvestmentLotPick> LotPicks { get; set; } = [];
}

/// <summary>Part of a sale taken from one purchase lot (a lot is the Buy/Reinvest/TransferIn that opened it).</summary>
public class InvestmentLotPick
{
    public int Id { get; set; }
    public int SellTradeId { get; set; }
    public InvestmentTrade SellTrade { get; set; } = null!;
    public int LotTradeId { get; set; }
    public InvestmentTrade LotTrade { get; set; } = null!;
    /// <summary>Shares taken from that lot, as they are at the time of the sale (after earlier splits).</summary>
    public decimal Shares { get; set; }
}

/// <summary>
/// A security we fetch prices for. Market data is public and shared by every
/// user, so symbols here are plaintext (the price service needs them); nothing
/// here says who holds it.
/// </summary>
public class Security
{
    public int Id { get; set; }
    [Required, MaxLength(32)]
    public string Symbol { get; set; } = "";
    [MaxLength(200)]
    public string? Name { get; set; }
    [MaxLength(64)]
    public string? Exchange { get; set; }
    /// <summary>The first and last day prices are stored for.</summary>
    public DateOnly? PricesFrom { get; set; }
    public DateOnly? PricesThrough { get; set; }
    public DateTime? LastFetchedAt { get; set; }
    /// <summary>Why the last fetch failed (e.g. "Unknown symbol"), shown next to the holding.</summary>
    [MaxLength(300)]
    public string? LastError { get; set; }

    /// <summary>The latest intraday price (hourly, stocks/ETFs; mutual funds only price once a day), when it was traded, and the previous close.</summary>
    public decimal? LastPrice { get; set; }
    public DateTime? LastPriceAt { get; set; }
    public decimal? PreviousClose { get; set; }
}

/// <summary>A security's closing price on one day (adjusted close includes splits and dividends, for returns).</summary>
public class SecurityPrice
{
    public int Id { get; set; }
    public int SecurityId { get; set; }
    public Security Security { get; set; } = null!;
    public DateOnly Date { get; set; }
    public decimal Close { get; set; }
    public decimal? AdjClose { get; set; }
}

/// <summary>
/// An intraday price (stocks/ETFs), one per update with a new trade time; kept
/// PRICE_INTRADAY_HISTORY_DAYS days (default 7) for the 1-day and 5-day price charts.
/// </summary>
public class SecurityQuote
{
    public int Id { get; set; }
    public int SecurityId { get; set; }
    public Security Security { get; set; } = null!;
    /// <summary>When it traded (UTC).</summary>
    public DateTime At { get; set; }
    public decimal Price { get; set; }
}
