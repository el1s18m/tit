using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Tit.ToolGateway.Auth;

/// <summary>
/// Mints the bank JWT the gateway uses on every call to the bank. The token never
/// leaves the gateway: the browser and the agent only ever hold client tokens.
/// </summary>
public sealed class BankTokenService(IConfiguration configuration, TimeProvider clock)
{
    public const string Issuer = "tit-bank-mock";
    public const string Audience = "tit";
    public const string DefaultKey = "tit-bank-mock-development-key-change-in-production";
    public const long DefaultPostId = 1100000025;
    public const string DefaultCertSerial = "4A1B2C3D4E5F6789";
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(1);
    private static readonly TimeSpan RefreshBefore = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<long, (string Token, DateTimeOffset ExpiresAt)> _cache = new();

    public string TokenFor(long clientId)
    {
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(clientId, out var cached) && now < cached.ExpiresAt - RefreshBefore)
            return cached.Token;

        var token = Create(clientId, now.Add(Ttl));
        _cache[clientId] = (token, now.Add(Ttl));
        return token;
    }

    private string Create(long clientId, DateTimeOffset expires)
    {
        var claims = new[]
        {
            new Claim("sub", clientId.ToString()),
            new Claim("client_id", clientId.ToString()),
            new Claim("post_id", DefaultPostId.ToString()),
            new Claim("cert_serial", DefaultCertSerial)
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(Key(configuration), SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static SymmetricSecurityKey Key(IConfiguration configuration) =>
        new(Encoding.UTF8.GetBytes(configuration["Auth:Key"] ?? DefaultKey));
}
