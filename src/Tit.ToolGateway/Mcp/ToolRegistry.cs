using Tit.ToolContracts;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Mcp;

public interface IToolRegistry
{
    IReadOnlyList<ToolDescriptor> List(string step);

    ITool? Find(string name);
}

/// <summary>
/// The single catalog of atomic tools. Forbidden names are rejected at construction,
/// so an irreversible operation cannot be exposed even by a wiring mistake.
/// </summary>
public sealed class ToolRegistry : IToolRegistry
{
    private static readonly string[] ForbiddenNames = ["sign", "transfer", "approve"];

    private readonly Dictionary<string, ITool> _tools;
    private readonly ExposurePolicy _exposure;

    public ToolRegistry(IEnumerable<ITool> tools, ExposurePolicy? exposure = null)
    {
        _exposure = exposure ?? new ExposurePolicy();
        _tools = new Dictionary<string, ITool>(StringComparer.Ordinal);

        foreach (var tool in tools)
        {
            var name = tool.Descriptor.Name;
            if (IsForbiddenName(name))
                throw new InvalidOperationException($"Irreversible tool '{name}' cannot be registered in the catalog.");

            if (!_tools.TryAdd(name, tool))
                throw new InvalidOperationException($"Duplicate tool '{name}'.");
        }
    }

    public static bool IsForbiddenName(string name)
    {
        var lowered = name.ToLowerInvariant();
        return ForbiddenNames.Any(forbidden =>
            lowered.Equals(forbidden, StringComparison.Ordinal) ||
            lowered.EndsWith("." + forbidden, StringComparison.Ordinal) ||
            lowered.StartsWith(forbidden + ".", StringComparison.Ordinal));
    }

    public ITool? Find(string name) =>
        _tools.TryGetValue(name, out var tool) ? tool : null;

    public IReadOnlyList<ToolDescriptor> List(string step) =>
        _tools.Values
            .Select(t => t.Descriptor)
            .Where(d => _exposure.IsExposed(d, step))
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToArray();
}
