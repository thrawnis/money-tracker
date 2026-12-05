using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

public class PriceException(string message, bool notFound = false, bool rateLimited = false) : Exception(message)
{
    public bool NotFound { get; } = notFound;
    public bool RateLimited { get; } = rateLimited;
}

public record PricePoint(DateOnly Date, decimal Close, decimal? AdjClose);

/// <summary>
/// Daily closing prices from Tiingo's end-of-day API (stocks, ETFs and mutual
/// funds). Configured only in .env: PRICE_API_KEY (and optionally
/// PRICE_BASE_URL). The key goes in the Authorization header, never the URL.
/// </summary>
public class PriceClient(IHttpClientFactory httpFactory, IConfiguration config)
{
    public const string HttpClientName = "prices";
    private string? ApiKey => config["Prices:ApiKey"] is { Length: > 0 } k ? k : null;
    private string BaseUrl => (config["Prices:BaseUrl"] is { Length: > 0 } u ? u : "https://api.tiingo.com").TrimEnd('/');
    public bool IsConfigured => ApiKey is not null;

    /// <summary>Tiingo writes share classes with a dash (BRK-B); people and brokerages often use a dot.</summary>
    public static string ApiSymbol(string symbol) => symbol.Trim().ToUpperInvariant().Replace('.', '-').Replace('/', '-');

    private async Task<JsonDocument> GetAsync(string path, CancellationToken ct)
    {
        if (ApiKey is null) throw new PriceException("No price service is set up (PRICE_API_KEY in .env).");
        var http = httpFactory.CreateClient(HttpClientName);
        using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Token", ApiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new PriceException($"The price service couldn't be reached ({ex.Message})."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new PriceException("The price service didn't answer in time."); }
        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound) throw new PriceException("The price service doesn't know this symbol.", notFound: true);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests) throw new PriceException("The price service's request limit was reached; prices will catch up later.", rateLimited: true);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new PriceException("The price service refused the API key (check PRICE_API_KEY).");
            if (!resp.IsSuccessStatusCode) throw new PriceException($"The price service failed ({(int)resp.StatusCode}).");
            var body = await resp.Content.ReadAsStreamAsync(ct);
            try { return await JsonDocument.ParseAsync(body, cancellationToken: ct); }
            catch (JsonException) { throw new PriceException("The price service sent something unreadable."); }
        }
    }

    public async Task<(string? Name, string? Exchange)> GetMetaAsync(string symbol, CancellationToken ct)
    {
        using var doc = await GetAsync($"/tiingo/daily/{Uri.EscapeDataString(ApiSymbol(symbol))}", ct);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) return (null, null);
        return (Str(r, "name")?.Trim(), Str(r, "exchangeCode"));
    }

    public async Task<List<PricePoint>> GetHistoryAsync(string symbol, DateOnly from, CancellationToken ct)
    {
        using var doc = await GetAsync($"/tiingo/daily/{Uri.EscapeDataString(ApiSymbol(symbol))}/prices?startDate={from:yyyy-MM-dd}&resampleFreq=daily", ct);
        var list = new List<PricePoint>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            // "date": "2024-01-02T00:00:00.000Z" — the trading day is the first ten characters.
            var ds = Str(e, "date");
            if (ds is null || ds.Length < 10 || !DateOnly.TryParseExact(ds[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            if (Dec(e, "close") is not decimal close || close <= 0) continue;
            list.Add(new PricePoint(d, close, Dec(e, "adjClose")));
        }
        return list;
    }

    /// <summary>
    /// Latest intraday trade for many tickers at once (Tiingo IEX endpoint): stocks and ETFs.
    /// Mutual funds aren't exchange-traded, so they're simply absent from the answer.
    /// </summary>
    public async Task<List<(string Symbol, decimal Last, decimal? PrevClose, DateTime At)>> GetQuotesAsync(IReadOnlyCollection<string> symbols, CancellationToken ct)
    {
        var list = new List<(string, decimal, decimal?, DateTime)>();
        if (symbols.Count == 0) return list;
        var bySymbol = symbols.GroupBy(ApiSymbol).ToDictionary(g => g.Key, g => g.First());
        using var doc = await GetAsync($"/iex/?tickers={Uri.EscapeDataString(string.Join(',', bySymbol.Keys))}", ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (Str(e, "ticker") is not string t || !bySymbol.TryGetValue(t.ToUpperInvariant(), out var sym)) continue;
            var last = Dec(e, "last") ?? Dec(e, "tngoLast");
            if (last is not decimal px || px <= 0) continue;
            var ts = Str(e, "lastSaleTimestamp") ?? Str(e, "timestamp");
            var at = ts is not null && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto) ? dto.UtcDateTime : DateTime.UtcNow;
            list.Add((sym, px, Dec(e, "prevClose"), at));
        }
        return list;
    }

    private static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static decimal? Dec(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;
}

/// <summary>
/// Keeps Security/SecurityPrice up to date for every symbol anyone holds:
/// full history the first time a symbol is seen, then the days since. One
/// fetch at a time app-wide (free API plans are rate limited).
/// </summary>
public class PriceService(AppDbContext db, PriceClient client, IEncryptionService encryption, ILogger<PriceService> logger, IConfiguration config)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    /// <summary>The first fetch for a symbol reaches back this far (trend charts up to "Max").</summary>
    private static readonly DateOnly HistoryStart = new(1990, 1, 1);

    public bool IsConfigured => client.IsConfigured;
    /// <summary>
    /// How many days of intraday prices are kept for the 1-day and 5-day charts
    /// (PRICE_INTRADAY_HISTORY_DAYS; default 7; 0 = keep none).
    /// </summary>
    public static int QuoteHistoryDays(IConfiguration config) =>
        config.GetValue<int?>("Prices:IntradayHistoryDays") is int d ? Math.Clamp(d, 0, 3650) : 7;

    public static string Normalize(string symbol) => symbol.Trim().ToUpperInvariant();

    /// <summary>Makes sure each symbol has a Security row (no fetching).</summary>
    public async Task<Dictionary<string, Security>> EnsureSecuritiesAsync(IEnumerable<string> symbols)
    {
        var wanted = symbols.Select(Normalize).Where(s => s.Length is > 0 and <= 32).Distinct().ToList();
        var have = await db.Securities.Where(s => wanted.Contains(s.Symbol)).ToDictionaryAsync(s => s.Symbol);
        foreach (var s in wanted.Where(w => !have.ContainsKey(w)))
        {
            var row = new Security { Symbol = s };
            db.Securities.Add(row);
            have[s] = row;
        }
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            // Another request added the same symbol at the same moment: use theirs.
            db.ChangeTracker.Clear();
            have = await db.Securities.Where(s => wanted.Contains(s.Symbol)).ToDictionaryAsync(s => s.Symbol);
        }
        return have;
    }

    /// <summary>Every symbol held in any account by any user: in trades, or in the latest bank-reported holdings.</summary>
    public async Task<HashSet<string>> HeldSymbolsAsync(CancellationToken ct)
    {
        var symbols = new HashSet<string>();
        var deks = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.EncryptedDataKey, ct);
        foreach (var t in await db.InvestmentTrades.AsNoTracking().Select(t => new { t.UserId, t.SymbolEncrypted }).Distinct().ToListAsync(ct))
            if (deks.TryGetValue(t.UserId, out var dek) && encryption.Decrypt(t.SymbolEncrypted, dek) is { Length: > 0 } s) symbols.Add(Normalize(s));
        var latest = await db.HoldingSnapshots.AsNoTracking()
            .GroupBy(h => h.AccountId).Select(g => g.Max(h => h.Date)).ToListAsync(ct);
        var cutoff = latest.Count == 0 ? DateOnly.MaxValue : latest.Min().AddDays(-1);
        foreach (var h in await db.HoldingSnapshots.AsNoTracking().Where(h => h.Date >= cutoff && h.SymbolEncrypted != null)
                     .Select(h => new { h.UserId, h.SymbolEncrypted }).ToListAsync(ct))
            if (deks.TryGetValue(h.UserId, out var dek) && encryption.Decrypt(h.SymbolEncrypted, dek) is { Length: > 0 } s && LooksLikeTicker(s))
                symbols.Add(Normalize(s));
        return symbols;
    }

    /// <summary>Brokerages report cash and odd positions with symbols like "CASH" or "Pending activity"; skip those.</summary>
    public static bool LooksLikeTicker(string s) =>
        s.Length is >= 1 and <= 12 && s.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '/') && !s.Equals("CASH", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Latest intraday prices for every held symbol (one request per 100 symbols).
    /// Returns how many were updated; never throws for price-service errors.
    /// </summary>
    public async Task<int> RefreshQuotesAsync(CancellationToken ct)
    {
        if (!client.IsConfigured) return 0;
        var held = (await HeldSymbolsAsync(ct)).Where(LooksLikeTicker).ToList();
        if (held.Count == 0) return 0;
        var secs = await EnsureSecuritiesAsync(held);
        var updated = 0;
        var keepDays = QuoteHistoryDays(config);
        await Gate.WaitAsync(ct);
        try
        {
            foreach (var chunk in held.Chunk(100))
            {
                List<(string Symbol, decimal Last, decimal? PrevClose, DateTime At)> quotes;
                try { quotes = await client.GetQuotesAsync(chunk, ct); }
                catch (PriceException ex) { logger.LogWarning("Hourly prices: {Message}", ex.Message); if (ex.RateLimited) break; continue; }
                foreach (var q in quotes)
                {
                    if (!secs.TryGetValue(q.Symbol, out var sec)) continue;
                    await db.Securities.Where(s => s.Id == sec.Id).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.LastPrice, q.Last)
                        .SetProperty(x => x.LastPriceAt, q.At)
                        .SetProperty(x => x.PreviousClose, q.PrevClose), ct);
                    // Keep it for the intraday charts — once per trade time (outside market
                    // hours the latest trade doesn't change, so nothing new is added).
                    var at = DateTime.SpecifyKind(q.At, DateTimeKind.Utc);
                    if (keepDays > 0 && !await db.SecurityQuotes.AnyAsync(x => x.SecurityId == sec.Id && x.At == at, ct))
                    {
                        db.SecurityQuotes.Add(new SecurityQuote { SecurityId = sec.Id, At = at, Price = q.Last });
                        try { await db.SaveChangesAsync(ct); }
                        catch (DbUpdateException) { db.ChangeTracker.Clear(); }   // another update saved the same one
                    }
                    updated++;
                }
            }
        }
        finally { Gate.Release(); }
        // Intraday history older than the setting is removed (all of it when set to 0).
        var cutoff = DateTime.UtcNow.AddDays(-keepDays);
        await db.SecurityQuotes.Where(q => q.At < cutoff).ExecuteDeleteAsync(ct);
        return updated;
    }

    /// <summary>
    /// Fetches what's missing for one security. Returns false if the price service
    /// limit was hit (the caller should stop for now). Never throws for API errors.
    /// </summary>
    public async Task<bool> RefreshAsync(Security sec, CancellationToken ct)
    {
        if (!client.IsConfigured) return true;
        await Gate.WaitAsync(ct);
        try
        {
            if (sec.Name is null && sec.LastError is null)
            {
                var (name, exchange) = await client.GetMetaAsync(sec.Symbol, ct);
                sec.Name = name is { Length: > 200 } ? name[..200] : name;
                sec.Exchange = exchange;
            }
            // Re-read the last few days too: today's close can be revised after it's first published.
            var from = sec.PricesThrough is DateOnly through ? through.AddDays(-5) : HistoryStart;
            var points = await client.GetHistoryAsync(sec.Symbol, from, ct);
            var existing = await db.SecurityPrices.Where(p => p.SecurityId == sec.Id && p.Date >= from).ToDictionaryAsync(p => p.Date, ct);
            foreach (var p in points)
            {
                if (existing.TryGetValue(p.Date, out var row)) { row.Close = p.Close; row.AdjClose = p.AdjClose; }
                else db.SecurityPrices.Add(new SecurityPrice { SecurityId = sec.Id, Date = p.Date, Close = p.Close, AdjClose = p.AdjClose });
            }
            if (points.Count > 0)
            {
                var first = points.Min(p => p.Date);
                sec.PricesFrom = sec.PricesFrom is DateOnly f && f < first ? f : first;
                var last = points.Max(p => p.Date);
                sec.PricesThrough = sec.PricesThrough is DateOnly t && t > last ? t : last;
            }
            sec.LastFetchedAt = DateTime.UtcNow;
            sec.LastError = points.Count == 0 && sec.PricesThrough is null ? "No prices were found for this symbol." : null;
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (PriceException ex)
        {
            logger.LogWarning("Prices for {Symbol}: {Message}", sec.Symbol, ex.Message);
            db.ChangeTracker.Clear();
            if (ex.RateLimited) return false;
            var error = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
            await db.Securities.Where(s => s.Id == sec.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastFetchedAt, DateTime.UtcNow)
                .SetProperty(x => x.LastError, error), ct);
            return true;
        }
        finally { Gate.Release(); }
    }
}

/// <summary>
/// Background price updates: new symbols are fetched within a minute or two of
/// being added (PriceRefreshQueue.Kick); every held symbol is refreshed once a
/// day after US funds publish their prices (6 pm Pacific). Requests are spaced
/// out and a run stops when the service's rate limit is reached.
/// </summary>
public class PriceRefreshService(IServiceScopeFactory scopes, PriceRefreshQueue queue, ILogger<PriceRefreshService> logger) : BackgroundService
{
    public const int DailyHour = 18;
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Price refresh failed"); }
            await queue.WaitAsync(TimeSpan.FromMinutes(30), stoppingToken);
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var prices = scope.ServiceProvider.GetRequiredService<PriceService>();
        if (!prices.IsConfigured) return;
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var held = await prices.HeldSymbolsAsync(ct);
        if (held.Count == 0) return;
        var secs = await prices.EnsureSecuritiesAsync(held);

        var now = UserClock.Now(SimpleFinDailyUpdateService.ScheduleTimeZone);
        var todayDue = now.Hour >= DailyHour;
        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(now.Date.AddHours(DailyHour), DateTimeKind.Unspecified),
            TimeZoneInfo.FindSystemTimeZoneById(SimpleFinDailyUpdateService.ScheduleTimeZone));
        foreach (var sec in secs.Values.OrderBy(s => s.PricesThrough.HasValue).ThenBy(s => s.LastFetchedAt))
        {
            ct.ThrowIfCancellationRequested();
            var never = sec.LastFetchedAt is null;
            var staleToday = todayDue && sec.LastFetchedAt < dayStartUtc;
            // A failed symbol is retried once a day, not every half hour.
            var stale = never || (staleToday && (sec.LastError is null || sec.LastFetchedAt < DateTime.UtcNow.AddHours(-20)));
            if (!stale) continue;
            var tracked = await db.Securities.FirstAsync(s => s.Id == sec.Id, ct);
            if (!await prices.RefreshAsync(tracked, ct)) { logger.LogInformation("Price refresh paused: rate limit"); return; }
            await Task.Delay(Spacing, ct);
        }
    }
}

/// <summary>
/// Intraday prices for stocks and ETFs (mutual funds still price once a day)
/// every PRICE_REFRESH_MINUTES (default 60; 0 = off; no minimum — a paid price plan allows
/// frequent updates, but the free plan's request limits apply), lined up with
/// the clock: 60 → on the hour, 15 → :00, :15, :30, :45.
/// </summary>
public class IntradayQuoteService(IServiceScopeFactory scopes, IConfiguration config, ILogger<IntradayQuoteService> logger) : BackgroundService
{
    public static int Minutes(IConfiguration config) =>
        config.GetValue<int?>("Prices:RefreshMinutes") is int m ? (m <= 0 ? 0 : Math.Min(m, 1440)) : 60;

    /// <summary>The next clock-aligned time after <paramref name="now"/> for an interval of <paramref name="minutes"/>.</summary>
    public static DateTime NextRun(DateTime now, int minutes)
    {
        var dayStart = now.Date;
        var done = (int)((now - dayStart).TotalMinutes / minutes);
        return dayStart.AddMinutes((done + 1) * minutes);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var minutes = Minutes(config);
            if (minutes == 0) { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); continue; }   // off
            var now = DateTime.UtcNow;
            await Task.Delay(NextRun(now, minutes) - now, stoppingToken);
            try
            {
                using var scope = scopes.CreateScope();
                var n = await scope.ServiceProvider.GetRequiredService<PriceService>().RefreshQuotesAsync(stoppingToken);
                if (n > 0) logger.LogInformation("Hourly prices updated for {Count} symbols", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Hourly price update failed"); }
        }
    }
}

/// <summary>Wakes the price refresher early (e.g. a trade for a new symbol was saved).</summary>
public class PriceRefreshQueue
{
    private readonly SemaphoreSlim signal = new(0, 1);
    public void Kick() { try { signal.Release(); } catch (SemaphoreFullException) { /* already pending */ } }
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct) => await signal.WaitAsync(timeout, ct);
}
