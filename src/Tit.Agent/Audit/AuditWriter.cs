using System.Text;
using System.Text.Json;

namespace Tit.Agent.Audit;

/// <summary>Append-only JSONL audit. Every proposed call is recorded, allowed or denied.</summary>
public sealed class AuditWriter(string path)
{
    public const string FileName = "agent-audit.jsonl";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();

    public string Path { get; } = path;

    public void Write(string action, string sessionId, long clientId, string? tool = null, string? detail = null,
        object? data = null)
    {
        var record = new
        {
            at = DateTimeOffset.UtcNow,
            action,
            sessionId,
            clientId,
            tool,
            detail = detail is null ? null : Guard.OutputGuard.Sanitize(detail),
            data
        };

        var line = JsonSerializer.Serialize(record, Json);

        lock (_gate)
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.AppendAllText(Path, line + Environment.NewLine, Encoding.UTF8);
        }
    }
}
