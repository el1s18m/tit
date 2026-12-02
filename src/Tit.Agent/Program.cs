using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Tit.Agent.Api;
using Tit.Agent.Llm;
using Tit.Agent.Knowledge;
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
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        {
            var origins = configuration.GetSection("Cors:Origins").Get<string[]>()
                          ?? ["http://localhost:5173", "http://localhost:4173"];
            policy.SetIsOriginAllowed(origin =>
                    origins.Contains(origin, StringComparer.OrdinalIgnoreCase)
                    || IsLocalNetworkOrigin(origin))
                  .AllowAnyHeader().AllowAnyMethod();
        }));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<SessionStore>();
        builder.Services.AddSingleton<ToolCatalogCache>();
        builder.Services.AddSingleton<Audit.AuditWriter>(_ => new Audit.AuditWriter(
            Path.Combine(AppContext.BaseDirectory, "audit", Audit.AuditWriter.FileName)));
        builder.Services.AddSingleton<IMcpToolClient, McpToolClient>();
        builder.Services.AddSingleton<ToolLoop>();
        builder.Services.AddSingleton(_ => new KnowledgeBase(Path.Combine(AppContext.BaseDirectory, "Knowledge", "Corpus")));

        builder.Services.AddHttpClient("gateway", http =>
            http.BaseAddress = new Uri(configuration["Gateway:BaseUrl"] ?? "http://localhost:5021"));

        if (bool.TryParse(configuration["Agent:Llm:Enabled"], out var llmEnabled) && llmEnabled)
            builder.Services.AddHttpClient<IChatModel, OpenAiChatModel>();
        else
            builder.Services.AddSingleton<IChatModel, RulePlanner>();

        var app = builder.Build();

        app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        app.MapSessionEndpoints();
        app.MapPost("/api/agent/v1/knowledge", async (KnowledgeQuestion input, KnowledgeBase kb,
            IChatModel model, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Question) || input.Question.Length > 500 ||
                input.Device is not ("desktop" or "mobile"))
                return Results.BadRequest(new { error = "Введите вопрос до 500 символов и укажите устройство." });
            if (Tit.Agent.Guard.InjectionGuard.Detect(input.Question) is not null)
                return Results.Ok(new KnowledgeReply(Tit.Agent.Guard.InjectionGuard.Refusal.TrimEnd(':', ' ') + ".", [], "refused", []));

            var reply = await kb.Answer(input.Question, input.Device == "mobile",
                model is RulePlanner ? null : model, ct);
            // Customers get the answer itself: the passages' repository links stay on the server.
            return Results.Ok(reply with
            {
                Text = Tit.Agent.Guard.ReplyLayout.Normalize(Tit.Agent.Guard.OutputGuard.Sanitize(reply.Text)),
                Sources = []
            });
        }).RequireAuthorization();

        app.Run();
    }

    /// <summary>
    /// Разрешает CORS для UI, открытого по LAN-адресу: IP-хост, localhost или *.local.
    /// Нужно, чтобы кабинет работал из локальной сети, а не только на самой машине.
    /// </summary>
    private static bool IsLocalNetworkOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        return uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
               || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }
}
