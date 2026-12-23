using Fido2NetLib;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MoneyTracker.Auth;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Export;
using MoneyTracker.Models;
using MoneyTracker.Services;

var builder = WebApplication.CreateBuilder(args);

// ── Database ─────────────────────────────────────────────────────────────────

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// ── Identity ──────────────────────────────────────────────────────────────────

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit           = true;
    options.Password.RequireLowercase       = true;
    options.Password.RequireUppercase       = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequiredLength         = 12;

    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan  = TimeSpan.FromMinutes(15);
    options.Lockout.AllowedForNewUsers      = true;

    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// ── JWT ───────────────────────────────────────────────────────────────────────

var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("Jwt:Key must be set in configuration.");
// Refuse to boot with the shipped placeholder or a key too short to sign with —
// a null-check alone happily accepts "CHANGE_ME_..." straight from appsettings.json.
if (jwtKey.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase) || System.Text.Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("Jwt:Key is unset, a placeholder, or shorter than 32 bytes. Set a strong secret before starting.");

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme    = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer           = true,
        ValidIssuer              = builder.Configuration["Jwt:Issuer"] ?? "MoneyTracker",
        ValidateAudience         = true,
        ValidAudience            = builder.Configuration["Jwt:Audience"] ?? "MoneyTracker",
        ValidateIssuerSigningKey = true,
        IssuerSigningKey         = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ValidateLifetime         = true,
        ClockSkew                = TimeSpan.FromSeconds(30),
    };
    // An account that must verify its email address (turned on after it signed in)
    // can't keep using an access token it already has: the request is refused, the
    // app's silent refresh then answers "verify your email", and it opens that screen.
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async ctx =>
        {
            var userId = ctx.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var policy = ctx.HttpContext.RequestServices.GetRequiredService<EmailVerificationPolicy>();
            if (userId is not null && await policy.NeedsAsync(userId)) ctx.Fail(EmailVerificationPolicy.Code);
        },
    };
});

builder.Services.AddAuthorization();

// ── Forwarded headers (nginx reverse proxy) ───────────────────────────────────
// Deployed behind the compose nginx frontend, RemoteIpAddress is otherwise the
// proxy's address — which would make the per-IP rate limiter below throttle
// ALL clients as one bucket (and let one abusive client lock everyone out of
// login). Only proxies on private networks are trusted to supply
// X-Forwarded-For, so a client hitting the API directly can't spoof its way
// past the limiter.

builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                             | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
    // RFC1918 ranges — covers the docker-compose network the nginx proxy lives on
    options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("10.0.0.0"), 8));
    options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("172.16.0.0"), 12));
    options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("192.168.0.0"), 16));
});

// ── Rate limiting (auth + demo endpoints) ─────────────────────────────────────

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            // Real client IP once UseForwardedHeaders has run (see pipeline order)
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                // Overridable (RateLimiting:AuthPerMinute) so automated tests that sign
                // in many times in a row aren't throttled; 30 in production.
                PermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPerMinute", 30),
                Window      = TimeSpan.FromMinutes(1),
                QueueLimit  = 0,
            }));
});

// ── Session (used for passkey challenge round-trip) ───────────────────────────

builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout        = TimeSpan.FromMinutes(5);
    options.Cookie.HttpOnly    = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // allow plain-HTTP local dev
    options.Cookie.SameSite    = SameSiteMode.Strict;
});

// ── Passkeys (WebAuthn) ──────────────────────────────────────────────────────
// A passkey is bound to the site's domain (the "relying party ID") and only
// works from the exact origins listed. Docker Compose passes FIDO2_DOMAIN /
// FIDO2_ORIGIN from .env as Fido2:Domain / Fido2:Origin (Passkeys:RpId /
// Passkeys:Origins also work); without them both fall back to the frontend
// address in AllowedOrigins. Origins may be comma-separated. Browsers only
// allow passkeys on HTTPS sites, or on http://localhost.
{
    string? Setting(params string[] keys) =>
        keys.Select(k => builder.Configuration[k]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    var origins = (Setting("Passkeys:Origins", "Fido2:Origin", "AllowedOrigins") ?? "http://localhost:3000")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(o => o.TrimEnd('/'))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    var rpId = Setting("Passkeys:RpId", "Fido2:Domain") ?? new Uri(origins.First()).Host;
    builder.Services.AddSingleton<IFido2>(new Fido2(new Fido2Configuration
    {
        ServerDomain = rpId,
        ServerName = "Money Tracker",
        Origins = origins,
        TimestampDriftTolerance = 300_000,
    }));
}

builder.Services.AddScoped<IPasskeyService, PasskeyService>();

// ── Receipt extraction provider ───────────────────────────────────────────────

// Receipts use the RECEIPT_* settings, or the general AI_* ones when
// RECEIPT_PROVIDER is blank (see GeneralAi.ReceiptOverrides).
builder.Configuration.AddInMemoryCollection(GeneralAi.ReceiptOverrides(builder.Configuration));

var receiptProvider = (builder.Configuration["Receipt:Provider"] ?? "ollama").ToLowerInvariant();
switch (receiptProvider)
{
    case "anthropic":
        builder.Services.AddScoped<IReceiptExtractor, AnthropicReceiptExtractor>();
        break;
    case "openai":
        builder.Services.AddScoped<IReceiptExtractor, OpenAiReceiptExtractor>();
        break;
    case "gemini":
        builder.Services.AddScoped<IReceiptExtractor, GeminiReceiptExtractor>();
        break;
    default: // "ollama"
        builder.Services.AddScoped<IReceiptExtractor, OllamaReceiptExtractor>();
        break;
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAuditService, AuditService>();

builder.Services.AddSingleton<JwtService>();
builder.Services.AddSingleton<IEncryptionService, EncryptionService>();
builder.Services.AddSingleton(UrlEncoder.Default);
builder.Services.AddScoped<ExportService>();
builder.Services.AddScoped<DemoSeeder>();
builder.Services.AddScoped<VoidCategoryMigrationService>();
builder.Services.AddScoped<VoidPayeeMigrationService>();
builder.Services.AddScoped<DuplicateNameMergeService>();
// SimpleFIN bank sync. Redirects are disabled on its HttpClient: the claim URL
// comes from user input, and a followed redirect could point the server at an
// internal address after SimpleFinClient already vetted the original host.
builder.Services.AddHttpClient(SimpleFinClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<SimpleFinClient>();
builder.Services.AddScoped<SimpleFinService>();
builder.Services.AddScoped<IouLedger>();
builder.Services.AddScoped<CashFlowForecast>();
builder.Services.AddScoped<ReportData>();
builder.Services.AddScoped<TransferMatcher>();
// AI assistant ("Ask" page): OpenAI-compatible chat server with read-only tools.
// Local models can be slow, so allow a long time per request.
builder.Services.AddScoped<AiTools>();
builder.Services.AddScoped<AiProposals>();
builder.Services.AddScoped<IouPaymentPages>();
builder.Services.AddScoped<LoanService>();
builder.Services.AddScoped<ImportDuplicateMatcher>();
// Daily per-user backups (7z, AES-256) and restore.
builder.Services.AddScoped<BackupSnapshotBuilder>();
builder.Services.AddScoped<UserBackupService>();
builder.Services.AddScoped<UserBackupRestore>();
builder.Services.AddHostedService<DailyBackupService>();
builder.Services.AddHostedService<RestoreDrillService>();
// Investment prices (Tiingo; PRICE_API_KEY in .env).
builder.Services.AddHttpClient(PriceClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<PriceClient>();
builder.Services.AddScoped<PriceService>();
builder.Services.AddScoped<InvestmentPortfolio>();
builder.Services.AddScoped<CheckpointService>();
builder.Services.AddSingleton<PriceRefreshQueue>();
builder.Services.AddHostedService<PriceRefreshService>();
builder.Services.AddHostedService<IntradayQuoteService>();
builder.Services.AddScoped<AiAssistant>();
builder.Services.AddHttpClient(AiAssistant.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(180));
builder.Services.AddSingleton<EmailSender>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<MoneyTracker.Auth.Services.OidcService>();
builder.Services.AddScoped<MoneyTracker.Auth.AdminAccess>();
builder.Services.AddHttpClient(MoneyTracker.Auth.Services.OidcService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<EmailVerificationPolicy>();
builder.Services.AddScoped<EmailDigestBuilder>();
builder.Services.AddHostedService<EmailDigestService>();
builder.Services.AddSingleton<LoginAlertQueue>();
builder.Services.AddHostedService<LoginAlertService>();
builder.Services.AddSingleton<BankSyncAlertQueue>();
builder.Services.AddHostedService<BankSyncAlertService>();
builder.Services.AddScoped<WeeklyDigestBuilder>();
builder.Services.AddHostedService<WeeklyDigestService>();
builder.Services.AddSingleton<IAccountBackupService, AccountBackupService>();
// Registered as itself (not just IHostedService) so controllers can inject it
// directly to trigger an immediate posting pass right after a schedule is
// created/edited, instead of waiting for the next 6-hour background tick.
builder.Services.AddSingleton<ScheduledTransactionPostingService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ScheduledTransactionPostingService>());
builder.Services.AddSingleton<SimpleFinDailyUpdateService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SimpleFinDailyUpdateService>());

// ── MVC & Swagger ─────────────────────────────────────────────────────────────

builder.Services.AddHttpClient();

builder.Services.AddControllers(o =>
    {
        // Fails closed for users with no timezone set — see RequireTimeZoneFilter.
        o.Filters.Add<MoneyTracker.Auth.RequireTimeZoneFilter>();
        // Keep loans' automatic interest/escrow charges in step after any change.
        o.Filters.Add<AutoLoanChargesFilter>();
    })
    .AddJsonOptions(o =>
        o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(builder.Configuration["AllowedOrigins"] ?? "http://localhost:3000")
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials()); // required for httpOnly refresh cookie
});

var app = builder.Build();

// ── Apply migrations on startup ───────────────────────────────────────────────

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
    var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
    await audit.LogSystemAsync("STARTUP", details: new { message = "Application started, migrations applied" });

    if (app.Configuration["DEMO_MODE"] == "true")
    {
        var seeder = scope.ServiceProvider.GetRequiredService<DemoSeeder>();
        await seeder.SeedIfNeededAsync();
    }
}

// ── Middleware pipeline ───────────────────────────────────────────────────────

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Must run before anything that reads RemoteIpAddress (the rate limiter)
app.UseForwardedHeaders();

app.UseCors();
app.UseRateLimiter();
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
// Expose Program for WebApplicationFactory in tests
public partial class Program { }
