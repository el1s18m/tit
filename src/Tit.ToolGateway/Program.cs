using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;
using Tit.ToolGateway.Endpoints;
using Tit.ToolGateway.Mcp;
using Tit.ToolGateway.Policy;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway;

public partial class Program
{
    public const string HttpEndpoint = "/mcp";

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
                    ValidIssuer = "tit-bank-mock",
                    ValidateAudience = true,
                    ValidAudience = "tit",
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                        configuration["Auth:Key"] ?? "tit-bank-mock-development-key-change-in-production")),
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<DraftStore>();
        builder.Services.AddSingleton<ConfirmationService>();
        builder.Services.AddSingleton<IBankApiClient>(_ => new HttpBankApiClient(new HttpClient
        {
            BaseAddress = new Uri(configuration["Bank:BaseUrl"] ?? "http://localhost:5080")
        }));

        builder.Services.AddSingleton<ITool, ClientGetTool>();
        builder.Services.AddSingleton<ITool, CounterpartyFindTool>();
        builder.Services.AddSingleton<ITool, DocumentSearchTool>();
        builder.Services.AddSingleton<ITool, DocumentGetTool>();
        builder.Services.AddSingleton<ITool, AccountGetBalanceTool>();
        builder.Services.AddSingleton<ITool, FinanceCalculateTool>();
        builder.Services.AddSingleton<ITool, ReportsForecastTool>();
        builder.Services.AddSingleton<ITool, DraftCreateTool>();
        builder.Services.AddSingleton<ITool, DraftUpdateTool>();
        builder.Services.AddSingleton<ITool, DraftCancelTool>();
        builder.Services.AddSingleton<ITool, ConfirmRequestPaymentTool>();
        builder.Services.AddSingleton<ITool, ConfirmGetStatusTool>();
        builder.Services.AddSingleton<IToolRegistry>(sp => new ToolRegistry(sp.GetServices<ITool>()));
        builder.Services.AddSingleton<ToolCallValidator>();

        builder.Services
            .AddMcpServer()
            .WithHttpTransport(options => options.Stateless = true)
            .WithListToolsHandler(ListToolsAsync)
            .WithCallToolHandler(CallToolAsync);

        var app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        app.MapConfirmEndpoint();
        app.MapMcp(HttpEndpoint).RequireAuthorization();

        app.Run();
    }

    private static ValueTask<ListToolsResult> ListToolsAsync(
        RequestContext<ListToolsRequestParams> request, CancellationToken ct)
    {
        var registry = request.Services!.GetRequiredService<IToolRegistry>();
        var step = CurrentStep(request.Services!);

        var tools = registry.List(step).Select(ToProtocolTool).ToArray();
        return ValueTask.FromResult(new ListToolsResult { Tools = tools });
    }

    private static async ValueTask<CallToolResult> CallToolAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        var services = request.Services!;
        var registry = services.GetRequiredService<IToolRegistry>();
        var validator = services.GetRequiredService<ToolCallValidator>();
        var http = services.GetRequiredService<IHttpContextAccessor>();

        var user = request.User ?? new ClaimsPrincipal(new ClaimsIdentity());
        var step = CurrentStep(services);

        var envelope = await InvokeAsync(
            request.Params, user, step, registry, validator, http.HttpContext, ct);

        return new CallToolResult
        {
            IsError = !envelope.Ok,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(envelope, EnvelopeJson) }]
        };
    }

    private static readonly JsonSerializerOptions EnvelopeJson = new(JsonSerializerDefaults.Web);

    private static async Task<ToolResult> InvokeAsync(
        CallToolRequestParams parameters,
        ClaimsPrincipal user,
        string step,
        IToolRegistry registry,
        ToolCallValidator validator,
        HttpContext? http,
        CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));

        JsonElement args;
        if (parameters.Arguments is null)
        {
            args = JsonDocument.Parse("{}").RootElement.Clone();
        }
        else
        {
            args = JsonSerializer.SerializeToElement(parameters.Arguments);
        }

        long clientId;
        try
        {
            clientId = OwnershipGuard.ResolveClientId(user);
        }
        catch (UnauthorizedAccessException ex)
        {
            return ToolResult.FailResult("UNAUTHORIZED", ex.Message, false, meta);
        }

        var sessionId = http?.Request.Headers["X-Session-Id"].ToString();
        if (string.IsNullOrWhiteSpace(sessionId))
            sessionId = "default";

        var accessToken = http?.Request.Headers.Authorization.ToString()
            .Replace("Bearer ", "", StringComparison.Ordinal) ?? "";

        var ctx = new ToolContext(clientId, sessionId, user, accessToken);

        var validation = validator.Validate(parameters.Name, args, ctx, step);
        if (!validation.Allowed)
            return ToolResult.FailResult(validation.Error!.Code, validation.Error.Message, validation.Error.Retryable, meta);

        var tool = registry.Find(parameters.Name)!;
        try
        {
            return await tool.InvokeAsync(ctx, args, ct);
        }
        catch (Exception)
        {
            return ToolResult.FailResult("INTERNAL_ERROR",
                "Внутренняя ошибка инструмента. Повторите позже.", false, meta);
        }
    }

    private static string CurrentStep(IServiceProvider services)
    {
        var http = services.GetRequiredService<IHttpContextAccessor>();
        var step = http.HttpContext?.Request.Headers["X-Step"].ToString();
        return string.IsNullOrWhiteSpace(step) ? ExposurePolicy.Idle : step;
    }

    private static Tool ToProtocolTool(ToolDescriptor descriptor) => new()
    {
        Name = descriptor.Name,
        Description = descriptor.Description,
        InputSchema = JsonSerializer.SerializeToElement(descriptor.InputSchema),
        Annotations = new ModelContextProtocol.Protocol.ToolAnnotations
        {
            ReadOnlyHint = descriptor.Annotations.ReadOnly,
            DestructiveHint = descriptor.Annotations.Destructive,
            IdempotentHint = descriptor.Annotations.Idempotent,
            OpenWorldHint = descriptor.Annotations.OpenWorld
        },
        Meta = new JsonObject
        {
            ["x-policy"] = new JsonObject
            {
                ["sideEffect"] = descriptor.Policy.SideEffect.ToString().ToLowerInvariant(),
                ["maxRows"] = descriptor.Policy.MaxRows
            }
        }
    };
}
