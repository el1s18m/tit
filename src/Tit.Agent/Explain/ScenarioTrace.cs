namespace Tit.Agent.Explain;

/// <summary>Why the agent asked instead of acting.</summary>
public sealed record Clarification(string Question, IReadOnlyList<string> Missing, string Reason);

/// <summary>
/// One recorded step: a tool call with its interpreted result, a clarifying question,
/// a confirmation status, or a failure. Facts, assumptions and gaps are attached at
/// record time, from the actual result — never reconstructed later.
/// </summary>
/// <param name="Kind">tool | clarification | confirmation | failure | refused</param>
/// <param name="Status">ok | empty | error | clarification | confirmation | refused</param>
public sealed record TraceStep(
    string Kind,
    string? Tool,
    string Action,
    string Result,
    string Status,
    string? RequestId,
    IReadOnlyList<ExplanationFact> Facts,
    IReadOnlyList<string> Calculations,
    IReadOnlyList<ExplanationAssumption> Assumptions,
    IReadOnlyList<ExplanationGap> Gaps,
    ExplanationConfirmation? Confirmation = null)
{
    public string? CustomerResult { get; init; }

    public string? Source => Tool is null
        ? null
        : RequestId is null ? $"API: {Tool}" : $"API: {Tool}, запрос {Short(RequestId)}";

    private static string Short(string id) => id.Length > 8 ? id[..8] : id;
}

/// <summary>Everything that happened in reply to one user message.</summary>
public sealed class TurnTrace
{
    public required string UserText { get; init; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>True when this message continues the previous scenario (answer to a question, pending confirmation).</summary>
    public bool ContinuesPrevious { get; init; }

    /// <summary>The message was itself a "почему?" — it is answered, not explained.</summary>
    public bool IsExplain { get; init; }

    public List<TraceStep> Steps { get; } = [];
    public string? FinalAnswer { get; set; }
    public Clarification? Clarification { get; set; }
}
