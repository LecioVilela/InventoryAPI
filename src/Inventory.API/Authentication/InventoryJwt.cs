using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Inventory.API.Authentication;

public sealed class InventoryJwt(string issuer, string audience, SymmetricSecurityKey signingKey)
{
    internal const string SubjectClaim = JwtRegisteredClaimNames.Sub;
    private const string Algorithm = SecurityAlgorithms.HmacSha256;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public static InventoryJwt Load(IConfiguration configuration)
    {
        var issuer = configuration["Jwt:Issuer"];
        var audience = configuration["Jwt:Audience"];
        byte[] key;
        try
        {
            key = Convert.FromBase64String(configuration["Jwt:SigningKey"] ?? string.Empty);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("Jwt:SigningKey must be Base64.");
        }

        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience) || key.Length < 32)
        {
            throw new InvalidOperationException("Configure Jwt:Issuer, Jwt:Audience and a Base64 Jwt:SigningKey containing at least 32 bytes.");
        }

        return new InventoryJwt(issuer, audience, new SymmetricSecurityKey(key));
    }

    public string Issue(Guid userId)
    {
        var now = DateTimeOffset.UtcNow;
        var token = new JwtSecurityToken(issuer, audience,
            [
                new Claim(SubjectClaim, userId.ToString("D")),
                new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                    ClaimValueTypes.Integer64)
            ],
            notBefore: now.UtcDateTime, expires: now.Add(Lifetime).UtcDateTime,
            signingCredentials: new SigningCredentials(signingKey, Algorithm));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public void ConfigureBearer(JwtBearerOptions options)
    {
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = signingKey,
            ValidateIssuer = true,
            ValidateAudience = true,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidAlgorithms = [Algorithm],
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                if (!Guid.TryParseExact(context.Principal?.FindFirstValue(SubjectClaim), "D", out var id)
                    || id == Guid.Empty)
                {
                    context.Fail("Invalid subject.");
                }
                return Task.CompletedTask;
            }
        };
    }
}
