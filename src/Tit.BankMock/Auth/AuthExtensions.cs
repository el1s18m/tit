using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Tit.BankMock.Auth;

public static class AuthExtensions
{
    public static IServiceCollection AddMockAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<TokenService>();
        services.AddAuthorization();

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = TokenService.Issuer,
                    ValidateAudience = true,
                    ValidAudience = TokenService.Audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = TokenService.Key(configuration),
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
            });

        return services;
    }
}
