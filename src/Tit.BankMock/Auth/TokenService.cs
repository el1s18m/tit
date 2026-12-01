using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Tit.BankMock.Auth;

public sealed class TokenService(IConfiguration configuration)
{
    public const string Issuer = "tit-bank-mock";
    public const string Audience = "tit";

    public string Create(long clientId, long postId, string certificateSerial = "4A1B2C3D4E5F6789")
    {
        var claims = new[]
        {
            new Claim("sub", clientId.ToString()),
            new Claim("client_id", clientId.ToString()),
            new Claim("post_id", postId.ToString()),
            new Claim("cert_serial", certificateSerial)
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(Key(configuration), SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static SymmetricSecurityKey Key(IConfiguration configuration)
    {
        var secret = configuration["Auth:Key"]
                     ?? "tit-bank-mock-development-key-change-in-production";
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }
}
