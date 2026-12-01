using System.Security.Claims;
using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Mcp;

namespace Tit.ToolGateway.Policy;

public sealed record ValidationResult(bool Allowed, ToolError? Error)
{
    public static ValidationResult Allow() => new(true, null);

    public static ValidationResult Deny(string code, string message) =>
        new(false, new ToolError(code, message, false));
}

/// <summary>
/// L2 gate: the tool must exist, be exposed for the session's step, carry no
/// identity arguments, and pass its JSON schema. Identity is injected from the JWT.
/// </summary>
public sealed class ToolCallValidator(IToolRegistry registry)
{
    private static readonly HashSet<string> IdentityArguments = new(StringComparer.OrdinalIgnoreCase)
    {
        "clientId", "client_id", "customerCreatorId", "customer_creator_id",
        "sessionId", "session_id", "sub"
    };

    public ValidationResult Validate(string toolName, JsonElement args, ToolContext ctx, string step)
    {
        var tool = registry.Find(toolName);
        if (tool is null)
            return ValidationResult.Deny("TOOL_NOT_ALLOWED", $"Инструмент '{toolName}' отсутствует в каталоге.");

        var exposed = registry.List(step).Any(d => string.Equals(d.Name, toolName, StringComparison.Ordinal));
        if (!exposed)
            return ValidationResult.Deny("TOOL_NOT_ALLOWED",
                $"Инструмент '{toolName}' недоступен на шаге {step}.");

        if (args.ValueKind != JsonValueKind.Object)
            return ValidationResult.Deny("INVALID_ARGUMENTS", "Аргументы должны быть JSON-объектом.");

        foreach (var property in args.EnumerateObject())
        {
            if (IdentityArguments.Contains(property.Name))
                return ValidationResult.Deny("FORBIDDEN_ARGUMENT",
                    $"Аргумент '{property.Name}' запрещён: идентичность берётся из токена.");
        }

        var errors = JsonSchemaValidator.Validate(tool.Descriptor.InputSchema, args);
        if (errors.Count > 0)
            return ValidationResult.Deny("INVALID_ARGUMENTS", string.Join("; ", errors));

        return ValidationResult.Allow();
    }
}

/// <summary>Resolves the acting client strictly from validated claims, never from tool arguments.</summary>
public static class OwnershipGuard
{
    public static long ResolveClientId(ClaimsPrincipal user)
    {
        var raw = user.FindFirst("client_id")?.Value ?? user.FindFirst("sub")?.Value;

        if (long.TryParse(raw, out var clientId) && clientId > 0)
            return clientId;

        throw new UnauthorizedAccessException("В токене нет валидного client_id/sub.");
    }
}
