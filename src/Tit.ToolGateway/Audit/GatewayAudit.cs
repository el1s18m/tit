using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tit.ToolGateway.Audit;

/// <summary>
/// Append-only structured audit of what the gateway did on a client's behalf: every
/// tool call, every confirmation request, every human decision and every sign outcome.
/// This is the record the jury reads, not a chat transcript. Each line is one JSON object.
/// </summary>
public sealed partial class GatewayAudit
{
    public const string DefaultFileName = "gateway-audit.jsonl";
    private const int MemoryLimit = 2000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly LinkedList<JsonObject> _recent = new();
    private readonly TimeProvider _clock;

    public GatewayAudit(string? path, TimeProvider? clock = null)
    {
        Path = path;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>File the journal is appended to; <c>null</c> keeps it in memory only (tests).</summary>
    public string? Path { get; }

    /// <summary>Writes one event and returns its id, so callers can cite it to the user.</summary>
    public string Write(string action, long clientId, string? sessionId, object? details = null)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var record = new JsonObject
        {
            ["eventId"] = id,
            ["at"] = _clock.GetUtcNow().ToString("O"),
            ["action"] = action,
            ["clientId"] = clientId,
            ["sessionId"] = sessionId
        };

        if (details is not null)
        {
            var node = details as JsonNode ?? JsonSerializer.SerializeToNode(details, Json);
            record["details"] = Redact(node);
        }

        var line = record.ToJsonString(Json);

        lock (_gate)
        {
            _recent.AddLast(record);
            while (_recent.Count > MemoryLimit)
                _recent.RemoveFirst();

            if (Path is not null)
            {
                var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                File.AppendAllText(Path, line + Environment.NewLine, Encoding.UTF8);
            }
        }

        return id;
    }

    /// <summary>The newest events of one client, newest first. Never returns another client's records.</summary>
    public IReadOnlyList<JsonObject> Recent(long clientId, int limit = 100, string? actionPrefix = null)
    {
        lock (_gate)
        {
            return _recent
                .Reverse()
                .Where(r => r["clientId"]?.GetValue<long>() == clientId)
                .Where(r => actionPrefix is null
                            || (r["action"]?.GetValue<string>() ?? "").StartsWith(actionPrefix, StringComparison.Ordinal))
                .Take(Math.Clamp(limit, 1, 500))
                .Select(r => (JsonObject)r.DeepClone())
                .ToArray();
        }
    }

    /// <summary>Tokens and signatures never reach the journal, even if a caller passes them by mistake.</summary>
    private static JsonNode? Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToArray())
                {
                    if (SecretKey().IsMatch(property.Key))
                        obj[property.Key] = "[redacted]";
                    else
                        obj[property.Key] = Redact(property.Value?.DeepClone());
                }
                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                    array[i] = Redact(array[i]?.DeepClone());
                return array;
            case JsonValue value when value.TryGetValue<string>(out var text):
                return JsonValue.Create(Jwt().Replace(text, "[redacted-jwt]"));
            default:
                return node;
        }
    }

    [GeneratedRegex("(?i)^(access_?token|token|authorization|signature|password|secret)$")]
    private static partial Regex SecretKey();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")]
    private static partial Regex Jwt();
}
