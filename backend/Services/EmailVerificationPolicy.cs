using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MoneyTracker.Data;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>
/// Who must verify their email address before using the app: when the server
/// can send email (SMTP configured) and Auth:RequireEmailVerification isn't
/// false, every account whose address isn't confirmed yet — except the demo
/// account. One rule for sign-in, token refresh and every API request.
/// </summary>
public class EmailVerificationPolicy(EmailSender email, IConfiguration config, IMemoryCache cache, IServiceScopeFactory scopes)
{
    /// <summary>Marks a 401 that means "verify your email", so the app can open that screen.</summary>
    public const string Code = "email_verification_required";
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);

    public bool Enabled => email.IsConfigured && config.GetValue("Auth:RequireEmailVerification", true);

    private bool IsDemo(string? address) =>
        config["DEMO_MODE"] == "true" && address == DemoSeeder.DemoEmail;

    public bool Needs(ApplicationUser user) => Enabled && !user.EmailConfirmed && !IsDemo(user.Email);

    /// <summary>
    /// For each API request: does this signed-in user still need to verify? Read from
    /// the database at most once a minute per user (an unverified session is then
    /// refused within a minute of verification being switched on).
    /// </summary>
    public async Task<bool> NeedsAsync(string userId)
    {
        if (!Enabled) return false;
        if (cache.TryGetValue(Key(userId), out bool needs)) return needs;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var u = await db.Users.AsNoTracking().Where(x => x.Id == userId).Select(x => new { x.EmailConfirmed, x.Email }).FirstOrDefaultAsync();
        needs = u is not null && !u.EmailConfirmed && !IsDemo(u.Email);
        cache.Set(Key(userId), needs, CacheFor);
        return needs;
    }

    private static readonly object SendLock = new();

    /// <summary>
    /// For an already-signed-in session: may a code be emailed now? At most one per
    /// user per <paramref name="every"/>, however many requests ask at once (a page
    /// load refreshes from several places at the same moment).
    /// </summary>
    public bool TryClaimSessionCode(string userId, TimeSpan every)
    {
        lock (SendLock)
        {
            if (cache.TryGetValue("email-verify-sent:" + userId, out _)) return false;
            cache.Set("email-verify-sent:" + userId, true, every);
            return true;
        }
    }

    /// <summary>The send failed: let the next request try again.</summary>
    public void ReleaseSessionCode(string userId) => cache.Remove("email-verify-sent:" + userId);

    /// <summary>After the address is verified: stop refusing this user's requests at once.</summary>
    public void Verified(string userId) => cache.Set(Key(userId), false, CacheFor);

    private static string Key(string userId) => "email-verify:" + userId;
}
