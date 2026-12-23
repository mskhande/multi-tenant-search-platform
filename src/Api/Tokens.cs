using System.Globalization;
using System.Security.Claims;
using System.Text;
using Core;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Api;

/// <summary>
/// Login tokens carry identity only: tenantId + globalUserId (ADR-003). Never activities, grants or
/// roles: those are read fresh for every request.
/// </summary>
public sealed class Tokens
{
    public const string TenantIdClaim = "tenantId";
    public const string GlobalUserIdClaim = "globalUserId";

    private const string Issuer = "multi-tenant-search";
    private const int MinKeyBytes = 32;            // HMAC-SHA256
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly SymmetricSecurityKey _key;

    public Tokens(string signingKey)
    {
        var bytes = Encoding.UTF8.GetBytes(signingKey);
        if (bytes.Length < MinKeyBytes)
            throw new InvalidOperationException($"API_JWT_KEY must have at least {MinKeyBytes} characters.");
        _key = new SymmetricSecurityKey(bytes);
    }

    public string Create(long globalUserId) => Create(UserKey.TenantIdOf(globalUserId), globalUserId, DateTime.UtcNow + Lifetime);

    internal string Create(int tenantId, long globalUserId, DateTime expires) =>
        new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Issuer,
            Expires = expires,
            Claims = new Dictionary<string, object> { [TenantIdClaim] = tenantId, [GlobalUserIdClaim] = globalUserId },
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });

    public void Configure(JwtBearerOptions options)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudience = Issuer,
            IssuerSigningKey = _key,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                if (UserIdOf(context.Principal!) is null)
                    context.Fail("tenantId and globalUserId are missing or do not belong together.");
                return Task.CompletedTask;
            }
        };
    }

    /// <summary>Null unless both claims are there and the tenant matches the user ID (ADR-001).</summary>
    public static long? UserIdOf(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirstValue(GlobalUserIdClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var globalUserId) &&
        int.TryParse(user.FindFirstValue(TenantIdClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var tenantId) &&
        tenantId > 0 && globalUserId / UserKey.Multiplier == tenantId
            ? globalUserId
            : null;
}
