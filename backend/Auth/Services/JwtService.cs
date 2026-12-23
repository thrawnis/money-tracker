using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using MoneyTracker.Models;

namespace MoneyTracker.Auth.Services;

public class JwtService(IConfiguration config)
{
    private readonly string _key       = config["Jwt:Key"]      ?? throw new InvalidOperationException("Jwt:Key not configured");
    private readonly string _issuer    = config["Jwt:Issuer"]   ?? "MoneyTracker";
    private readonly string _audience  = config["Jwt:Audience"] ?? "MoneyTracker";
    private readonly int    _expiryMin = int.Parse(config["Jwt:AccessTokenExpiryMinutes"] ?? "15");
    /// <summary>How long a sign-in lasts without "Remember me", from the last visit (Auth:SessionDays, 1–30, default 1).</summary>
    public int SessionDays { get; } = Math.Clamp(int.TryParse(config["Auth:SessionDays"], out var s) ? s : 1, 1, 30);
    /// <summary>How long "Remember me" keeps a browser signed in, from the last visit (Auth:RememberMeDays, default 60; always longer than SessionDays).</summary>
    public int RememberMeDays => Math.Clamp(int.TryParse(config["Auth:RememberMeDays"], out var r) ? r : 60, SessionDays + 1, 400);

    public (string token, DateTime expiry) GenerateAccessToken(ApplicationUser user, string role)
    {
        var expiry = DateTime.UtcNow.AddMinutes(_expiryMin);

        // "tz" carries the user's IANA timezone id. RequireTimeZoneFilter reads
        // it to gate every authenticated request without a DB round trip, and
        // the client reads it to decide whether to show the mandatory picker.
        // Absent for accounts predating the timezone requirement.
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub,   user.Id),
            new(JwtRegisteredClaimNames.Email, user.Email!),
            new(JwtRegisteredClaimNames.Jti,   Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role),
        };
        if (!string.IsNullOrWhiteSpace(user.TimeZoneId))
            claims.Add(new Claim(MoneyTracker.Auth.RequireTimeZoneFilter.TimeZoneClaim, user.TimeZoneId));

        var key   = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer:    _issuer,
            audience:  _audience,
            claims:    claims,
            expires:   expiry,
            signingCredentials: creds
        );

        return (new JwtSecurityTokenHandler().WriteToken(token), expiry);
    }

    public (string token, DateTime expiry) GenerateRefreshToken(DateTime? expiry = null)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        return (token, expiry ?? DateTime.UtcNow.AddDays(SessionDays));
    }

    public ClaimsPrincipal? ValidateAccessToken(string token)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_key));

        var parameters = new TokenValidationParameters
        {
            ValidateIssuer           = true,
            ValidIssuer              = _issuer,
            ValidateAudience         = true,
            ValidAudience            = _audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey         = key,
            ValidateLifetime         = false, // allow expired tokens for refresh
        };

        try
        {
            return new JwtSecurityTokenHandler()
                .ValidateToken(token, parameters, out _);
        }
        catch
        {
            return null;
        }
    }
}
