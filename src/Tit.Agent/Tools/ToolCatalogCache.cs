using Tit.ToolContracts;

namespace Tit.Agent.Tools;

/// <summary>Short-lived per-step catalog cache. The gateway stays authoritative.</summary>
public sealed class ToolCatalogCache(TimeProvider clock)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, (IReadOnlyList<ToolDescriptor> Tools, DateTimeOffset ExpiresAt)> _entries =
        new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public async Task<IReadOnlyList<ToolDescriptor>> GetOrAddAsync(
        string step, Func<Task<IReadOnlyList<ToolDescriptor>>> factory, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(step, out var cached) && clock.GetUtcNow() < cached.ExpiresAt)
                return cached.Tools;
        }

        var tools = await factory();

        lock (_gate)
        {
            _entries[step] = (tools, clock.GetUtcNow().Add(Ttl));
        }

        return tools;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
