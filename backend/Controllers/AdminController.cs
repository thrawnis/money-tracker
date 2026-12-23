using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth;
using MoneyTracker.Data;
using MoneyTracker.Models;
using MoneyTracker.Services;

namespace MoneyTracker.Controllers;

/// <summary>
/// The Admin page (admins only — ADMIN_EMAILS): every account with its
/// sign-in and backup state, and the background jobs. Admins can lock or
/// unlock an account, sign it out everywhere, or reset its second factor
/// (it then sets one up again at its next sign-in). Nothing here shows or
/// touches anyone's financial data — only counts and job status.
/// </summary>
[ApiController]
[Authorize(Roles = Roles.Admin)]
[AllowWithoutTimeZone]
[Route("api/admin")]
public class AdminController(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    IAuditService audit,
    IConfiguration config) : ControllerBase
{
    private string? MyId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet("users")]
    public async Task<IActionResult> Users()
    {
        var users = await db.Users.Where(u => !u.Email!.EndsWith(RestoreDrillService.DrillEmailDomain)).OrderBy(u => u.Email).ToListAsync();
        var adminIds = (await userManager.GetUsersInRoleAsync(Roles.Admin)).Select(u => u.Id).ToHashSet();
        var now = DateTime.UtcNow;
        var sessions = await db.RefreshTokens.Where(r => !r.IsRevoked && r.ExpiresAt > now)
            .GroupBy(r => r.UserId).Select(g => new { g.Key, Count = g.Select(r => r.FamilyId).Distinct().Count(), Last = g.Max(r => r.CreatedAt) })
            .ToDictionaryAsync(x => x.Key);
        var lastSeen = await db.RefreshTokens.GroupBy(r => r.UserId).Select(g => new { g.Key, Last = g.Max(r => r.CreatedAt) }).ToDictionaryAsync(x => x.Key, x => x.Last);
        var passkeys = await db.PasskeyCredentials.GroupBy(p => p.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        var accounts = await db.Accounts.GroupBy(a => a.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        var txs = await db.Transactions.GroupBy(t => t.Account.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        var sync = await db.SimpleFinConnections.GroupBy(c => c.UserId)
            .Select(g => new { g.Key, Last = g.Max(c => c.LastSyncAt), Problems = g.Any(c => c.LastErrorsEncrypted != null) })
            .ToDictionaryAsync(x => x.Key);
        var sso = await db.ExternalLogins.GroupBy(x => x.UserId).Select(g => g.Key).ToListAsync();

        return Ok(users.Select(u => new
        {
            id = u.Id,
            email = u.Email,
            isMe = u.Id == MyId,
            isAdmin = adminIds.Contains(u.Id),
            isDemo = u.Email == DemoSeeder.DemoEmail,
            createdAt = u.CreatedAt,
            emailConfirmed = u.EmailConfirmed,
            lastSeen = lastSeen.TryGetValue(u.Id, out var ls) ? ls : (DateTime?)null,
            activeSessions = sessions.TryGetValue(u.Id, out var s) ? s.Count : 0,
            passkeys = passkeys.GetValueOrDefault(u.Id),
            totp = u.TotpEnrolled,
            mfaEnrolled = u.MfaEnrolled,
            sso = sso.Contains(u.Id),
            locked = AdminAccess.IsAdminLocked(u),
            lockedOutUntil = !AdminAccess.IsAdminLocked(u) && u.LockoutEnd > DateTimeOffset.UtcNow ? u.LockoutEnd : null,
            accounts = accounts.GetValueOrDefault(u.Id),
            transactions = txs.GetValueOrDefault(u.Id),
            lastBackupOn = u.LastDailyBackupOn,
            backupError = u.BackupLastError,
            drillAt = u.RestoreDrillAt,
            drillError = u.RestoreDrillError,
            lastBankSync = sync.TryGetValue(u.Id, out var sy) ? sy.Last : null,
            bankSyncProblems = sync.TryGetValue(u.Id, out var sy2) && sy2.Problems,
        }));
    }

    /// <summary>Background jobs: prices, quotes, backups, backup checks, bank sync.</summary>
    [HttpGet("jobs")]
    public async Task<IActionResult> Jobs()
    {
        var real = db.Users.Where(u => !u.Email!.EndsWith(RestoreDrillService.DrillEmailDomain));
        var pacificToday = DailyBackupService.PacificToday();
        return Ok(new
        {
            prices = new
            {
                configured = !string.IsNullOrWhiteSpace(config["Prices:ApiKey"]),
                securities = await db.Securities.CountAsync(),
                lastDailyClose = await db.SecurityPrices.MaxAsync(p => (DateOnly?)p.Date),
                lastIntradayQuote = await db.SecurityQuotes.MaxAsync(q => (DateTime?)q.At),
            },
            backups = new
            {
                available = SevenZip.Available,
                dailyAt = $"{DailyBackupService.Hour % 12}:{DailyBackupService.Minute:00} pm Pacific",
                users = await real.CountAsync(),
                backedUpToday = await real.CountAsync(u => u.LastDailyBackupOn == pacificToday),
                withErrors = await real.CountAsync(u => u.BackupLastError != null),
            },
            restoreDrill = new
            {
                every = $"{RestoreDrillService.Every.TotalDays:0} days, 2–5 am Pacific",
                checkedUsers = await real.CountAsync(u => u.RestoreDrillAt != null),
                failing = await real.CountAsync(u => u.RestoreDrillAt != null && u.RestoreDrillError != null),
                lastRun = await real.MaxAsync(u => u.RestoreDrillAt),
            },
            bankSync = new
            {
                connections = await db.SimpleFinConnections.CountAsync(),
                lastSync = await db.SimpleFinConnections.MaxAsync(c => c.LastSyncAt),
                withProblems = await db.SimpleFinConnections.CountAsync(c => c.LastErrorsEncrypted != null),
            },
        });
    }

    private async Task<(ApplicationUser? user, IActionResult? error)> TargetAsync(string id)
    {
        if (id == MyId) return (null, BadRequest(new { message = "You can't do this to your own account here. Use Settings → Security." }));
        var user = await userManager.FindByIdAsync(id);
        if (user is null || RestoreDrillService.IsDrillAccount(user.Email)) return (null, NotFound());
        return (user, null);
    }

    private async Task<int> RevokeSessionsAsync(string userId)
    {
        var past = DateTime.UtcNow.AddMinutes(-5);
        return await db.RefreshTokens.Where(r => r.UserId == userId && !r.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRevoked, true).SetProperty(r => r.RevokedAt, past));
    }

    [HttpPost("users/{id}/lock")]
    public async Task<IActionResult> Lock(string id)
    {
        var (user, error) = await TargetAsync(id);
        if (error is not null) return error;
        await userManager.SetLockoutEnabledAsync(user!, true);
        await userManager.SetLockoutEndDateAsync(user!, AdminAccess.AdminLockUntil);
        var ended = await RevokeSessionsAsync(user!.Id);
        await audit.LogAsync("ADMIN_LOCK", "User", null, new { email = user.Email, sessionsEnded = ended });
        return NoContent();
    }

    [HttpPost("users/{id}/unlock")]
    public async Task<IActionResult> Unlock(string id)
    {
        var (user, error) = await TargetAsync(id);
        if (error is not null) return error;
        await userManager.SetLockoutEndDateAsync(user!, null);
        await userManager.ResetAccessFailedCountAsync(user!);
        await audit.LogAsync("ADMIN_UNLOCK", "User", null, new { email = user!.Email });
        return NoContent();
    }

    [HttpPost("users/{id}/sign-out")]
    public async Task<IActionResult> SignOutEverywhere(string id)
    {
        var (user, error) = await TargetAsync(id);
        if (error is not null) return error;
        var ended = await RevokeSessionsAsync(user!.Id);
        await audit.LogAsync("ADMIN_SIGN_OUT", "User", null, new { email = user.Email, sessionsEnded = ended });
        return Ok(new { sessionsEnded = ended });
    }

    /// <summary>
    /// Removes the account's passkeys and authenticator app and signs it out
    /// everywhere. At its next sign-in (email + password) it's asked to set up
    /// a second factor again — for someone who lost their phone and keys.
    /// </summary>
    [HttpPost("users/{id}/reset-mfa")]
    public async Task<IActionResult> ResetMfa(string id)
    {
        var (user, error) = await TargetAsync(id);
        if (error is not null) return error;
        var passkeys = await db.PasskeyCredentials.Where(p => p.UserId == user!.Id).ExecuteDeleteAsync();
        user!.TotpEnrolled = false;
        user.MfaEnrolled = false;
        await userManager.UpdateAsync(user);
        await userManager.ResetAuthenticatorKeyAsync(user);
        var ended = await RevokeSessionsAsync(user.Id);
        await audit.LogAsync("ADMIN_RESET_MFA", "User", null, new { email = user.Email, passkeysRemoved = passkeys, sessionsEnded = ended });
        return NoContent();
    }
}
