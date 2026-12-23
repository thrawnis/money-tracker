using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;

namespace MoneyTracker.Services;

/// <summary>
/// Proves backups can really be restored. About once a month per user (in the
/// quiet hours, 2–5 am Pacific, away from the evening backup and bank sync) it
/// takes the newest backup, restores all of it into a throwaway, locked
/// account, takes a snapshot of that account and compares the two
/// (BackupCompare). The throwaway account is then deleted. The result is kept
/// on the user (RestoreDrillAt / RestoreDrillError) for Settings → Backups and
/// the Admin page; a failure is emailed to the user when email is set up.
/// The user's real data is never touched: the restore only writes to the
/// throwaway account, and everything it does is scoped to that account.
/// </summary>
public class RestoreDrillService(IServiceScopeFactory scopes, ILogger<RestoreDrillService> logger) : BackgroundService
{
    public const string DrillEmailDomain = "@restore-drill.invalid";
    public static readonly TimeSpan Every = TimeSpan.FromDays(30);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    public static bool IsDrillAccount(string? email) => email?.EndsWith(DrillEmailDomain, StringComparison.OrdinalIgnoreCase) == true;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var hour = UserClock.Now(SimpleFinDailyUpdateService.ScheduleTimeZone).Hour;
                if (hour >= 2 && hour < 5) await RunDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Restore drill run failed"); }
            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task RunDueAsync(CancellationToken ct)
    {
        List<string> ids;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await CleanUpLeftoversAsync(scope.ServiceProvider);
            var cutoff = DateTime.UtcNow - Every;
            ids = await db.Users.Where(u => !u.Email!.EndsWith(DrillEmailDomain) && (u.RestoreDrillAt == null || u.RestoreDrillAt < cutoff))
                .Select(u => u.Id).ToListAsync(ct);
        }
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            using var scope = scopes.CreateScope();
            var result = await RunForUserAsync(scope.ServiceProvider, id, notify: true);
            if (result is not null) logger.LogInformation("Restore drill for {User}: {Result}", id, result.Ok ? "OK" : result.Message);
        }
    }

    /// <summary>Deletes throwaway accounts left behind if a drill was interrupted.</summary>
    public static async Task CleanUpLeftoversAsync(IServiceProvider services)
    {
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var db = services.GetRequiredService<AppDbContext>();
        foreach (var u in await db.Users.Where(u => u.Email!.EndsWith(DrillEmailDomain)).ToListAsync())
            await DeleteDrillUserAsync(db, users, u);
    }

    public record DrillResult(bool Ok, string Message, string? BackupFile, int Transactions);

    /// <summary>
    /// Runs the drill for one user now. Null when there's no backup to test (nothing recorded).
    /// </summary>
    public static async Task<DrillResult?> RunForUserAsync(IServiceProvider services, string userId, bool notify)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var backups = services.GetRequiredService<UserBackupService>();
        var log = services.GetRequiredService<ILogger<RestoreDrillService>>();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null || IsDrillAccount(user.Email) || !SevenZip.Available) return null;

        var latest = backups.List(user.Id).Where(b => b.Kind != "before-restore").OrderByDescending(b => b.CreatedAt).FirstOrDefault();
        if (latest is null) return null;

        DrillResult result;
        ApplicationUser? temp = null;
        try
        {
            result = await UserBackupService.ExclusiveAsync(user.Id, async () =>
            {
                var snap = await backups.ReadAsync(user, latest.FileName);   // checks the file's fingerprint and decrypts it
                var encryption = services.GetRequiredService<IEncryptionService>();
                temp = new ApplicationUser
                {
                    UserName = $"drill-{Guid.NewGuid():N}{DrillEmailDomain}", Email = $"drill-{Guid.NewGuid():N}{DrillEmailDomain}",
                    EncryptedDataKey = encryption.GenerateEncryptedDek(), TimeZoneId = user.TimeZoneId ?? "America/Los_Angeles",
                    EmailConfirmed = true, LockoutEnabled = true, LockoutEnd = AdminAccess.AdminLockUntil,
                };
                var created = await users.CreateAsync(temp);
                if (!created.Succeeded) throw new InvalidOperationException("Couldn't create the test account: " + string.Join(" ", created.Errors.Select(e => e.Description)));

                var forTemp = snap with { UserId = temp.Id };
                var restore = services.GetRequiredService<UserBackupRestore>();
                await restore.RestoreAsync(temp, forTemp, new RestoreRequest(
                    forTemp.Sections, forTemp.Accounts.Select(a => new RestoreAccount(a.Id, "replace")).ToList(), RemoveOtherAccounts: false));

                db.ChangeTracker.Clear();
                var tempNow = await db.Users.FirstAsync(u => u.Id == temp.Id);
                var after = await services.GetRequiredService<BackupSnapshotBuilder>().BuildAsync(tempNow, forTemp.Sections, "drill");
                var expected = forTemp;
                if (!forTemp.Sections.Contains(BackupSections.Accounts))
                {
                    // Bills and IOU links need accounts; without them there's nothing to compare them against.
                    expected = expected with { Bills = [] };
                    after = after with { Bills = [] };
                }
                var diffs = BackupCompare.Differences(expected, after);
                return diffs.Count == 0
                    ? new DrillResult(true, $"Restored and checked {snap.Transactions.Count} transactions in {snap.Accounts.Count} accounts.", latest.FileName, snap.Transactions.Count)
                    : new DrillResult(false, "The test restore didn't match the backup: " + string.Join("; ", diffs.Take(6)), latest.FileName, snap.Transactions.Count);
            });
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Restore drill failed for {User}", user.Id);
            result = new DrillResult(false, "The test restore failed: " + ex.Message, latest.FileName, 0);
        }
        finally
        {
            db.ChangeTracker.Clear();
            if (temp is not null)
            {
                var stale = await db.Users.FirstOrDefaultAsync(u => u.Id == temp.Id);
                if (stale is not null) await DeleteDrillUserAsync(db, users, stale);
            }
        }

        var fresh = await db.Users.FirstAsync(u => u.Id == user.Id);
        fresh.RestoreDrillAt = DateTime.UtcNow;
        fresh.RestoreDrillError = result.Ok ? null : Trim(result.Message, 900);
        fresh.RestoreDrillBackup = latest.FileName;
        await db.SaveChangesAsync();

        if (!result.Ok && notify)
        {
            var email = services.GetRequiredService<EmailSender>();
            if (email.IsConfigured && !string.IsNullOrEmpty(fresh.Email))
            {
                try
                {
                    var app = EmailLayout.AppUrl(services.GetRequiredService<IConfiguration>());
                    var text = $"Money Tracker's monthly backup check couldn't restore your latest backup ({latest.FileName}).\n\n{result.Message}\n\n"
                        + $"Your data hasn't been changed. Please take a new backup in Settings → Backups{(app.Length > 0 ? $" ({app}/settings?tab=backups)" : "")} and let your server's administrator know.";
                    var html = $"<p>Money Tracker's monthly backup check couldn't restore your latest backup (<b>{System.Net.WebUtility.HtmlEncode(latest.FileName)}</b>).</p>"
                        + $"<p>{System.Net.WebUtility.HtmlEncode(result.Message)}</p><p>Your data hasn't been changed. Please take a new backup in Settings → Backups and let your server's administrator know.</p>";
                    await email.SendAsync(fresh.Email, "Money Tracker: backup check failed", text, html);
                }
                catch (Exception ex) { log.LogWarning(ex, "Couldn't email the restore drill failure"); }
            }
        }
        return result;
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Removes a throwaway account and everything restored into it.</summary>
    private static async Task DeleteDrillUserAsync(AppDbContext db, UserManager<ApplicationUser> users, ApplicationUser u)
    {
        if (!IsDrillAccount(u.Email)) return;   // never anything else
        // Transactions point at each other (transfers) and at bills; clear those links, then let cascades do the rest.
        await db.Transactions.Where(t => t.Account.UserId == u.Id).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.TransferTransactionId, (int?)null).SetProperty(t => t.ScheduledTransactionId, (int?)null)
            .SetProperty(t => t.LoanChargeForTransactionId, (int?)null));
        await db.Transactions.Where(t => t.Account.UserId == u.Id).ExecuteDeleteAsync();
        await db.ScheduledTransactions.Where(s => s.UserId == u.Id).ExecuteDeleteAsync();
        await db.Accounts.Where(a => a.UserId == u.Id).ExecuteDeleteAsync();
        // Subcategories before their parents (the parent link doesn't cascade).
        await db.Payees.Where(p => p.UserId == u.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.DefaultCategoryId, (int?)null));
        await db.Categories.Where(c => c.UserId == u.Id && c.ParentId != null).ExecuteDeleteAsync();
        await db.Categories.Where(c => c.UserId == u.Id).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        var fresh = await users.FindByIdAsync(u.Id);
        if (fresh is not null) await users.DeleteAsync(fresh);
    }
}
