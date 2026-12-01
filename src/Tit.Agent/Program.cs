using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Tit.Agent.Api;
using Tit.Agent.Llm;
using Tit.Agent.Sessions;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent;

public partial class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var configuration = builder.Configuration;

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = ClientTokenDefaults.Issuer,
                    ValidateAudience = true,
                    ValidAudience = ClientTokenDefaults.Audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                        configuration["ClientAuth:Key"] ?? ClientTokenDefaults.DefaultKey)),
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<SessionStore>();
        builder.Services.AddSingleton<ToolCatalogCache>();
        builder.Services.AddSingleton<Audit.AuditWriter>(_ => new Audit.AuditWriter(
            Path.Combine(AppContext.BaseDirectory, "audit", Audit.AuditWriter.FileName)));
        builder.Services.AddSingleton<IMcpToolClient, McpToolClient>();
        builder.Services.AddSingleton<ToolLoop>();

        builder.Services.AddHttpClient("gateway", http =>
            http.BaseAddress = new Uri(configuration["Gateway:BaseUrl"] ?? "http://localhost:5090"));

        if (bool.TryParse(configuration["Agent:Llm:Enabled"], out var llmEnabled) && llmEnabled)
            builder.Services.AddHttpClient<IChatModel, OpenAiChatModel>();
        else
            builder.Services.AddSingleton<IChatModel, RulePlanner>();

        var app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        app.MapSessionEndpoints();

        app.Run();
    }
}
