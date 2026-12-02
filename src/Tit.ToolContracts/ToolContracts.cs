using System.Security.Claims;
using System.Text.Json.Nodes;

namespace Tit.ToolContracts;

/// <summary>Class of side effect a tool can have. There is deliberately no Execute/Sign class.</summary>
public enum SideEffect
{
    Read,
    Proposal,
    Pure
}

public sealed record ToolAnnotations(bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld);

public sealed record ToolPolicy(SideEffect SideEffect, string[] Requires, int? MaxRows);

public sealed record ToolDescriptor(
    string Name,
    string Description,
    JsonNode InputSchema,
    ToolAnnotations Annotations,
    ToolPolicy Policy);

/// <summary>Identity and credentials of the caller, resolved by the gateway from a validated JWT.</summary>
public sealed record ToolContext(long ClientId, string SessionId, ClaimsPrincipal User, string AccessToken);

/// <summary>One failed attempt of a bank call that the gateway retried automatically (idempotent reads only).</summary>
public sealed record BankRetry(int Attempt, string Operation, string Reason, int? Status, string? BankRequestId);

/// <param name="Retries">Failed attempts before the final answer of the bank, if any — so the explanation can say so.</param>
public sealed record ToolMeta(string RequestId, bool Truncated, string CatalogVersion, IReadOnlyList<BankRetry>? Retries = null)
{
    public const string DefaultCatalogVersion = "1.0";

    public static ToolMeta Create(string requestId, bool truncated = false, string catalogVersion = DefaultCatalogVersion) =>
        new(requestId, truncated, catalogVersion);
}

public sealed record ToolError(string Code, string Message, bool Retryable);

/// <summary>Compact envelope returned to the model for every tool call.</summary>
public sealed record ToolResult(bool Ok, JsonNode? Data, ToolMeta Meta, ToolError? Error)
{
    public static ToolResult OkResult(JsonNode? data, ToolMeta meta) => new(true, data, meta, null);

    public static ToolResult FailResult(string code, string message, bool retryable, ToolMeta meta) =>
        new(false, null, meta, new ToolError(code, message, retryable));
}

public static class ToolResultFactory
{
    public static ToolResult Ok(JsonNode? data, ToolMeta meta) => ToolResult.OkResult(data, meta);

    public static ToolResult Fail(string code, string message, bool retryable, ToolMeta meta) =>
        ToolResult.FailResult(code, message, retryable, meta);
}
