using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace MoneyTracker.Auth.Services;

/// <summary>
/// Single sign-on with an OpenID Connect provider such as Authelia
/// (authorization code flow with PKCE, confidential or public client).
/// Configured only from the environment (Oidc:*); off when Oidc:Authority or
/// Oidc:ClientId is empty.
/// </summary>
public class OidcService(IConfiguration config, IHttpClientFactory httpFactory, IMemoryCache cache, ILogger<OidcService> logger)
{
    public const string HttpClientName = "oidc";
    public const string BindingCookie = "mt_oidc";
    private static readonly TimeSpan FlowLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(2);

    public string Authority => (config["Oidc:Authority"] ?? "").Trim().TrimEnd('/');
    public string ClientId => (config["Oidc:ClientId"] ?? "").Trim();
    private string? ClientSecret => string.IsNullOrWhiteSpace(config["Oidc:ClientSecret"]) ? null : config["Oidc:ClientSecret"]!.Trim();
    public string DisplayName => string.IsNullOrWhiteSpace(config["Oidc:DisplayName"]) ? "Authelia" : config["Oidc:DisplayName"]!.Trim();
    private string Scopes => string.IsNullOrWhiteSpace(config["Oidc:Scopes"]) ? "openid profile email" : config["Oidc:Scopes"]!.Trim();
    /// <summary>client_secret_basic (Authelia's default) or client_secret_post.</summary>
    private bool SecretInBody => string.Equals(config["Oidc:TokenAuthMethod"], "client_secret_post", StringComparison.OrdinalIgnoreCase);
    public string AppUrl => (config["App:Url"] ?? config["Fido2:Origin"] ?? "").Split(',')[0].Trim().TrimEnd('/');
    public string RedirectUri => AppUrl + "/api/auth/oidc/callback";

    public bool Enabled => Authority.Length > 0 && ClientId.Length > 0 && AppUrl.Length > 0;

    private ConfigurationManager<OpenIdConnectConfiguration>? _discovery;
    private ConfigurationManager<OpenIdConnectConfiguration> Discovery => _discovery ??= new(
        Authority + "/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever(),
        new HttpDocumentRetriever(httpFactory.CreateClient(HttpClientName)) { RequireHttps = config["Oidc:AllowHttp"] != "true" });

    // ── Flow state ───────────────────────────────────────────────────────────

    public enum FlowMode { SignIn, Link }

    public record Flow(FlowMode Mode, string? UserId, bool RememberMe, string Nonce, string Verifier, string BindingHash);

    /// <summary>What a verified callback hands to the app to finish signing in.</summary>
    public record Ticket(string Issuer, string Subject, string? Username, bool ProviderMfa, bool RememberMe, string BindingHash, string? Amr, string? Email = null);

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Random32() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// Starts a sign-in or link. Returns the provider URL to open and the value
    /// for the browser-binding cookie (so a callback can only be completed in
    /// the browser that started it).
    /// </summary>
    public async Task<(string url, string binding)> BeginAsync(FlowMode mode, string? userId, bool rememberMe, CancellationToken ct)
    {
        var meta = await Discovery.GetConfigurationAsync(ct);
        var state = Random32();
        var binding = Random32();
        var flow = new Flow(mode, userId, rememberMe, Random32(), Random32(), Hash(binding));
        cache.Set("oidc:flow:" + state, flow, FlowLifetime);

        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(flow.Verifier)));
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["scope"] = Scopes,
            ["state"] = state,
            ["nonce"] = flow.Nonce,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        };
        var url = meta.AuthorizationEndpoint + (meta.AuthorizationEndpoint.Contains('?') ? "&" : "?")
            + string.Join("&", q.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return (url, binding);
    }

    /// <summary>Takes (and forgets) the flow for a returned state, if it belongs to this browser.</summary>
    public Flow? TakeFlow(string? state, string? binding)
    {
        if (string.IsNullOrEmpty(state) || string.IsNullOrEmpty(binding)) return null;
        var key = "oidc:flow:" + state;
        if (!cache.TryGetValue(key, out Flow? flow) || flow is null) return null;
        cache.Remove(key); // one use only
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(flow.BindingHash), Encoding.ASCII.GetBytes(Hash(binding))) ? flow : null;
    }

    public string IssueTicket(Ticket t)
    {
        var id = Random32();
        cache.Set("oidc:ticket:" + Hash(id), t, TicketLifetime);
        return id;
    }

    public Ticket? TakeTicket(string? id, string? binding)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(binding)) return null;
        var key = "oidc:ticket:" + Hash(id);
        if (!cache.TryGetValue(key, out Ticket? t) || t is null) return null;
        cache.Remove(key);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(t.BindingHash), Encoding.ASCII.GetBytes(Hash(binding))) ? t : null;
    }

    // ── Code exchange + id token validation ─────────────────────────────────

    public record Identity(string Issuer, string Subject, string? Username, string[] Amr, string? Email = null);

    /// <summary>Exchanges the code and validates the id token (signature, issuer, audience, expiry, nonce).</summary>
    public async Task<Identity> RedeemAsync(string code, Flow flow, CancellationToken ct)
    {
        var meta = await Discovery.GetConfigurationAsync(ct);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = flow.Verifier,
            ["client_id"] = ClientId,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, meta.TokenEndpoint);
        if (ClientSecret is not null)
        {
            if (SecretInBody) form["client_secret"] = ClientSecret;
            else req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(ClientId)}:{Uri.EscapeDataString(ClientSecret)}")));
        }
        req.Content = new FormUrlEncodedContent(form);
        using var res = await httpFactory.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogWarning("OIDC token request failed: {Status} {Body}", (int)res.StatusCode, body.Length > 300 ? body[..300] : body);
            throw new SecurityTokenException("The sign-in provider refused the code.");
        }
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("id_token", out var idTok) || idTok.GetString() is not { Length: > 0 } idToken)
            throw new SecurityTokenException("The sign-in provider returned no id token.");

        var parameters = new TokenValidationParameters
        {
            ValidIssuer = meta.Issuer,
            ValidAudience = ClientId,
            IssuerSigningKeys = meta.SigningKeys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            RequireSignedTokens = true,
        };
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        handler.ValidateToken(idToken, parameters, out var validated);
        var jwt = (JwtSecurityToken)validated;

        var nonce = jwt.Claims.FirstOrDefault(c => c.Type == "nonce")?.Value;
        if (nonce is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(nonce), Encoding.ASCII.GetBytes(flow.Nonce)))
            throw new SecurityTokenException("The sign-in response didn't match this request.");
        var sub = jwt.Subject;
        if (string.IsNullOrEmpty(sub)) throw new SecurityTokenException("The sign-in provider returned no user id.");

        var username = jwt.Claims.FirstOrDefault(c => c.Type == "preferred_username")?.Value
            ?? jwt.Claims.FirstOrDefault(c => c.Type == "email")?.Value
            ?? jwt.Claims.FirstOrDefault(c => c.Type == "name")?.Value;
        var amr = jwt.Claims.Where(c => c.Type == "amr").Select(c => c.Value).ToArray();
        var email = jwt.Claims.FirstOrDefault(c => c.Type == "email")?.Value;
        return new Identity(jwt.Issuer, sub, username, amr, email);
    }

    /// <summary>
    /// True when the provider says it used two factors (OpenID "amr" values,
    /// RFC 8176): "mfa", or a password plus a one-time code, security key,
    /// SMS or similar. Authelia sends "mfa" after a two-factor sign-in and only
    /// "pwd" for one-factor. No amr means no proof, so the app asks for its own.
    /// </summary>
    public static bool ProvesMfa(IEnumerable<string> amr)
    {
        var set = amr.Select(a => a.Trim().ToLowerInvariant()).ToHashSet();
        if (set.Contains("mfa")) return true;
        string[] knowledge = ["pwd", "pin", "kba"];
        string[] possession = ["otp", "hwk", "swk", "sms", "tel", "sc", "pop"];
        string[] inherence = ["fpt", "face", "iris", "retina", "vbm", "geo"];
        int kinds = (set.Overlaps(knowledge) ? 1 : 0) + (set.Overlaps(possession) ? 1 : 0) + (set.Overlaps(inherence) ? 1 : 0);
        return kinds >= 2;
    }
}
