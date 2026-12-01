using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Tit.ToolContracts;

namespace Tit.ToolGateway.Auth;

/// <summary>
/// Issues the client JWT the browser sends to gateway and agent. Deliberately a
/// different type and key from <see cref="BankTokenService"/>: the two tokens cannot
/// be swapped by a wiring mistake.
/// </summary>
public sealed class ClientTokenService(IConfiguration configuration)
{
    public const string Issuer = ClientTokenDefaults.Issuer;
    public const string Audience = ClientTokenDefaults.Audience;
    public const string DefaultKey = ClientTokenDefaults.DefaultKey;
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(8);

    public string Create(
        long clientId,
        long postId = 1100000025,
        string certificateSerial = "4A1B2C3D4E5F6789",
        DateTimeOffset? now = null)
    {
        var issued = now ?? DateTimeOffset.UtcNow;

        var claims = new[]
        {
            new Claim("sub", clientId.ToString()),
            new Claim("client_id", clientId.ToString()),
            new Claim("post_id", postId.ToString()),
            new Claim("cert_serial", certificateSerial),
            new Claim("scope", "cabinet chat confirm")
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            notBefore: issued.UtcDateTime,
            expires: issued.Add(Ttl).UtcDateTime,
            signingCredentials: new SigningCredentials(Key(configuration), SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static SymmetricSecurityKey Key(IConfiguration configuration) =>
        new(Encoding.UTF8.GetBytes(configuration["ClientAuth:Key"] ?? DefaultKey));
}
