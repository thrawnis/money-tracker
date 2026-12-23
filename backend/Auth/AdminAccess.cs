using Microsoft.AspNetCore.Identity;
using MoneyTracker.Models;

namespace MoneyTracker.Auth;

/// <summary>
/// Who is an administrator. ADMIN_EMAILS (Admin:Emails, comma-separated) is the
/// source of truth when set: listed accounts get the Admin role and everyone
/// else loses it, applied whenever a session's token is issued or refreshed.
/// When it's empty nothing changes (roles stay as stored).
/// An admin lock is a lockout far in the future (see IsAdminLocked).
/// </summary>
public class AdminAccess(UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager, IConfiguration config)
{
    public HashSet<string> Emails => (config["Admin:Emails"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.ToLowerInvariant()).ToHashSet();

    /// <summary>Brings the user's Admin role in line with ADMIN_EMAILS, then returns the role for the token.</summary>
    public async Task<string> RoleForTokenAsync(ApplicationUser user)
    {
        var list = Emails;
        var roles = await userManager.GetRolesAsync(user);
        var isAdmin = roles.Contains(Roles.Admin);
        if (list.Count > 0)
        {
            var shouldBe = list.Contains((user.Email ?? "").ToLowerInvariant());
            if (shouldBe && !isAdmin)
            {
                if (!await roleManager.RoleExistsAsync(Roles.Admin)) await roleManager.CreateAsync(new IdentityRole(Roles.Admin));
                await userManager.AddToRoleAsync(user, Roles.Admin);
            }
            else if (!shouldBe && isAdmin) await userManager.RemoveFromRoleAsync(user, Roles.Admin);
            isAdmin = shouldBe;
        }
        return isAdmin ? Roles.Admin : Roles.Standard;
    }

    /// <summary>Locked by an administrator (not just too many wrong passwords): a lockout years away.</summary>
    public static bool IsAdminLocked(ApplicationUser user) => user.LockoutEnd is DateTimeOffset end && end > DateTimeOffset.UtcNow.AddYears(10);
    public static readonly DateTimeOffset AdminLockUntil = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);
}
