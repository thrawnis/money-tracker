using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;
using MoneyTracker.Services;

namespace MoneyTracker.Controllers;

/// <summary>
/// The Investments page: portfolio, holdings, value over time, one security's
/// detail (price trend, lots, trades), realized gains, and recording or
/// importing trades. Everything is the signed-in user's own (UserId).
/// </summary>
[ApiController]
[Authorize]
[Route("api/investments")]
public class InvestmentsController(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    IEncryptionService encryption,
    InvestmentPortfolio portfolio,
    PriceService prices,
    PriceRefreshQueue priceQueue,
    IAuditService audit) : ControllerBase
{
    private async Task<ApplicationUser?> CurrentUserAsync() =>
        User.FindFirstValue(ClaimTypes.NameIdentifier) is string id ? await userManager.FindByIdAsync(id) : null;

    private static DateOnly Today(ApplicationUser u) => UserClock.Today(u);

    private static DateOnly PeriodStart(string? period, DateOnly today) => (period ?? "1Y").ToUpperInvariant() switch
    {
        "1D" => today.AddDays(-7),    // daily fallback when there are no intraday prices (mutual funds)
        "5D" => today.AddDays(-10),
        "1W" => today.AddDays(-7),
        "1M" => today.AddMonths(-1),
        "3M" => today.AddMonths(-3),
        "6M" => today.AddMonths(-6),
        "YTD" => new DateOnly(today.Year, 1, 1),
        "5Y" => today.AddYears(-5),
        "MAX" => new DateOnly(1990, 1, 1),
        _ => today.AddYears(-1),
    };

    // ── Portfolio ────────────────────────────────────────────────────────────

    [HttpGet]
    public async Task<IActionResult> Overview([FromQuery] int? accountId)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var data = await portfolio.LoadAsync(user, accountId);
        var today = Today(user);
        var yearStart = new DateOnly(today.Year, 1, 1);
        var yearAgo = today.AddYears(-1);

        var held = data.Positions.Where(p => p.Shares != 0 || p.Source == "bank").ToList();
        // Holdings that arrived through bank sync (or older trades) without prices yet: fetch them soon.
        var unpriced = held.Select(p => p.Symbol).Where(sym => PriceService.LooksLikeTicker(sym) && !data.Securities.ContainsKey(sym)).Distinct().ToArray();
        if (unpriced.Length > 0) await WantPricesAsync(unpriced);
        var totalValue = held.Sum(p => p.Value ?? 0) + data.Cash.Values.Sum();
        var costKnown = held.Where(p => p.Cost != null).ToList();
        var realized = data.Positions.Where(p => p.Ledger != null).SelectMany(p => p.Ledger!.Realized).ToList();
        var income = data.Positions.Where(p => p.Ledger != null).SelectMany(p => p.Ledger!.Income).ToList();

        return Ok(new
        {
            pricesConfigured = prices.IsConfigured,
            asOf = held.Where(p => p.PriceDate != null).Select(p => p.PriceDate).DefaultIfEmpty().Max(),
            // The latest intraday quote among the holdings (null when only daily closes are in).
            asOfTime = held.Where(p => p.PriceTime != null).Select(p => p.PriceTime).DefaultIfEmpty().Max(),
            refreshMinutes = prices.IsConfigured ? IntradayQuoteService.Minutes(HttpContext.RequestServices.GetRequiredService<IConfiguration>()) : 0,
            totals = new
            {
                value = Math.Round(totalValue, 2),
                cost = Math.Round(costKnown.Sum(p => p.Cost!.Value), 2),
                gain = Math.Round(costKnown.Sum(p => p.Gain ?? 0), 2),
                gainPct = costKnown.Sum(p => p.Cost!.Value) is var c && c != 0 ? Math.Round(costKnown.Sum(p => p.Gain ?? 0) / c * 100, 2) : (decimal?)null,
                costMissing = held.Count(p => p.Cost == null),
                dayChange = held.Any(p => p.DayChange != null) ? Math.Round(held.Sum(p => p.DayChange ?? 0), 2) : (decimal?)null,
                cash = Math.Round(data.Cash.Values.Sum(), 2),
                realizedYtd = Math.Round(realized.Where(r => r.SoldOn >= yearStart).Sum(r => r.Gain), 2),
                realizedAll = Math.Round(realized.Sum(r => r.Gain), 2),
                dividendsYtd = Math.Round(income.Where(i => i.Date >= yearStart).Sum(i => i.Amount), 2),
                dividends12m = Math.Round(income.Where(i => i.Date > yearAgo).Sum(i => i.Amount), 2),
            },
            accounts = data.Accounts.Select(a =>
            {
                var ps = held.Where(p => p.AccountId == a.Id).ToList();
                var v = ps.Sum(p => p.Value ?? 0) + data.Cash.GetValueOrDefault(a.Id);
                return new
                {
                    a.Id, a.Name, a.Synced, value = Math.Round(v, 2),
                    cost = ps.All(p => p.Cost != null) ? Math.Round(ps.Sum(p => p.Cost!.Value) + data.Cash.GetValueOrDefault(a.Id), 2) : (decimal?)null,
                    cash = data.Cash.GetValueOrDefault(a.Id), holdings = ps.Count,
                    bankValue = a.BankValue, bankValueDate = a.BankValueDate,
                };
            }),
            holdings = data.Positions.Select(p => new
            {
                p.AccountId, p.AccountName, p.Symbol, p.Name, p.Shares, p.Cost, p.Price, p.PriceDate, p.PriceTime, p.PriceSource, p.Value,
                p.Gain, p.GainPct, p.DayChange, p.AvgCost, p.Source,
                weight = totalValue != 0 && p.Value is decimal v ? Math.Round(v / totalValue * 100, 2) : (decimal?)null,
                bankShares = p.BankShares, bankValue = p.BankValue,
                // Trades and the brokerage disagree on the share count: worth a look.
                mismatch = p.Source == "both" && p.BankShares is decimal bs && Math.Abs(bs - p.Shares) > 0.0001m,
                realized = p.Ledger?.Realized.Sum(r => r.Gain),
                dividends = p.Ledger?.Income.Sum(i => i.Amount),
                warnings = p.Ledger?.Warnings ?? [],
                priceError = p.PriceError,
                closed = p.Shares == 0 && p.Source != "bank",
            }).OrderBy(h => h.closed).ThenByDescending(h => h.Value ?? 0),
            cash = data.Cash.Select(kv => new { accountId = kv.Key, accountName = data.Accounts.First(a => a.Id == kv.Key).Name, value = kv.Value }),
        });
    }

    /// <summary>Portfolio (or one account / one symbol) value and cost basis over a period.</summary>
    [HttpGet("history")]
    public async Task<IActionResult> History([FromQuery] string? period, [FromQuery] int? accountId, [FromQuery] string? symbol)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var today = Today(user);
        var (dates, value, cost, late) = await portfolio.HistoryAsync(user, PeriodStart(period, today), today, accountId,
            symbol is null ? null : PriceService.Normalize(symbol));
        var first = value.FirstOrDefault(v => v != null);
        var last = value.LastOrDefault(v => v != null);
        return Ok(new
        {
            dates, value, cost,
            lateStarts = late.Select(l => new { account = l.Account, since = l.Since }),
            change = first is decimal f && last is decimal l ? Math.Round(l - f, 2) : (decimal?)null,
            changePct = first is decimal f2 && f2 != 0 && last is decimal l2 ? Math.Round((l2 - f2) / f2 * 100, 2) : (decimal?)null,
        });
    }

    // ── One security ─────────────────────────────────────────────────────────

    [HttpGet("securities/{symbol}")]
    public async Task<IActionResult> Security(string symbol, [FromQuery] string? period, [FromQuery] int? accountId)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var sym = PriceService.Normalize(symbol);
        var today = Today(user);
        var from = PeriodStart(period, today);
        var data = await portfolio.LoadAsync(user, accountId, from);
        var mine = data.Positions.Where(p => p.Symbol == sym).ToList();
        data.Securities.TryGetValue(sym, out var sec);
        var hist = data.PriceHistory.GetValueOrDefault(sym) ?? [];
        var inPeriod = hist.Where(h => h.Date >= from).ToList();
        var yearPrices = (await db.SecurityPrices.AsNoTracking()
            .Where(p => sec != null && p.SecurityId == sec.Id && p.Date > today.AddYears(-1)).Select(p => p.Close).ToListAsync());

        // Return over the period uses adjusted closes (splits and dividends included) when available.
        decimal? Ret(Func<(DateOnly Date, decimal Close, decimal? Adj), decimal?> pick) =>
            inPeriod.Count > 1 && pick(inPeriod[0]) is decimal a && a != 0 && pick(inPeriod[^1]) is decimal b ? Math.Round((b - a) / a * 100, 2) : null;

        // 1D / 5D: the intraday prices kept (PRICE_INTRADAY_HISTORY_DAYS) for the last 1 or 5
        // New York trading days — stocks and ETFs. Without any (mutual funds, or none yet),
        // the daily closes above are shown instead.
        object? intraday = null;
        var p0 = (period ?? "").ToUpperInvariant();
        if (sec is not null && p0 is "1D" or "5D")
        {
            var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
            var quotes = await db.SecurityQuotes.AsNoTracking().Where(q => q.SecurityId == sec.Id).OrderBy(q => q.At).ToListAsync();
            var days = quotes.Select(q => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(q.At, DateTimeKind.Utc), ny)))
                .Distinct().OrderByDescending(d => d).Take(p0 == "1D" ? 1 : 5).ToHashSet();
            var shown = quotes.Where(q => days.Contains(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(q.At, DateTimeKind.Utc), ny)))).ToList();
            if (shown.Count > 0)
            {
                // Change over the day(s): from the close before the first day shown (else the first price).
                var firstDay = days.Min();
                var before = await db.SecurityPrices.AsNoTracking().Where(p => p.SecurityId == sec.Id && p.Date < firstDay)
                    .OrderByDescending(p => p.Date).Select(p => (decimal?)p.Close).FirstOrDefaultAsync();
                var basis = before ?? shown[0].Price;
                intraday = new
                {
                    times = shown.Select(q => DateTime.SpecifyKind(q.At, DateTimeKind.Utc)),
                    price = shown.Select(q => q.Price),
                    changePct = basis != 0 ? Math.Round((shown[^1].Price - basis) / basis * 100, 2) : (decimal?)null,
                    keptDays = PriceService.QuoteHistoryDays(HttpContext.RequestServices.GetRequiredService<IConfiguration>()),
                };
            }
        }

        var dek = user.EncryptedDataKey;
        var trades = data.Trades.Where(kv => kv.Key.Symbol == sym).SelectMany(kv => kv.Value)
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).ToList();
        var accountNames = data.Accounts.ToDictionary(a => a.Id, a => a.Name);
        var lotDates = trades.ToDictionary(t => t.Id, t => t.AcquiredDate ?? t.Date);

        return Ok(new
        {
            symbol = sym,
            name = sec?.Name ?? mine.Select(p => p.Name).FirstOrDefault(n => n != null),
            exchange = sec?.Exchange,
            priceError = sec?.LastError,
            pricesFrom = sec?.PricesFrom,
            prices = new
            {
                dates = inPeriod.Select(p => p.Date), close = inPeriod.Select(p => p.Close),
                changePct = Ret(p => p.Adj ?? p.Close), priceChangePct = Ret(p => p.Close),
                high52 = yearPrices.Count > 0 ? yearPrices.Max() : (decimal?)null, low52 = yearPrices.Count > 0 ? yearPrices.Min() : (decimal?)null,
            },
            intraday,
            positions = mine.Select(p => new
            {
                p.AccountId, p.AccountName, p.Shares, p.Cost, p.Price, p.PriceDate, p.PriceTime, p.PriceSource, p.Value, p.Gain, p.GainPct, p.DayChange, p.AvgCost,
                p.Source, p.BankShares, p.BankValue, p.BankCost,
                warnings = p.Ledger?.Warnings ?? [],
                lots = (p.Ledger?.Lots ?? []).Select(l => new
                {
                    l.LotTradeId, acquired = l.Acquired, l.Shares, cost = l.Cost, costPerShare = Math.Round(l.CostPerShare, 4),
                    value = p.Price is decimal px ? Math.Round(px * l.Shares, 2) : (decimal?)null,
                    gain = p.Price is decimal px2 ? Math.Round(px2 * l.Shares - l.Cost, 2) : (decimal?)null,
                    longTerm = today > l.Acquired.AddYears(1),
                    daysHeld = today.DayNumber - l.Acquired.DayNumber,
                }),
                realized = (p.Ledger?.Realized ?? []).Select(r => new { r.SellTradeId, r.SoldOn, r.LotTradeId, r.Acquired, r.Shares, r.Proceeds, r.Cost, r.Gain, r.LongTerm }),
                dividends = (p.Ledger?.Income ?? []).Select(i => new { i.Date, i.Amount, i.Reinvested }),
            }),
            trades = trades.Select(t => TradeDto(t, dek, accountNames)),
        });
    }

    // ── Realized gains ───────────────────────────────────────────────────────

    [HttpGet("realized")]
    public async Task<IActionResult> Realized([FromQuery] int? year, [FromQuery] int? accountId)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var data = await portfolio.LoadAsync(user, accountId);
        var parts = data.Positions.Where(p => p.Ledger != null)
            .SelectMany(p => p.Ledger!.Realized.Select(r => (p, r))).ToList();
        var years = parts.Select(x => x.r.SoldOn.Year).Distinct().OrderByDescending(y => y).ToList();
        var list = parts.Where(x => year == null || x.r.SoldOn.Year == year).OrderByDescending(x => x.r.SoldOn).ToList();
        var income = data.Positions.Where(p => p.Ledger != null).SelectMany(p => p.Ledger!.Income.Select(i => (p, i)))
            .Where(x => year == null || x.i.Date.Year == year).ToList();
        return Ok(new
        {
            years,
            totals = new
            {
                shortTerm = Math.Round(list.Where(x => !x.r.LongTerm).Sum(x => x.r.Gain), 2),
                longTerm = Math.Round(list.Where(x => x.r.LongTerm).Sum(x => x.r.Gain), 2),
                proceeds = Math.Round(list.Sum(x => x.r.Proceeds), 2),
                cost = Math.Round(list.Sum(x => x.r.Cost), 2),
                dividends = Math.Round(income.Sum(x => x.i.Amount), 2),
            },
            sales = list.Select(x => new
            {
                x.p.AccountId, x.p.AccountName, x.p.Symbol, x.p.Name, x.r.SellTradeId, x.r.SoldOn, x.r.Acquired, x.r.Shares,
                x.r.Proceeds, x.r.Cost, x.r.Gain, x.r.LongTerm,
            }),
            dividends = income.OrderByDescending(x => x.i.Date).Select(x => new { x.p.AccountName, x.p.Symbol, x.i.Date, x.i.Amount, x.i.Reinvested }),
        });
    }

    // ── Trades ───────────────────────────────────────────────────────────────

    private object TradeDto(InvestmentTrade t, string dek, Dictionary<int, string> accountNames) => new
    {
        t.Id, t.AccountId, accountName = accountNames.GetValueOrDefault(t.AccountId), t.Date, type = t.Type.ToString(),
        symbol = encryption.Decrypt(t.SymbolEncrypted, dek), name = encryption.Decrypt(t.NameEncrypted, dek),
        t.Shares, t.Price, t.Fees, t.Amount, t.SplitRatio, t.AcquiredDate, notes = encryption.Decrypt(t.NotesEncrypted, dek),
        total = t.Type switch
        {
            InvestmentTradeType.Buy => Math.Round(t.Shares * (t.Price ?? 0) + t.Fees, 2),
            InvestmentTradeType.Sell => Math.Round(t.Shares * (t.Price ?? 0) - t.Fees, 2),
            InvestmentTradeType.Dividend or InvestmentTradeType.Reinvest => t.Amount,
            InvestmentTradeType.TransferIn => Math.Round(t.Shares * (t.Price ?? 0), 2),
            _ => (decimal?)null,
        },
        lotPicks = t.LotPicks.Select(p => new { p.LotTradeId, p.Shares }),
        imported = t.ImportKey != null,
    };

    [HttpGet("trades")]
    public async Task<IActionResult> Trades([FromQuery] int? accountId, [FromQuery] string? symbol)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;
        var names = await db.Accounts.AsNoTracking().Where(a => a.UserId == user.Id).ToDictionaryAsync(a => a.Id, a => a.Name);
        var rows = await db.InvestmentTrades.AsNoTracking().Include(t => t.LotPicks)
            .Where(t => t.UserId == user.Id && (accountId == null || t.AccountId == accountId))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).ToListAsync();
        var sym = symbol is null ? null : PriceService.Normalize(symbol);
        return Ok(rows.Where(t => sym == null || PriceService.Normalize(encryption.Decrypt(t.SymbolEncrypted, dek) ?? "") == sym)
            .Select(t => TradeDto(t, dek, names)));
    }

    /// <summary>Lots a sale on this date could come from (for choosing lots), as they stand just before it.</summary>
    [HttpGet("lots")]
    public async Task<IActionResult> Lots([FromQuery] int accountId, [FromQuery] string symbol, [FromQuery] DateOnly date, [FromQuery] int? excludeTradeId)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.UserId == user.Id)) return NotFound();
        var sym = PriceService.Normalize(symbol);
        var dek = user.EncryptedDataKey;
        var trades = (await db.InvestmentTrades.AsNoTracking().Include(t => t.LotPicks)
                .Where(t => t.UserId == user.Id && t.AccountId == accountId && t.Date <= date && t.Id != (excludeTradeId ?? 0)).ToListAsync())
            .Where(t => PriceService.Normalize(encryption.Decrypt(t.SymbolEncrypted, dek) ?? "") == sym).ToList();
        var r = InvestmentLedger.Run(trades.Select(portfolio.ToLedger));
        return Ok(r.Lots.Select(l => new { l.LotTradeId, acquired = l.Acquired, l.Shares, cost = l.Cost, costPerShare = Math.Round(l.CostPerShare, 4) }));
    }

    public record LotPickDto(int LotTradeId, decimal Shares);
    public record TradeInput(int AccountId, DateOnly Date, string Type, string Symbol, string? Name, decimal? Shares, decimal? Price,
        decimal? Fees, decimal? Amount, decimal? SplitRatio, DateOnly? AcquiredDate, string? Notes, List<LotPickDto>? LotPicks);

    private async Task<(InvestmentTradeType Type, string? Error)> ValidateAsync(ApplicationUser user, TradeInput dto, int? editingId)
    {
        if (!Enum.TryParse<InvestmentTradeType>(dto.Type, true, out var type)) return (default, "Choose what kind of trade this is.");
        if (!await db.Accounts.AnyAsync(a => a.Id == dto.AccountId && a.UserId == user.Id)) return (type, "Choose one of your accounts.");
        var sym = PriceService.Normalize(dto.Symbol ?? "");
        if (sym.Length is 0 or > 32 || !PriceService.LooksLikeTicker(sym) && !sym.Equals("CASH", StringComparison.OrdinalIgnoreCase)) return (type, "Enter the symbol (ticker), e.g. VTI.");
        if (dto.Date > Today(user).AddDays(1)) return (type, "The date can't be in the future.");
        if (dto.Date < new DateOnly(1950, 1, 1)) return (type, "That date is too far back.");
        switch (type)
        {
            case InvestmentTradeType.Buy or InvestmentTradeType.Sell or InvestmentTradeType.Reinvest or InvestmentTradeType.TransferIn or InvestmentTradeType.TransferOut:
                if (dto.Shares is not > 0) return (type, "Enter how many shares.");
                if (type is not InvestmentTradeType.TransferOut && dto.Price is not >= 0 && !(type == InvestmentTradeType.Reinvest && dto.Amount > 0))
                    return (type, type == InvestmentTradeType.TransferIn ? "Enter the original cost per share." : "Enter the price per share.");
                break;
            case InvestmentTradeType.Dividend:
                if (dto.Amount is not > 0) return (type, "Enter the dividend amount.");
                break;
            case InvestmentTradeType.Split:
                if (dto.SplitRatio is not > 0) return (type, "Enter the split ratio as new shares per old share (2 for a 2-for-1).");
                break;
        }
        if (dto.Fees is < 0) return (type, "Fees can't be negative.");
        if (dto.LotPicks is { Count: > 0 })
        {
            if (type is not (InvestmentTradeType.Sell or InvestmentTradeType.TransferOut)) return (type, "Only sales can choose lots.");
            if (dto.LotPicks.Any(p => p.Shares <= 0)) return (type, "Chosen lots need a share count above zero.");
            if (dto.LotPicks.Sum(p => p.Shares) > (dto.Shares ?? 0) + 0.0000001m) return (type, "The chosen lots add up to more shares than this sale.");
            var lotIds = dto.LotPicks.Select(p => p.LotTradeId).ToList();
            var lots = await db.InvestmentTrades.AsNoTracking().Where(t => lotIds.Contains(t.Id) && t.UserId == user.Id && t.AccountId == dto.AccountId).ToListAsync();
            if (lots.Count != lotIds.Distinct().Count()
                || lots.Any(l => l.Id == editingId || l.Date > dto.Date || l.Type is not (InvestmentTradeType.Buy or InvestmentTradeType.Reinvest or InvestmentTradeType.TransferIn)
                    || PriceService.Normalize(encryption.Decrypt(l.SymbolEncrypted, user.EncryptedDataKey) ?? "") != sym))
                return (type, "A chosen lot isn't an earlier purchase of this symbol in this account.");
        }
        return (type, null);
    }

    private void Apply(InvestmentTrade t, TradeInput dto, InvestmentTradeType type, string dek)
    {
        t.AccountId = dto.AccountId; t.Date = dto.Date; t.Type = type;
        t.SymbolEncrypted = encryption.Encrypt(PriceService.Normalize(dto.Symbol), dek)!;
        t.NameEncrypted = string.IsNullOrWhiteSpace(dto.Name) ? null : encryption.Encrypt(dto.Name.Trim(), dek);
        t.NotesEncrypted = string.IsNullOrWhiteSpace(dto.Notes) ? null : encryption.Encrypt(dto.Notes.Trim(), dek);
        var shareTrade = type is not (InvestmentTradeType.Dividend or InvestmentTradeType.Split);
        t.Shares = shareTrade ? dto.Shares ?? 0 : 0;
        t.Price = shareTrade && type != InvestmentTradeType.TransferOut ? dto.Price : null;
        t.Fees = type is InvestmentTradeType.Buy or InvestmentTradeType.Sell or InvestmentTradeType.Reinvest ? dto.Fees ?? 0 : 0;
        t.Amount = type is InvestmentTradeType.Dividend or InvestmentTradeType.Reinvest ? dto.Amount ?? (dto.Shares * dto.Price) : null;
        t.SplitRatio = type == InvestmentTradeType.Split ? dto.SplitRatio : null;
        t.AcquiredDate = type == InvestmentTradeType.TransferIn ? dto.AcquiredDate : null;
        t.LotPicks.Clear();
        foreach (var p in dto.LotPicks ?? []) t.LotPicks.Add(new InvestmentLotPick { LotTradeId = p.LotTradeId, Shares = p.Shares });
    }

    /// <summary>A symbol without prices yet: fetch them soon.</summary>
    private async Task WantPricesAsync(params string[] symbols)
    {
        if (!prices.IsConfigured) return;
        var secs = await prices.EnsureSecuritiesAsync(symbols);
        if (secs.Values.Any(s => s.LastFetchedAt == null)) priceQueue.Kick();
    }

    [HttpPost("trades")]
    public async Task<IActionResult> Create(TradeInput dto)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var (type, error) = await ValidateAsync(user, dto, null);
        if (error is not null) return BadRequest(new { message = error });
        var t = new InvestmentTrade { UserId = user.Id };
        Apply(t, dto, type, user.EncryptedDataKey);
        db.InvestmentTrades.Add(t);
        await db.SaveChangesAsync();
        await audit.LogAsync("INVESTMENT_TRADE_CREATED", "InvestmentTrade", t.Id, new { type = type.ToString() });
        await WantPricesAsync(dto.Symbol);
        return Ok(new { t.Id });
    }

    [HttpPut("trades/{id:int}")]
    public async Task<IActionResult> Update(int id, TradeInput dto)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var t = await db.InvestmentTrades.Include(x => x.LotPicks).FirstOrDefaultAsync(x => x.Id == id && x.UserId == user.Id);
        if (t is null) return NotFound();
        var (type, error) = await ValidateAsync(user, dto, id);
        if (error is not null) return BadRequest(new { message = error });
        Apply(t, dto, type, user.EncryptedDataKey);
        await db.SaveChangesAsync();
        await audit.LogAsync("INVESTMENT_TRADE_UPDATED", "InvestmentTrade", t.Id);
        await WantPricesAsync(dto.Symbol);
        return NoContent();
    }

    [HttpDelete("trades/{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var t = await db.InvestmentTrades.FirstOrDefaultAsync(x => x.Id == id && x.UserId == user.Id);
        if (t is null) return NotFound();
        db.InvestmentTrades.Remove(t);
        await db.SaveChangesAsync();
        await audit.LogAsync("INVESTMENT_TRADE_DELETED", "InvestmentTrade", id);
        return NoContent();
    }

    // ── CSV import ───────────────────────────────────────────────────────────

    private async Task<(List<ParsedTradeRow> Rows, List<string> Keys, HashSet<string> Existing, string? Error)> ReadFileAsync(ApplicationUser user, IFormFile? file, int accountId)
    {
        if (file is null || file.Length == 0) return ([], [], [], "Choose a CSV file exported from your brokerage.");
        if (file.Length > 10 * 1024 * 1024) return ([], [], [], "That file is too large (10 MB at most).");
        string text;
        using (var r = new StreamReader(file.OpenReadStream())) text = await r.ReadToEndAsync();
        List<ParsedTradeRow> rows;
        try { rows = InvestmentCsvParser.Parse(text); }
        catch (FormatException ex) { return ([], [], [], ex.Message); }
        var keys = ParsedTradeRow.Keys(rows);
        var existing = (await db.InvestmentTrades.AsNoTracking()
            .Where(t => t.UserId == user.Id && t.AccountId == accountId && t.ImportKey != null).Select(t => t.ImportKey!).ToListAsync()).ToHashSet();
        return (rows, keys, existing, null);
    }

    [HttpPost("import/preview")]
    public async Task<IActionResult> ImportPreview([FromForm] IFormFile? file, [FromForm] int accountId)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.UserId == user.Id)) return BadRequest(new { message = "Choose one of your accounts." });
        var (rows, keys, existing, error) = await ReadFileAsync(user, file, accountId);
        if (error is not null) return BadRequest(new { message = error });
        return Ok(rows.Select((r, i) => new
        {
            r.Row, r.Date, type = r.Type?.ToString(), r.Symbol, r.Name, r.Shares, r.Price, r.Fees, r.Amount, r.Action,
            skip = r.Skip, alreadyImported = r.Skip == null && existing.Contains(keys[i]),
        }));
    }

    [HttpPost("import")]
    public async Task<IActionResult> Import([FromForm] IFormFile? file, [FromForm] int accountId, [FromForm] string? excludeRows)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.UserId == user.Id)) return BadRequest(new { message = "Choose one of your accounts." });
        var (rows, keys, existing, error) = await ReadFileAsync(user, file, accountId);
        if (error is not null) return BadRequest(new { message = error });
        var excluded = string.IsNullOrWhiteSpace(excludeRows) ? [] : System.Text.Json.JsonSerializer.Deserialize<HashSet<int>>(excludeRows) ?? [];
        var dek = user.EncryptedDataKey;
        var added = 0;
        var symbols = new HashSet<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Skip != null || r.Type is null || r.Date is null || r.Symbol is null || excluded.Contains(r.Row) || existing.Contains(keys[i])) continue;
            db.InvestmentTrades.Add(new InvestmentTrade
            {
                UserId = user.Id, AccountId = accountId, Date = r.Date.Value, Type = r.Type.Value,
                SymbolEncrypted = encryption.Encrypt(r.Symbol, dek)!, NameEncrypted = r.Name is null ? null : encryption.Encrypt(r.Name, dek),
                Shares = r.Type is InvestmentTradeType.Dividend ? 0 : r.Shares, Price = r.Price, Fees = r.Fees, Amount = r.Amount,
                ImportKey = keys[i],
            });
            symbols.Add(r.Symbol);
            added++;
        }
        await db.SaveChangesAsync();
        await audit.LogAsync("INVESTMENT_TRADES_IMPORTED", "Account", accountId, new { added });
        if (symbols.Count > 0) await WantPricesAsync([.. symbols]);
        return Ok(new { imported = added });
    }

    // ── Prices ───────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, DateTime> LastManualRefresh = [];

    /// <summary>Asks for prices to be brought up to date now (at most every 10 minutes per user).</summary>
    [HttpPost("prices/refresh")]
    public async Task<IActionResult> RefreshPrices()
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!prices.IsConfigured) return BadRequest(new { message = "No price service is set up. Add PRICE_API_KEY to the server's .env file." });
        lock (LastManualRefresh)
        {
            if (LastManualRefresh.TryGetValue(user.Id, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(10))
                return StatusCode(429, new { message = "Prices were refreshed a few minutes ago. Try again shortly." });
            LastManualRefresh[user.Id] = DateTime.UtcNow;
        }
        // Mark this user's symbols stale so the refresher picks them up now.
        var data = await portfolio.LoadAsync(user);
        var syms = data.Positions.Select(p => p.Symbol).Where(PriceService.LooksLikeTicker).Distinct().ToList();
        var secs = await prices.EnsureSecuritiesAsync(syms);
        var ids = secs.Values.Select(s => s.Id).ToList();
        await db.Securities.Where(s => ids.Contains(s.Id)).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastFetchedAt, (DateTime?)null));
        priceQueue.Kick();
        return Accepted(new { message = "Updating prices — this takes a minute or two." });
    }
}
