using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>A CSV row read as a trade, or the reason it can't be.</summary>
public record ParsedTradeRow(
    int Row, DateOnly? Date, InvestmentTradeType? Type, string? Symbol, string? Name,
    decimal Shares, decimal? Price, decimal Fees, decimal? Amount, string Action, string? Skip)
{
    /// <summary>
    /// The trade's fingerprint (not its row number, so a newer export with more rows
    /// still matches). <paramref name="occurrence"/> tells apart identical trades in one
    /// file (two equal buys the same day are two real trades).
    /// </summary>
    public string KeyFor(int occurrence) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('|', Date?.ToString("yyyy-MM-dd"), Type, Symbol, Shares.ToString("0.########", CultureInfo.InvariantCulture),
            Price?.ToString("0.######", CultureInfo.InvariantCulture), Amount?.ToString("0.##", CultureInfo.InvariantCulture), occurrence))))[..40];

    /// <summary>Fingerprints for a whole file, numbering repeats in file order.</summary>
    public static List<string> Keys(IReadOnlyList<ParsedTradeRow> rows)
    {
        var seen = new Dictionary<string, int>();
        return rows.Select(r =>
        {
            var basis = r.KeyFor(0);
            var n = seen[basis] = seen.GetValueOrDefault(basis) + 1;
            return n == 1 ? basis : r.KeyFor(n);
        }).ToList();
    }
}

/// <summary>
/// Reads brokerage transaction exports (CSV). Finds the header row (exports
/// often start with a few lines of account info), maps common column names
/// (Fidelity, Schwab, Vanguard, E*TRADE and generic "Date, Action, Symbol,
/// Quantity, Price, Fees, Amount"), and turns each row's action into a trade
/// type. Rows that aren't trades (cash moves, interest, fees on their own)
/// come back with a reason and are not imported.
/// </summary>
public static class InvestmentCsvParser
{
    private static readonly string[] DateCols = ["trade date", "run date", "date", "transaction date", "settlement date", "activity date"];
    private static readonly string[] ActionCols = ["action", "transaction type", "type", "activity", "transaction", "description of transaction"];
    private static readonly string[] SymbolCols = ["symbol", "ticker", "security symbol", "symbol/cusip"];
    private static readonly string[] NameCols = ["description", "security description", "investment name", "security name", "name"];
    private static readonly string[] QtyCols = ["quantity", "shares", "qty", "units"];
    private static readonly string[] PriceCols = ["price", "price ($)", "share price", "price per share", "execution price"];
    private static readonly string[] FeeCols = ["fees & comm", "fees & commissions", "commission ($)", "commission", "fees ($)", "fees", "commissions and fees"];
    private static readonly string[] AmountCols = ["amount", "amount ($)", "net amount", "principal amount", "total"];

    public static List<ParsedTradeRow> Parse(string text)
    {
        var lines = ReadCsv(text);
        var headerAt = lines.FindIndex(l =>
            Find(l, DateCols) >= 0 && Find(l, SymbolCols) >= 0 && (Find(l, ActionCols) >= 0 || Find(l, QtyCols) >= 0));
        if (headerAt < 0) throw new FormatException("This doesn't look like a brokerage transactions file: no header row with Date, Symbol and Action/Quantity columns was found.");
        var h = lines[headerAt];
        int date = Find(h, DateCols), action = Find(h, ActionCols), symbol = Find(h, SymbolCols), name = Find(h, NameCols, exclude: action),
            qty = Find(h, QtyCols), price = Find(h, PriceCols), amount = Find(h, AmountCols);
        // Some exports split commission and fees into two columns: add them all up.
        var feeCols = FeeCols.Select(n => h.FindIndex(c => c.Trim().ToLowerInvariant() == n)).Where(i => i >= 0).Distinct().ToList();

        var rows = new List<ParsedTradeRow>();
        for (var i = headerAt + 1; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.All(string.IsNullOrWhiteSpace)) continue;
            string Cell(int c) => c >= 0 && c < l.Count ? l[c].Trim() : "";
            var act = Cell(action);
            var d = ParseDate(Cell(date));
            if (d is null)
            {
                // Footers ("Totals", disclaimers) end the data.
                if (rows.Count > 0 && Cell(symbol) == "") break;
                rows.Add(new(i + 1, null, null, null, null, 0, null, 0, null, act, "No readable date."));
                continue;
            }
            var sym = Cell(symbol).Trim().ToUpperInvariant();
            var q = Num(Cell(qty)); var p = Num(Cell(price)); var amt = Num(Cell(amount));
            decimal? f = feeCols.Count == 0 ? null : feeCols.Sum(c => Math.Abs(Num(Cell(c)) ?? 0));
            var desc = name >= 0 ? Cell(name) : null;
            var (type, skip) = Classify(act, q, amt);
            if (type is not null && string.IsNullOrEmpty(sym)) skip = "No symbol.";
            if (type is InvestmentTradeType.Buy or InvestmentTradeType.Sell or InvestmentTradeType.Reinvest or InvestmentTradeType.TransferIn or InvestmentTradeType.TransferOut
                && (q is null || q == 0)) skip ??= "No share quantity.";
            if (type is InvestmentTradeType.Split) skip ??= "Splits need a ratio — add this one by hand.";
            if (type is InvestmentTradeType.Dividend && (amt is null || amt == 0)) skip ??= "No dividend amount.";
            // A missing price on a buy/sell: work it out from the amount.
            var shares = Math.Abs(q ?? 0);
            if (p is null && amt is decimal a && shares > 0 && type is InvestmentTradeType.Buy or InvestmentTradeType.Sell or InvestmentTradeType.Reinvest)
                p = Math.Round(Math.Abs(a) / shares, 6);
            rows.Add(new(i + 1, d, skip is null ? type : null, sym.Length > 0 ? sym : null, string.IsNullOrWhiteSpace(desc) ? null : desc,
                shares, p is decimal pp ? Math.Abs(pp) : null, Math.Abs(f ?? 0),
                type is InvestmentTradeType.Dividend or InvestmentTradeType.Reinvest && amt is decimal am ? Math.Abs(am) : null,
                act, skip ?? (type is null ? "Not a trade (" + (act.Length > 0 ? act : "no action") + ")." : null)));
        }
        return rows;
    }

    /// <summary>Action text → trade type. Order matters: "reinvest" before "dividend", "buy".</summary>
    public static (InvestmentTradeType? Type, string? Skip) Classify(string action, decimal? qty, decimal? amount)
    {
        var a = action.ToLowerInvariant();
        bool Has(params string[] w) => w.Any(a.Contains);
        if (Has("reinvest")) return (InvestmentTradeType.Reinvest, null);
        if (Has("split")) return (InvestmentTradeType.Split, null);
        if (Has("dividend", "distribution", "cap gain", "capital gain", "div ")) return (InvestmentTradeType.Dividend, null);
        if (Has("interest")) return (null, "Interest isn't a trade.");
        if (Has("sell", "sold", "redemption", "redeemed")) return (InvestmentTradeType.Sell, null);
        if (Has("buy", "bought", "purchase")) return (InvestmentTradeType.Buy, null);
        if (Has("transfer", "journal", "received", "delivered", "shares in", "shares out", "conversion"))
        {
            if (qty is decimal q && q != 0) return (q > 0 ? InvestmentTradeType.TransferIn : InvestmentTradeType.TransferOut, null);
            return (null, "A cash transfer, not shares.");
        }
        return (null, null);
    }

    private static int Find(List<string> header, string[] names, int exclude = -1)
    {
        var cells = header.Select(c => c.Trim().ToLowerInvariant()).ToList();
        foreach (var n in names)
        {
            var i = cells.FindIndex(c => c == n);
            if (i >= 0 && i != exclude) return i;
        }
        return -1;
    }

    private static DateOnly? ParseDate(string s)
    {
        s = s.Trim();
        // "06/10/2024 as of 06/07/2024" (Schwab) → the first date.
        var space = s.IndexOf(' ');
        if (space > 0) s = s[..space];
        string[] fmts = ["MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd", "MM/dd/yy", "M/d/yy", "dd-MMM-yyyy", "MMM d yyyy"];
        return DateOnly.TryParseExact(s, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static decimal? Num(string s)
    {
        s = s.Trim().Replace("$", "").Replace(",", "");
        if (s is "" or "--" or "-") return null;
        var neg = s.StartsWith('(') && s.EndsWith(')');
        if (neg) s = s[1..^1];
        return decimal.TryParse(s, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d) ? (neg ? -d : d) : null;
    }

    /// <summary>Minimal RFC 4180 reader: quotes, escaped quotes, commas and newlines inside quotes.</summary>
    public static List<List<string>> ReadCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                rows.Add(row); row = [];
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }
}
