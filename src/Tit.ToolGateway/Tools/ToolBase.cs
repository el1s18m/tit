using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Policy;

namespace Tit.ToolGateway.Tools;

/// <summary>Common envelope, schema gate and bank-error mapping for every tool.</summary>
public abstract class ToolBase : ITool
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public abstract ToolDescriptor Descriptor { get; }

    protected abstract Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct);

    public async Task<ToolResult> InvokeAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));

        var errors = JsonSchemaValidator.Validate(Descriptor.InputSchema, args);
        if (errors.Count > 0)
            return ToolResult.FailResult("INVALID_ARGUMENTS", string.Join("; ", errors), false, meta);

        using var retries = BankRetryLog.Begin();
        ToolResult result;
        try
        {
            result = await ExecuteAsync(ctx, args, ct);
        }
        catch (BankApiException ex)
        {
            result = MapBankError(ex, meta);
        }

        // Retried bank calls travel with the result: the agent explains them, the audit records them.
        return retries.Retries.Count == 0
            ? result
            : result with { Meta = result.Meta with { Retries = retries.Retries } };
    }

    protected static JsonNode? ToNode(object? value) =>
        value is null ? null : JsonSerializer.SerializeToNode(value, JsonOptions);

    protected static ToolResult Ok(object? data, ToolMeta meta) =>
        ToolResult.OkResult(ToNode(data), meta);

    protected static ToolResult Fail(string code, string message, bool retryable, ToolMeta meta) =>
        ToolResult.FailResult(code, message, retryable, meta);

    private static ToolResult MapBankError(BankApiException ex, ToolMeta meta)
    {
        var code = ex.Status switch
        {
            401 => "BANK_UNAUTHORIZED",
            403 => "FORBIDDEN",
            404 => "NOT_FOUND",
            409 => "CONFLICT",
            422 => "REJECTED",
            408 or 504 => "TIMEOUT",
            >= 500 => "BANK_ERROR",
            _ => "BANK_ERROR"
        };

        var retryable = ex.Status is 408 or 429 or 504 or >= 500;
        return ToolResult.FailResult(code, ex.Message, retryable, meta);
    }
}

/// <summary>Parses a JSON schema literal once per tool.</summary>
public static class Schemas
{
    public static JsonNode Parse(string json) => JsonNode.Parse(json)!;
}
