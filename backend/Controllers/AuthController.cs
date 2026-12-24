using Fido2NetLib;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth;
using MoneyTracker.Auth.Dtos;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;
using MoneyTracker.Services;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;

namespace MoneyTracker.Controllers;

[ApiController]
[Route("api/auth")]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("auth")]
// Signing out, refreshing, and managing your second factor must keep working
// even while the timezone gate is up — otherwise a user with no timezone set
// couldn't even log out of the screen holding them there.
[AllowWithoutTimeZone]
public class AuthController(
    UserManager<ApplicationUser>    userManager,
    SignInManager<ApplicationUser>  signInManager,
    RoleManager<IdentityRole>       roleManager,
    JwtService                      jwtService,
    IPasskeyService                 passkeyService,
    IEncryptionService              encryption,
    AppDbContext                    db,
    UrlEncoder                      urlEncoder,
    IAuditService                   audit,
    ILogger<AuthController>         logger,
    LoginAlertQueue                 loginAlerts,
    EmailSender                     emailSender,
    VoidCategoryMigrationService    voidCategoryMigration,
    VoidPayeeMigrationService       voidPayeeMigration,
    DuplicateNameMergeService       duplicateNameMerge,
    EmailVerificationPolicy         verificationPolicy,
    OidcService                     oidc,
    AdminAccess                     adminAccess,
    IConfiguration                  config) : ControllerBase
{
    private bool IsDemoMode => config["DEMO_MODE"] == "true";

    // How long a just-rotated refresh token stays acceptable, so two tabs
    // refreshing concurrently don't sign each other out. See Refresh().
    private static readonly TimeSpan RefreshReuseGrace = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Ends a token on purpose (theft detected, sign out everywhere, password
    /// change). Its RevokedAt is backdated past RefreshReuseGrace, which exists
    /// only for tabs racing on a just-rotated token — otherwise a device could
    /// keep refreshing for up to a minute after being signed out.
    /// </summary>
    /// <summary>
    /// Tokens that could still get a session: live ones, and ones rotated within
    /// the grace window (which Refresh would still honour). Deliberate sign-outs
    /// must end both.
    /// </summary>
    private static System.Linq.Expressions.Expression<Func<RefreshToken, bool>> StillUsable =>
        r => !r.IsRevoked || r.RevokedAt > DateTime.UtcNow - RefreshReuseGrace;

    private static void RevokeOutright(RefreshToken t)
    {
        t.IsRevoked = true;
        t.RevokedAt = DateTime.UtcNow - RefreshReuseGrace - TimeSpan.FromMinutes(1);
    }
    // ── Registration ────────────────────────────────────────────────────────

    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        if (await userManager.FindByEmailAsync(request.Email) is not null)
            return Conflict("An account with this email already exists.");

        // Required at sign-up so no account is ever created without one — the
        // whole app's notion of "today" depends on it.
        if (string.IsNullOrWhiteSpace(request.TimeZoneId) || !UserClock.IsValidTimeZone(request.TimeZoneId))
            return BadRequest(new { message = "A valid time zone is required." });

        var user = new ApplicationUser
        {
            UserName         = request.Email,
            Email            = request.Email,
            EncryptedDataKey = encryption.GenerateEncryptedDek(),
            TimeZoneId       = request.TimeZoneId,
        };

        var result = await userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
            return BadRequest(new { message = string.Join(" ", result.Errors.Select(e => e.Description)) });

        await EnsureRolesExistAsync();
        await userManager.AddToRoleAsync(user, Roles.Standard);

        await audit.LogAsync("REGISTER", "User", null, new { email = request.Email });

        // Allow the just-registered user to proceed to MFA setup
        HttpContext.Session.SetString("mfaUserId", user.Id);

        return Ok(new { userId = user.Id, requiresMfaSetup = true });
    }

    // ── Login (step 1 — password) ────────────────────────────────────────────

    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is null)
            return Unauthorized("Invalid credentials.");

        var result = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);

        if (result.IsLockedOut)
            return StatusCode(429, LockedMessage(user));

        if (!result.Succeeded)
            return Unauthorized("Invalid credentials.");

        // Stash rememberMe so IssueTokensAsync can read it after MFA completes
        HttpContext.Session.SetString("rememberMe", request.RememberMe ? "1" : "0");

        // Mark this session as password-verified for this user. All MFA step-2
        // endpoints (TOTP setup/enroll/verify, passkey register/login) require
        // this marker — without it, knowing a userId alone is enough to take
        // over an account via mfa/totp/setup → enroll.
        HttpContext.Session.SetString("mfaUserId", user.Id);

        // Demo user bypasses MFA
        if (IsDemoMode && user.Email == MoneyTracker.Services.DemoSeeder.DemoEmail)
            return await IssueTokensAsync(user);

        return await SecondFactorStepAsync(user);
    }

    /// <summary>After a first factor (password, or a one-factor SSO sign-in): the app's own second step.</summary>
    private async Task<IActionResult> SecondFactorStepAsync(ApplicationUser user)
    {
        if (!user.MfaEnrolled)
            return Ok(new { requiresMfaSetup = true, userId = user.Id });

        // MFA challenge: the passkey is the default; the authenticator app is
        // offered as the alternative when it's set up too.
        var hasPasskey = await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id);
        return Ok(new
        {
            requiresMfa = true,
            userId = user.Id,
            methods = new { passkey = hasPasskey, totp = user.TotpEnrolled },
        });
    }

    // ── Single sign-on (OpenID Connect, e.g. Authelia) ─────────────────────
    // Only identities linked from Settings → Security can sign in; nothing is
    // matched by email and no accounts are created. The provider's own
    // two-factor sign-in replaces the app's second step only when its id
    // token says two factors were used (amr); otherwise the app still asks.

    [HttpGet("oidc/config")]
    public IActionResult OidcConfig() => Ok(new { enabled = oidc.Enabled, displayName = oidc.DisplayName });

    private void SetOidcBindingCookie(string value) =>
        // Lax, not Strict: it has to come back on the redirect from the provider.
        Response.Cookies.Append(OidcService.BindingCookie, value, new CookieOptions
        {
            HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax,
            Path = "/api/auth/oidc", MaxAge = TimeSpan.FromMinutes(10),
        });

    [HttpPost("oidc/signin/begin")]
    public async Task<IActionResult> OidcSigninBegin([FromBody] OidcSigninBeginRequest request, CancellationToken ct)
    {
        if (!oidc.Enabled) return NotFound(new { message = "Single sign-on isn't set up on this server." });
        try
        {
            var (url, binding) = await oidc.BeginAsync(OidcService.FlowMode.SignIn, null, request.RememberMe, ct);
            SetOidcBindingCookie(binding);
            return Ok(new { url });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "OIDC discovery failed");
            return StatusCode(502, new { message = $"Couldn't reach {oidc.DisplayName}. Try again, or sign in with your email and password." });
        }
    }

    [HttpPost("oidc/link/begin")]
    [Authorize]
    public async Task<IActionResult> OidcLinkBegin([FromBody] ReauthRequest request, CancellationToken ct)
    {
        if (!oidc.Enabled) return NotFound(new { message = "Single sign-on isn't set up on this server." });
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!await ConsumeReauthTokenAsync(user.Id, request.ExportToken))
            return Unauthorized(new { message = "Identity verification required or expired." });
        try
        {
            var (url, binding) = await oidc.BeginAsync(OidcService.FlowMode.Link, user.Id, false, ct);
            SetOidcBindingCookie(binding);
            return Ok(new { url });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "OIDC discovery failed");
            return StatusCode(502, new { message = $"Couldn't reach {oidc.DisplayName}. Please try again." });
        }
    }

    /// <summary>The provider sends the browser back here. Always answers with a redirect into the app.</summary>
    [HttpGet("oidc/callback")]
    public async Task<IActionResult> OidcCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, CancellationToken ct)
    {
        var app = oidc.AppUrl;
        var flow = oidc.TakeFlow(state, Request.Cookies[OidcService.BindingCookie]);
        if (flow is null) return Redirect(app + "/auth/login?sso_error=expired");
        string back(string err) => flow.Mode == OidcService.FlowMode.Link
            ? app + "/settings?tab=security&sso_error=" + err
            : app + "/auth/login?sso_error=" + err;

        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            return Redirect(back(error == "access_denied" ? "cancelled" : "failed"));

        OidcService.Identity id;
        try { id = await oidc.RedeemAsync(code, flow, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("OIDC sign-in rejected: {Error}", ex.Message);
            return Redirect(back("failed"));
        }

        if (flow.Mode == OidcService.FlowMode.Link)
        {
            var existing = await db.ExternalLogins.FirstOrDefaultAsync(x => x.Issuer == id.Issuer && x.Subject == id.Subject, ct);
            if (existing is not null && existing.UserId != flow.UserId) return Redirect(back("already_linked"));
            if (existing is null)
            {
                db.ExternalLogins.Add(new UserExternalLogin { UserId = flow.UserId!, Issuer = id.Issuer, Subject = id.Subject, DisplayName = id.Username });
                await db.SaveChangesAsync(ct);
                await audit.LogAsync("SSO_LINKED", "ExternalLogin", null, new { provider = oidc.DisplayName, username = id.Username, userId = flow.UserId });
            }
            Response.Cookies.Delete(OidcService.BindingCookie, new CookieOptions { Path = "/api/auth/oidc" });
            return Redirect(app + "/settings?tab=security&sso=linked");
        }

        // Sign-in: hand the app a short one-time ticket (in the URL fragment, so
        // it never reaches server logs or Referer headers). Redeeming it needs
        // this browser's binding cookie as well.
        var ticket = oidc.IssueTicket(new OidcService.Ticket(id.Issuer, id.Subject, id.Username,
            OidcService.ProvesMfa(id.Amr), flow.RememberMe, OidcService.Hash(Request.Cookies[OidcService.BindingCookie]!), string.Join(' ', id.Amr), id.Email));
        return Redirect(app + "/auth/sso#ticket=" + Uri.EscapeDataString(ticket));
    }

    [HttpPost("oidc/complete")]
    public async Task<IActionResult> OidcComplete([FromBody] OidcCompleteRequest request, CancellationToken ct)
    {
        var t = oidc.TakeTicket(request.Ticket, Request.Cookies[OidcService.BindingCookie]);
        Response.Cookies.Delete(OidcService.BindingCookie, new CookieOptions { Path = "/api/auth/oidc" });
        if (t is null) return Unauthorized(new { message = "The sign-in expired. Please try again." });

        var link = await db.ExternalLogins.FirstOrDefaultAsync(x => x.Issuer == t.Issuer && x.Subject == t.Subject, ct);
        if (link is null)
        {
            // No account is created or matched by email. The verified identity is kept for this
            // browser's session only; the person then signs in to an existing account (or signs
            // up the normal way) and is asked to confirm the link (oidc/pending).
            HttpContext.Session.SetString(PendingSsoKey, System.Text.Json.JsonSerializer.Serialize(
                new PendingSso(t.Issuer, t.Subject, t.Username, DateTime.UtcNow)));
            HttpContext.Session.Remove(PendingSsoUserKey);
            await audit.LogAsync("SSO_NOT_LINKED", details: new { provider = oidc.DisplayName, username = t.Username });
            return Ok(new { ssoNotLinked = true, provider = oidc.DisplayName, username = t.Username, email = t.Email });
        }
        var user = await userManager.FindByIdAsync(link.UserId);
        if (user is null) return Unauthorized(new { message = "The sign-in expired. Please try again." });
        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, new { message = LockedMessage(user) });

        link.LastUsedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        HttpContext.Session.SetString("rememberMe", t.RememberMe ? "1" : "0");
        HttpContext.Session.SetString("mfaUserId", user.Id);
        if (t.ProviderMfa) return await IssueTokensAsync(user, "sso");
        // The provider only checked one factor: the app's own second step follows.
        return await SecondFactorStepAsync(user);
    }

    // ── Linking an SSO identity that signed in with no account yet ─────────

    private const string PendingSsoKey = "ssoPendingLink", PendingSsoUserKey = "ssoPendingUser";
    private static readonly TimeSpan PendingSsoLifetime = TimeSpan.FromMinutes(15);
    private record PendingSso(string Issuer, string Subject, string? Username, DateTime At);

    /// <summary>
    /// The SSO identity waiting to be linked, if this browser verified one in the last
    /// 15 minutes AND then completed a full sign-in to the account asking (marked in
    /// IssueTokensAsync). An already-open session can't pick it up.
    /// </summary>
    private PendingSso? PendingFor(string userId)
    {
        var json = HttpContext.Session.GetString(PendingSsoKey);
        if (json is null || HttpContext.Session.GetString(PendingSsoUserKey) != userId) return null;
        var p = System.Text.Json.JsonSerializer.Deserialize<PendingSso>(json);
        return p is not null && DateTime.UtcNow - p.At <= PendingSsoLifetime ? p : null;
    }

    [HttpGet("oidc/pending")]
    [Authorize]
    public IActionResult OidcPending()
    {
        var p = PendingFor(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return Ok(p is null ? new { pending = false, provider = oidc.DisplayName, username = (string?)null }
                            : new { pending = true, provider = oidc.DisplayName, username = p.Username });
    }

    /// <summary>The person said yes: link the waiting SSO identity to the account they just signed in to.</summary>
    [HttpPost("oidc/pending/link")]
    [Authorize]
    public async Task<IActionResult> OidcPendingLink(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var p = PendingFor(userId);
        if (p is null) return BadRequest(new { message = "That single sign-on has expired. Link it from Settings → Security instead." });
        HttpContext.Session.Remove(PendingSsoKey);
        HttpContext.Session.Remove(PendingSsoUserKey);
        var existing = await db.ExternalLogins.FirstOrDefaultAsync(x => x.Issuer == p.Issuer && x.Subject == p.Subject, ct);
        if (existing is not null && existing.UserId != userId)
            return Conflict(new { message = $"That {oidc.DisplayName} account is already linked to a different Money Tracker account." });
        if (existing is null)
        {
            db.ExternalLogins.Add(new UserExternalLogin { UserId = userId, Issuer = p.Issuer, Subject = p.Subject, DisplayName = p.Username });
            await db.SaveChangesAsync(ct);
            await audit.LogAsync("SSO_LINKED", "ExternalLogin", null, new { provider = oidc.DisplayName, username = p.Username, after = "sign-in" });
        }
        return Ok(new { linked = true });
    }

    /// <summary>"Not now" / cancel: forget the waiting SSO identity.</summary>
    [HttpPost("oidc/pending/dismiss")]
    public IActionResult OidcPendingDismiss()
    {
        HttpContext.Session.Remove(PendingSsoKey);
        HttpContext.Session.Remove(PendingSsoUserKey);
        return NoContent();
    }

    [HttpGet("oidc/links")]
    [Authorize]
    public async Task<IActionResult> OidcLinks(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var links = await db.ExternalLogins.Where(x => x.UserId == userId).OrderBy(x => x.CreatedAt)
            .Select(x => new { x.Id, x.DisplayName, x.CreatedAt, x.LastUsedAt }).ToListAsync(ct);
        return Ok(new { enabled = oidc.Enabled, displayName = oidc.DisplayName, links });
    }

    [HttpPost("oidc/links/{id:int}/remove")]
    [Authorize]
    public async Task<IActionResult> OidcUnlink(int id, [FromBody] ReauthRequest request, CancellationToken ct)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!await ConsumeReauthTokenAsync(user.Id, request.ExportToken))
            return Unauthorized(new { message = "Identity verification required or expired." });
        var link = await db.ExternalLogins.FirstOrDefaultAsync(x => x.Id == id && x.UserId == user.Id, ct);
        if (link is null) return NotFound();
        db.ExternalLogins.Remove(link);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("SSO_UNLINKED", "ExternalLogin", id, new { provider = oidc.DisplayName, username = link.DisplayName });
        return NoContent();
    }

    // ── TOTP setup ───────────────────────────────────────────────────────────

    [HttpPost("mfa/totp/setup")]
    public async Task<IActionResult> TotpSetup([FromBody] string userId)
    {
        if (!MfaStepAuthorized(userId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return NotFound();

        // An already-enrolled user must pass the TOTP challenge (or the
        // authenticated Settings → Security reset flow) — otherwise a password
        // alone could re-key the authenticator and bypass the second factor.
        if (user.MfaEnrolled)
            return Unauthorized(new { message = "Two-factor authentication is already enrolled. Use the authenticator reset in Settings instead." });

        await userManager.ResetAuthenticatorKeyAsync(user);
        var key = await userManager.GetAuthenticatorKeyAsync(user);
        if (key is null) return StatusCode(500, "Failed to generate authenticator key.");

        var uri = GenerateTotpUri(user.Email!, key);
        return Ok(new TotpSetupResponse(key, uri));
    }

    // Live enrollment state for Settings → Security. The JWT/auth context only
    // knows the state as of login — stale the moment a reset disables MFA.
    [HttpGet("mfa/status")]
    [Authorize]
    public async Task<IActionResult> MfaStatus()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        var passkeys = await db.PasskeyCredentials
            .Where(c => c.UserId == userId)
            .OrderBy(c => c.CreatedAt)
            .Select(c => new { id = c.Id, name = c.DeviceName, createdAt = c.CreatedAt, lastUsedAt = c.LastUsedAt })
            .ToListAsync();
        return Ok(new { mfaEnrolled = user.MfaEnrolled, totpEnrolled = user.TotpEnrolled, passkeys });
    }

    // ── TOTP reset (already-logged-in user invalidating/recreating their
    // authenticator) — re-authenticates via the same short-lived, single-use
    // token as Export/account-deletion instead of the pre-login session flag,
    // since there's no login flow in progress here. ──────────────────────────

    [HttpPost("mfa/totp/reset-setup")]
    [Authorize]
    public async Task<IActionResult> TotpResetSetup([FromBody] TotpResetSetupRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();

        var stored = await db.ExportTokens
            .FirstOrDefaultAsync(t => t.Token == request.ExportToken && t.UserId == userId
                                   && !t.IsUsed && t.ExpiresAt > DateTime.UtcNow);
        if (stored is null) return Unauthorized(new { message = "Identity verification required or expired." });

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        stored.IsUsed = true;

        // The old code stops working the instant the key is reset. MfaEnrolled
        // drops to false until the new code is verified below, so an abandoned
        // reset degrades to "no MFA" rather than locking the user out of login
        // entirely with a code they have no way to produce.
        await userManager.ResetAuthenticatorKeyAsync(user);
        user.TotpEnrolled = false;
        user.MfaEnrolled = await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id);
        await userManager.UpdateAsync(user);
        await db.SaveChangesAsync();

        var key = await userManager.GetAuthenticatorKeyAsync(user);
        if (key is null) return StatusCode(500, "Failed to generate authenticator key.");

        await audit.LogAsync("MFA_RESET_STARTED", details: new { type = "TOTP" });

        var uri = GenerateTotpUri(user.Email!, key);
        return Ok(new TotpSetupResponse(key, uri));
    }

    [HttpPost("mfa/totp/reset-enroll")]
    [Authorize]
    public async Task<IActionResult> TotpResetEnroll([FromBody] TotpResetEnrollRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, LockedMessage(user));

        var valid = await userManager.VerifyTwoFactorTokenAsync(
            user,
            userManager.Options.Tokens.AuthenticatorTokenProvider,
            request.Code);

        if (!valid)
        {
            await userManager.AccessFailedAsync(user);
            return BadRequest("Invalid code.");
        }

        await userManager.ResetAccessFailedCountAsync(user);

        user.TotpEnrolled = true;
        user.MfaEnrolled = true;
        await userManager.UpdateAsync(user);

        await audit.LogAsync("MFA_RESET_COMPLETED", details: new { type = "TOTP" });

        return Ok(new { mfaEnrolled = true });
    }

    [HttpPost("mfa/totp/enroll")]
    public async Task<IActionResult> TotpEnroll([FromBody] TotpEnrollRequest request)
    {
        if (!MfaStepAuthorized(request.UserId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(request.UserId);
        if (user is null) return NotFound();

        // Enrolled users authenticate via mfa/totp/verify — enroll is only for
        // first-time setup (see TotpSetup for the bypass this closes).
        if (user.MfaEnrolled)
            return Unauthorized(new { message = "Two-factor authentication is already enrolled." });

        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, LockedMessage(user));

        var valid = await userManager.VerifyTwoFactorTokenAsync(
            user,
            userManager.Options.Tokens.AuthenticatorTokenProvider,
            request.Code);

        if (!valid)
        {
            await userManager.AccessFailedAsync(user);
            return BadRequest("Invalid code.");
        }

        await userManager.ResetAccessFailedCountAsync(user);

        user.TotpEnrolled = true;
        user.MfaEnrolled = true;
        await userManager.UpdateAsync(user);

        await audit.LogAsync("MFA_ENROLLED", details: new { type = "TOTP" });

        return await IssueTokensAsync(user, "totp");
    }

    // ── TOTP login (step 2) ──────────────────────────────────────────────────

    [HttpPost("mfa/totp/verify")]
    public async Task<IActionResult> TotpVerify([FromBody] TotpLoginRequest request)
    {
        if (!MfaStepAuthorized(request.UserId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(request.UserId);
        if (user is null) return NotFound();
        if (!user.TotpEnrolled)
            return Unauthorized(new { message = "No authenticator app is set up for this account. Use your passkey." });

        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, LockedMessage(user));

        var valid = await userManager.VerifyTwoFactorTokenAsync(
            user,
            userManager.Options.Tokens.AuthenticatorTokenProvider,
            request.Code);

        if (!valid)
        {
            await userManager.AccessFailedAsync(user);
            return Unauthorized("Invalid or expired code.");
        }

        await userManager.ResetAccessFailedCountAsync(user);

        return await IssueTokensAsync(user, "totp");
    }

    // ── Passkey: first-time setup (step 2 of sign-up / first login) ───────────

    [HttpPost("passkey/register/begin")]
    public async Task<IActionResult> PasskeyRegisterBegin([FromBody] string userId)
    {
        if (!MfaStepAuthorized(userId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return NotFound();

        // Same rule as TOTP setup: once enrolled, a password alone must never be
        // enough to register a fresh second factor (that would bypass the old one).
        // Adding more passkeys later goes through Settings → Security.
        if (user.MfaEnrolled)
            return Unauthorized(new { message = "Two-factor authentication is already set up." });

        var optionsJson = await passkeyService.BeginRegistrationAsync(user);
        HttpContext.Session.SetString("passkeyRegOptions", optionsJson);
        return Content(optionsJson, "application/json");
    }

    [HttpPost("passkey/register/complete")]
    public async Task<IActionResult> PasskeyRegisterComplete([FromBody] PasskeyRegisterCompleteRequest request)
    {
        if (!MfaStepAuthorized(request.UserId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(request.UserId);
        if (user is null) return NotFound();
        if (user.MfaEnrolled)
            return Unauthorized(new { message = "Two-factor authentication is already set up." });

        var optionsJson = HttpContext.Session.GetString("passkeyRegOptions");
        if (optionsJson is null) return BadRequest(new { message = "Passkey setup timed out. Please try again." });
        HttpContext.Session.Remove("passkeyRegOptions");

        UserPasskeyCredential credential;
        try
        {
            credential = await passkeyService.CompleteRegistrationAsync(user, request.AttestationResponseJson, optionsJson, request.DeviceName);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Passkey verification failed: {Error}", ex.Message);
            return BadRequest(new { message = "The passkey couldn't be verified. Please try again." });
        }

        db.PasskeyCredentials.Add(credential);
        user.MfaEnrolled = true;
        await userManager.UpdateAsync(user);
        await db.SaveChangesAsync();
        await audit.LogAsync("MFA_ENROLLED", details: new { type = "Passkey" });

        return await IssueTokensAsync(user, "passkey");
    }

    // ── Passkey sign-in (step 2) ──────────────────────────────────────────────

    [HttpPost("passkey/login/begin")]
    public async Task<IActionResult> PasskeyLoginBegin([FromBody] string userId)
    {
        if (!MfaStepAuthorized(userId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return NotFound();
        if (!await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id))
            return BadRequest(new { message = "No passkey is set up for this account. Use your authenticator app." });
        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, LockedMessage(user));

        var optionsJson = await passkeyService.BeginAuthenticationAsync(user);
        HttpContext.Session.SetString("passkeyAuthOptions", optionsJson);
        return Content(optionsJson, "application/json");
    }

    [HttpPost("passkey/login/complete")]
    public async Task<IActionResult> PasskeyLoginComplete([FromBody] PasskeyLoginCompleteRequest request)
    {
        // The password step must have been completed for this same user first.
        if (!MfaStepAuthorized(request.UserId)) return Unauthorized("Password verification required.");

        var user = await userManager.FindByIdAsync(request.UserId);
        if (user is null) return Unauthorized();
        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, LockedMessage(user));

        var optionsJson = HttpContext.Session.GetString("passkeyAuthOptions");
        if (optionsJson is null) return BadRequest(new { message = "Passkey sign-in timed out. Please try again." });
        HttpContext.Session.Remove("passkeyAuthOptions");

        try
        {
            await passkeyService.CompleteAuthenticationAsync(user, request.AssertionResponseJson, optionsJson);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Passkey verification failed: {Error}", ex.Message);
            await userManager.AccessFailedAsync(user);
            return Unauthorized(new { message = "That passkey couldn't be verified for this account." });
        }

        await db.SaveChangesAsync();   // sign counter / last used
        await userManager.ResetAccessFailedCountAsync(user);
        return await IssueTokensAsync(user, "passkey");
    }

    // ── Passwordless sign-in (passkey only) ──────────────────────────────────
    // A passkey with user verification is already two factors (the device and
    // the PIN/biometric unlocking it), so it signs in on its own; email +
    // password + second factor stays as the fallback. Failures are kept vague
    // so the endpoint can't be used to probe which passkeys are registered.

    [HttpPost("passkey/signin/begin")]
    public IActionResult PasskeySigninBegin([FromBody] PasskeySigninBeginRequest? request)
    {
        HttpContext.Session.SetString("rememberMe", request?.RememberMe == true ? "1" : "0");
        var optionsJson = passkeyService.BeginPasswordlessAuthentication();
        HttpContext.Session.SetString("passkeySigninOptions", optionsJson);
        return Content(optionsJson, "application/json");
    }

    [HttpPost("passkey/signin/complete")]
    public async Task<IActionResult> PasskeySigninComplete([FromBody] PasskeySigninCompleteRequest request)
    {
        var optionsJson = HttpContext.Session.GetString("passkeySigninOptions");
        if (optionsJson is null) return BadRequest(new { message = "Passkey sign-in timed out. Please try again." });
        HttpContext.Session.Remove("passkeySigninOptions");

        UserPasskeyCredential credential;
        try
        {
            credential = await passkeyService.CompletePasswordlessAuthenticationAsync(request.AssertionResponseJson, optionsJson);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Passkey verification failed: {Error}", ex.Message);
            await audit.LogSystemAsync("LOGIN_FAILED", details: new { method = "passkey-only" });
            return Unauthorized(new { message = "That passkey couldn't be verified. Try again, or sign in with your email and password." });
        }

        var user = credential.User;
        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, LockedMessage(user));

        await db.SaveChangesAsync();   // sign counter / last used
        await userManager.ResetAccessFailedCountAsync(user);
        return await IssueTokensAsync(user, "passkey-only");
    }

    // ── Passkeys in Settings → Security (signed in; changes need a fresh
    // identity check, like the authenticator reset) ──────────────────────────

    [HttpPost("passkeys/add/begin")]
    [Authorize]
    public async Task<IActionResult> PasskeyAddBegin([FromBody] ReauthRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!await ConsumeReauthTokenAsync(user.Id, request.ExportToken))
            return Unauthorized(new { message = "Identity verification required or expired." });

        var optionsJson = await passkeyService.BeginRegistrationAsync(user);
        HttpContext.Session.SetString($"passkeyAddOptions:{user.Id}", optionsJson);
        return Content(optionsJson, "application/json");
    }

    [HttpPost("passkeys/add/complete")]
    [Authorize]
    public async Task<IActionResult> PasskeyAddComplete([FromBody] PasskeyAddCompleteRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();

        var key = $"passkeyAddOptions:{user.Id}";
        var optionsJson = HttpContext.Session.GetString(key);
        if (optionsJson is null) return BadRequest(new { message = "Adding the passkey timed out. Please start again." });
        HttpContext.Session.Remove(key);

        UserPasskeyCredential credential;
        try
        {
            credential = await passkeyService.CompleteRegistrationAsync(user, request.AttestationResponseJson, optionsJson, request.DeviceName);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or InvalidOperationException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Passkey verification failed: {Error}", ex.Message);
            return BadRequest(new { message = "The passkey couldn't be verified. Please try again." });
        }

        db.PasskeyCredentials.Add(credential);
        user.MfaEnrolled = true;
        await userManager.UpdateAsync(user);
        await db.SaveChangesAsync();
        await audit.LogAsync("PASSKEY_ADDED", "Passkey", credential.Id);
        return Ok(new { id = credential.Id });
    }

    [HttpPut("passkeys/{id:int}")]
    [Authorize]
    public async Task<IActionResult> PasskeyRename(int id, [FromBody] PasskeyRenameRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var credential = await db.PasskeyCredentials.FirstOrDefaultAsync(c => c.Id == id && c.UserId == user.Id);
        if (credential is null) return NotFound();
        var name = request.Name?.Trim();
        credential.DeviceName = string.IsNullOrEmpty(name) ? null : name[..Math.Min(name.Length, 100)];
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("passkeys/{id:int}/remove")]
    [Authorize]
    public async Task<IActionResult> PasskeyRemove(int id, [FromBody] ReauthRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        var credential = await db.PasskeyCredentials.FirstOrDefaultAsync(c => c.Id == id && c.UserId == user.Id);
        if (credential is null) return NotFound();

        // Signing in always needs a second factor: never remove the last one.
        var others = await db.PasskeyCredentials.CountAsync(c => c.UserId == user.Id && c.Id != id);
        if (others == 0 && !user.TotpEnrolled)
            return Conflict(new { message = "This is your only second factor. Add another passkey or set up the authenticator app before removing it." });
        if (!await ConsumeReauthTokenAsync(user.Id, request.ExportToken))
            return Unauthorized(new { message = "Identity verification required or expired." });

        db.PasskeyCredentials.Remove(credential);
        await db.SaveChangesAsync();
        await audit.LogAsync("PASSKEY_REMOVED", "Passkey", id);
        return NoContent();
    }

    /// <summary>Turns off the authenticator app; only allowed while a passkey remains.</summary>
    [HttpPost("mfa/totp/remove")]
    [Authorize]
    public async Task<IActionResult> TotpRemove([FromBody] ReauthRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!user.TotpEnrolled) return NoContent();
        if (!await db.PasskeyCredentials.AnyAsync(c => c.UserId == user.Id))
            return Conflict(new { message = "The authenticator app is your only second factor. Add a passkey before removing it." });
        if (!await ConsumeReauthTokenAsync(user.Id, request.ExportToken))
            return Unauthorized(new { message = "Identity verification required or expired." });

        await userManager.ResetAuthenticatorKeyAsync(user);   // old codes stop working
        user.TotpEnrolled = false;
        await userManager.UpdateAsync(user);
        await audit.LogAsync("MFA_REMOVED", details: new { type = "TOTP" });
        return NoContent();
    }

    // ── Email verification ────────────────────────────────────────────────────
    // When the server can send email (SMTP configured), every account except the
    // demo one must verify its email address before it can sign in: after the
    // password and second factor succeed, a 6-digit code is emailed and the
    // sign-in finishes only once it's entered. Existing sessions are asked to
    // sign in again (refresh refuses) so they verify too. Auth:RequireEmailVerification
    // = false (REQUIRE_EMAIL_VERIFICATION in .env) turns it off — the way back
    // in if email stops working.

    private bool NeedsEmailVerification(ApplicationUser user) => verificationPolicy.Needs(user);

    /// <summary>How soon an already-signed-in session may be sent another code (tab focus refreshes often).</summary>
    private static readonly TimeSpan SessionCodeInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A signed-in session whose account must now verify: email a code (at most every
    /// few minutes), remember the session for /email/verify, and tell the app to open
    /// the verification screen (401 with code "email_verification_required").
    /// </summary>
    private async Task<IActionResult> RefreshNeedsVerificationAsync(RefreshToken stored)
    {
        var user = stored.User;
        HttpContext.Session.SetString("emailVerifyUserId", user.Id);
        HttpContext.Session.SetString("emailVerifyMethod", "session");
        HttpContext.Session.SetString("emailVerifyRefreshTokenId", stored.Id.ToString());
        // Keep "remember me": a long-lived session gets a long-lived one back after verifying.
        HttpContext.Session.SetString("rememberMe", (stored.ExpiresAt - stored.CreatedAt).TotalDays > (jwtService.SessionDays + jwtService.RememberMeDays) / 2.0 ? "1" : "0");
        if (verificationPolicy.TryClaimSessionCode(user.Id, SessionCodeInterval))
        {
            try { await SendVerificationCodeAsync(user); }
            catch (Exception ex)
            {
                verificationPolicy.ReleaseSessionCode(user.Id);
                logger.LogWarning(ex, "Couldn't send the email verification code");
                return StatusCode(503, new { code = EmailVerificationPolicy.Code, email = user.Email,
                    message = "Please verify your email address, but the verification email couldn't be sent. Try again in a moment." });
            }
            await audit.LogAsync("EMAIL_VERIFICATION_SENT", details: new { email = user.Email, signedIn = true });
        }
        return Unauthorized(new { code = EmailVerificationPolicy.Code, email = user.Email,
            message = "Please verify your email address to keep using Money Tracker. We've emailed you a code." });
    }

    private const string EmailVerifyPurpose = "EmailVerification";
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    private async Task SendVerificationCodeAsync(ApplicationUser user)
    {
        var code = await userManager.GenerateUserTokenAsync(user, TokenOptions.DefaultEmailProvider, EmailVerifyPurpose);
        var (text, html) = new EmailLayout("Verify your email address")
            .Intro($"Your Money Tracker verification code is {code}")
            .Intro("Enter it on the sign-in screen within 5 minutes to confirm this address and finish signing in.")
            .Intro("If you didn't just try to sign in to Money Tracker, someone has your password: change it and check your passkeys in Settings → Security.")
            .Render(EmailLayout.AppUrl(config), "This email was sent because someone signed in to a Money Tracker account using this address.");
        await emailSender.SendAsync(user.Email!, $"Money Tracker verification code: {code}", text, html);
        HttpContext.Session.SetString("emailVerifySentAt", DateTime.UtcNow.ToString("O"));
    }

    // Called by IssueTokensAsync instead of issuing tokens when verification is needed.
    private async Task<IActionResult> BeginEmailVerificationAsync(ApplicationUser user, string method)
    {
        HttpContext.Session.SetString("emailVerifyUserId", user.Id);
        HttpContext.Session.SetString("emailVerifyMethod", method);
        HttpContext.Session.Remove("mfaUserId");
        HttpContext.Session.Remove("emailVerifyRefreshTokenId");   // a fresh sign-in, not an open session
        try
        {
            await SendVerificationCodeAsync(user);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't send the email verification code");
            return StatusCode(503, new { message = "We couldn't send your verification email. Try again in a moment; if it keeps failing, the server's email settings need attention." });
        }
        await audit.LogAsync("EMAIL_VERIFICATION_SENT", details: new { email = user.Email });
        return Ok(new { requiresEmailVerification = true, email = user.Email });
    }

    public record EmailVerifyRequest(string Code);

    [HttpPost("email/verify")]
    public async Task<IActionResult> VerifyEmail(EmailVerifyRequest request)
    {
        var userId = HttpContext.Session.GetString("emailVerifyUserId");
        if (userId is null) return Unauthorized(new { message = "Your sign-in timed out. Please sign in again." });
        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized(new { message = "Your sign-in timed out. Please sign in again." });
        if (await userManager.IsLockedOutAsync(user))
            return StatusCode(429, new { message = LockedMessage(user) });

        var ok = await userManager.VerifyUserTokenAsync(user, TokenOptions.DefaultEmailProvider, EmailVerifyPurpose, (request.Code ?? "").Trim());
        if (!ok)
        {
            await userManager.AccessFailedAsync(user);
            return Unauthorized(new { message = "That code isn't right or has expired. Check the latest email, or send a new code." });
        }

        user.EmailConfirmed = true;
        await userManager.UpdateAsync(user);
        await userManager.ResetAccessFailedCountAsync(user);
        verificationPolicy.Verified(user.Id);
        var method = HttpContext.Session.GetString("emailVerifyMethod") ?? "password";
        // Verifying from an already-signed-in session: retire that session's token (new ones are issued below).
        if (int.TryParse(HttpContext.Session.GetString("emailVerifyRefreshTokenId"), out var oldTokenId))
        {
            var old = await db.RefreshTokens.FirstOrDefaultAsync(r => r.Id == oldTokenId && r.UserId == user.Id);
            if (old is not null) { RevokeOutright(old); await db.SaveChangesAsync(); }
        }
        HttpContext.Session.Remove("emailVerifyUserId");
        HttpContext.Session.Remove("emailVerifyMethod");
        HttpContext.Session.Remove("emailVerifyRefreshTokenId");
        await audit.LogAsync("EMAIL_VERIFIED", details: new { email = user.Email });
        return await IssueTokensAsync(user, method);
    }

    [HttpPost("email/resend")]
    public async Task<IActionResult> ResendVerificationEmail()
    {
        var userId = HttpContext.Session.GetString("emailVerifyUserId");
        if (userId is null) return Unauthorized(new { message = "Your sign-in timed out. Please sign in again." });
        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized(new { message = "Your sign-in timed out. Please sign in again." });
        if (DateTime.TryParse(HttpContext.Session.GetString("emailVerifySentAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var sentAt)
            && DateTime.UtcNow - sentAt < ResendCooldown)
            return StatusCode(429, new { message = "A code was just sent — wait a minute before asking for another." });
        try
        {
            await SendVerificationCodeAsync(user);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't resend the email verification code");
            return StatusCode(503, new { message = "We couldn't send the email. Try again in a moment." });
        }
        return Ok(new { email = user.Email });
    }

    // ── Token refresh ─────────────────────────────────────────────────────────

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh()
    {
        var tokenValue = Request.Cookies["refreshToken"];
        if (string.IsNullOrEmpty(tokenValue))
            return Unauthorized("No refresh token.");

        var stored = await db.RefreshTokens
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.Token == tokenValue);

        if (stored is null || stored.ExpiresAt < DateTime.UtcNow)
            return Unauthorized("Refresh token is invalid or expired.");

        if (stored.IsRevoked)
        {
            // Tokens rotate on every use, and the app refreshes whenever a tab
            // becomes visible. Two tabs waking together legitimately present
            // the same cookie, so the loser of that race is not an attacker —
            // honour a just-rotated token briefly instead of signing them out.
            var revokedAgo = DateTime.UtcNow - (stored.RevokedAt ?? DateTime.MinValue);
            if (revokedAgo > RefreshReuseGrace)
            {
                // Outside the grace window this is a replay of a token that was
                // already spent: either it leaked, or this device never got the
                // reply that replaced it (phone locked mid-request, dropped
                // connection). Either way, end that one sign-in — its whole
                // family, so a thief and the device it came from both lose it —
                // but leave the user's other devices signed in.
                var family = db.RefreshTokens.Where(r => r.UserId == stored.UserId && r.FamilyId == stored.FamilyId).Where(StillUsable);
                await family.ForEachAsync(RevokeOutright);
                await db.SaveChangesAsync();

                await audit.LogAsync("REFRESH_TOKEN_REUSE", "User", null,
                    new { userId = stored.UserId, message = "Revoked token replayed; that device's session was signed out (other devices unaffected)." });

                Response.Cookies.Delete("refreshToken");
                return Unauthorized("Refresh token is invalid or expired.");
            }
        }

        // Signed in before email verification was required (or before verifying):
        // the session stays put, but nothing more until the address is confirmed —
        // the code is emailed and the app opens the verification screen. Checked
        // before rotating, so repeated refreshes (tab focus, other tabs) keep
        // getting this answer instead of tripping the reuse check above; the
        // session's token is retired when verification issues new ones.
        if (NeedsEmailVerification(stored.User))
            return await RefreshNeedsVerificationAsync(stored);

        if (!stored.IsRevoked)
        {
            stored.IsRevoked = true;
            stored.RevokedAt = DateTime.UtcNow;
        }

        // Same one-time cleanup IssueTokensAsync runs. Refresh builds its
        // tokens inline rather than going through that method, so without this
        // the migration only ever fired on a full sign-in — not on the silent
        // refresh that the service's own docs claim covers it.
        await voidCategoryMigration.RunIfNeededAsync(stored.User);
        await voidPayeeMigration.RunIfNeededAsync(stored.User);
        await duplicateNameMerge.RunAsync(stored.User);

        // An administrator locked this account: the session ends here.
        if (AdminAccess.IsAdminLocked(stored.User))
        {
            RevokeOutright(stored);
            await db.SaveChangesAsync();
            Response.Cookies.Delete("refreshToken");
            return Unauthorized("This account has been locked by an administrator.");
        }
        var role  = await adminAccess.RoleForTokenAsync(stored.User);

        var (accessToken, expiry) = jwtService.GenerateAccessToken(stored.User, role);

        // Preserve remember-me: a token that lived longer than halfway between the
        // two durations was a remember-me token.
        bool wasRememberMe   = (stored.ExpiresAt - stored.CreatedAt).TotalDays > (jwtService.SessionDays + jwtService.RememberMeDays) / 2.0;
        var newExpiry        = DateTime.UtcNow.AddDays(wasRememberMe ? jwtService.RememberMeDays : jwtService.SessionDays);
        var (newRefresh, _)  = jwtService.GenerateRefreshToken(newExpiry);

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId    = stored.User.Id,
            Token     = newRefresh,
            ExpiresAt = newExpiry,
            FamilyId  = stored.FamilyId,   // same device, same sign-in
        });

        // Rotation adds a row every time a tab regains focus, and nothing else
        // ever removed them. Drop this user's long-dead tokens as we go —
        // they're useless past expiry and the table grew without bound.
        var staleCutoff = DateTime.UtcNow.AddDays(-30);
        var stale = db.RefreshTokens.Where(r => r.UserId == stored.UserId && r.ExpiresAt < staleCutoff);
        db.RefreshTokens.RemoveRange(stale);

        await db.SaveChangesAsync();

        SetRefreshCookie(newRefresh, wasRememberMe ? newExpiry : null);
        return Ok(new TokenResponse(accessToken, expiry, role, stored.User.MfaEnrolled,
            RequiresTimeZone: string.IsNullOrWhiteSpace(stored.User.TimeZoneId)));
    }

    // ── Change Password ───────────────────────────────────────────────────────

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await userManager.FindByIdAsync(userId!);
        if (user is null) return Unauthorized();

        if (IsDemoMode && user.Email == MoneyTracker.Services.DemoSeeder.DemoEmail)
            return BadRequest(new { message = "Password cannot be changed for the demo account." });

        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
            return BadRequest(new { message = string.Join(" ", result.Errors.Select(e => e.Description)) });

        // Revoke every refresh token, including this session's — a password
        // change should not leave any pre-change session alive, and singling
        // out the current one would mean trusting a cookie that was issued
        // under the old credentials.
        var tokens = db.RefreshTokens.Where(r => r.UserId == userId).Where(StillUsable);
        await tokens.ForEachAsync(RevokeOutright);
        await db.SaveChangesAsync();

        await audit.LogAsync("PASSWORD_CHANGE");

        Response.Cookies.Delete("refreshToken");
        return Ok(new { message = "Password changed successfully. You have been signed out everywhere and will need to sign in again." });
    }

    // ── Logout all sessions ───────────────────────────────────────────────────

    [HttpPost("logout-all")]
    [Authorize]
    public async Task<IActionResult> LogoutAll()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is not null)
        {
            var tokens = db.RefreshTokens.Where(r => r.UserId == userId).Where(StillUsable);
            await tokens.ForEachAsync(RevokeOutright);
            await db.SaveChangesAsync();
        }

        await audit.LogAsync("LOGOUT_ALL");
        Response.Cookies.Delete("refreshToken");
        return NoContent();
    }

    // ── Logout ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Signs out THIS session only — revokes the refresh token presented by
    /// this browser's cookie and leaves other devices alone. It previously
    /// revoked every token the user had, which made it identical to
    /// logout-all: signing out on a laptop also killed the phone.
    /// </summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var tokenValue = Request.Cookies["refreshToken"];
        if (userId is not null && !string.IsNullOrEmpty(tokenValue))
        {
            var current = await db.RefreshTokens
                .FirstOrDefaultAsync(r => r.Token == tokenValue && r.UserId == userId && !r.IsRevoked);
            if (current is not null)
            {
                RevokeOutright(current);
                await db.SaveChangesAsync();
            }
        }

        await audit.LogAsync("LOGOUT");
        Response.Cookies.Delete("refreshToken");
        return NoContent();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// True when the current session has completed password verification
    /// (login or register) for the given user. Required before any MFA
    /// setup/verify or passkey operation may proceed.
    /// </summary>
    private static string LockedMessage(ApplicationUser user) => AdminAccess.IsAdminLocked(user)
        ? "This account has been locked by an administrator."
        : "Account locked due to too many failed attempts. Try again later.";

    private bool MfaStepAuthorized(string userId) =>
        HttpContext.Session.GetString("mfaUserId") == userId;

    private async Task<ApplicationUser?> CurrentUserAsync()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return userId is null ? null : await userManager.FindByIdAsync(userId);
    }

    /// <summary>
    /// Uses up a fresh identity-check token (from /api/export/confirm-identity,
    /// the same one the authenticator reset uses). True when it was valid.
    /// </summary>
    private async Task<bool> ConsumeReauthTokenAsync(string userId, string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var stored = await db.ExportTokens
            .FirstOrDefaultAsync(t => t.Token == token && t.UserId == userId && !t.IsUsed && t.ExpiresAt > DateTime.UtcNow);
        if (stored is null) return false;
        stored.IsUsed = true;
        await db.SaveChangesAsync();
        return true;
    }

    private async Task<IActionResult> IssueTokensAsync(ApplicationUser user, string method = "password")
    {
        // Every sign-in path ends here, so this is where an unverified email
        // address stops it (see NeedsEmailVerification).
        if (NeedsEmailVerification(user))
            return await BeginEmailVerificationAsync(user, method);

        // Runs once per user (see VoidCategoriesMigrated) — this is the one
        // chokepoint every login path and silent token refresh funnels
        // through, so it fires "next time the app loads" for free.
        await voidCategoryMigration.RunIfNeededAsync(user);
        await voidPayeeMigration.RunIfNeededAsync(user);
        await duplicateNameMerge.RunAsync(user);

        // Every sign-in path ends here, so this is where an administrator's lock stops it.
        if (AdminAccess.IsAdminLocked(user))
            return StatusCode(403, new { message = "This account has been locked by an administrator." });
        var role       = await adminAccess.RoleForTokenAsync(user);
        var rememberMe = HttpContext.Session.GetString("rememberMe") == "1";

        var (accessToken, expiry) = jwtService.GenerateAccessToken(user, role);

        // Remember Me: persistent cookie for RememberMeDays; otherwise session cookie (closes with browser)
        DateTime? refreshExpiry = DateTime.UtcNow.AddDays(rememberMe ? jwtService.RememberMeDays : jwtService.SessionDays);
        var refreshToken = jwtService.GenerateRefreshToken(refreshExpiry.Value).token;

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId    = user.Id,
            Token     = refreshToken,
            ExpiresAt = refreshExpiry.Value,
            FamilyId  = Guid.NewGuid().ToString(),   // a new sign-in starts its own family
        });
        await db.SaveChangesAsync();

        SetRefreshCookie(refreshToken, rememberMe ? refreshExpiry : null);
        HttpContext.Session.Remove("mfaUserId");
        // A full sign-in after an unlinked SSO sign-in in this browser: this account may now confirm the link.
        if (HttpContext.Session.GetString(PendingSsoKey) is not null && method != "session" && method != "sso")
            HttpContext.Session.SetString(PendingSsoUserKey, user.Id);
        await audit.LogAsync("LOGIN", details: new { email = user.Email, method });
        // "session": an already-signed-in session carrying on after verifying its email — not a new sign-in.
        if (!(IsDemoMode && user.Email == MoneyTracker.Services.DemoSeeder.DemoEmail) && method != "session")
            loginAlerts.Enqueue(new LoginAlertQueue.Alert(user.Id, DateTime.UtcNow, method,
                HttpContext.Connection.RemoteIpAddress?.ToString(), Request.Headers.UserAgent.ToString()));
        return Ok(new TokenResponse(accessToken, expiry, role, user.MfaEnrolled,
            RequiresTimeZone: string.IsNullOrWhiteSpace(user.TimeZoneId)));
    }

    /// <summary>Sign-in page facts: how long "Remember me" lasts.</summary>
    [HttpGet("options")]
    public IActionResult SignInOptions() => Ok(new { rememberMeDays = jwtService.RememberMeDays, sessionDays = jwtService.SessionDays });

    private void SetRefreshCookie(string token, DateTime? expires)
    {
        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure   = Request.IsHttps, // allow plain-HTTP local dev; HTTPS in production
            SameSite = SameSiteMode.Strict,
        };
        // Persistent cookie only when Remember Me was checked
        if (expires.HasValue) options.Expires = expires.Value;
        Response.Cookies.Append("refreshToken", token, options);
    }

    private string GenerateTotpUri(string email, string key)
    {
        const string issuer = "MoneyTracker";
        var encodedIssuer   = urlEncoder.Encode(issuer);
        var encodedEmail    = urlEncoder.Encode(email);
        var encodedKey      = urlEncoder.Encode(key);
        return $"otpauth://totp/{encodedIssuer}:{encodedEmail}?secret={encodedKey}&issuer={encodedIssuer}&digits=6";
    }

    private async Task EnsureRolesExistAsync()
    {
        foreach (var role in new[] { Roles.Admin, Roles.Standard })
        {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));
        }
    }
}

// ── Supplementary request DTOs used only in this controller ──────────────────

public record TotpEnrollRequest(string UserId, string Code);
public record TotpLoginRequest(string UserId, string Code);
public record TotpResetSetupRequest(string ExportToken);
public record TotpResetEnrollRequest(string Code);
public record PasskeyRegisterCompleteRequest(
    string UserId,
    string AttestationResponseJson,
    string? DeviceName);
public record PasskeySigninBeginRequest(bool RememberMe);
public record PasskeySigninCompleteRequest(string AssertionResponseJson);
public record PasskeyLoginCompleteRequest(
    string UserId,
    string AssertionResponseJson);
public record PasskeyAddCompleteRequest(string AttestationResponseJson, string? DeviceName);
public record PasskeyRenameRequest(string? Name);
/// <summary>A fresh identity-check token from /api/export/confirm-identity.</summary>
public record ReauthRequest(string? ExportToken);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
