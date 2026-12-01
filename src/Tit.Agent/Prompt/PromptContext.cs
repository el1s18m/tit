using Tit.ToolContracts;

namespace Tit.Agent.Prompt;

/// <summary>Everything the prompt may know: session state and the active tool set.</summary>
public sealed record PromptContext(
    long ClientId,
    string Step,
    string State,
    IReadOnlyDictionary<string, string?> Slots,
    IReadOnlyList<ToolDescriptor> Tools,
    int MaxSteps = 8);
