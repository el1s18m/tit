namespace Tit.Agent.Explain;

public enum TraceAction
{
    ToolCallProposed,
    ToolCallAllowed,
    ToolCallDenied,
    ConfirmationIssued,
    Signed
}

public sealed record TraceEvent(TraceAction Action, string Tool, string? Detail, DateTimeOffset At);

public sealed record Trace(IReadOnlyList<TraceEvent> Events, IReadOnlyList<string> Errors)
{
    public static Trace Empty => new([], []);
}

/// <summary>Single place that turns loop events into an explainable trace.</summary>
public sealed class TraceRecorder
{
    private readonly List<TraceEvent> _events = [];
    private readonly List<string> _errors = [];
    private readonly object _gate = new();

    public void Record(TraceAction action, string tool, string? detail = null)
    {
        lock (_gate)
        {
            _events.Add(new TraceEvent(action, tool, detail, DateTimeOffset.UtcNow));
            if (action == TraceAction.ToolCallDenied)
                _errors.Add($"{tool}: {detail ?? "отказано"}");
        }
    }

    public Trace Snapshot()
    {
        lock (_gate)
        {
            return new Trace([.. _events], [.. _errors]);
        }
    }

    public static string Label(TraceAction action) => action switch
    {
        TraceAction.ToolCallProposed => "TOOL_CALL_PROPOSED",
        TraceAction.ToolCallAllowed => "TOOL_CALL_ALLOWED",
        TraceAction.ToolCallDenied => "TOOL_CALL_DENIED",
        TraceAction.ConfirmationIssued => "CONFIRMATION_ISSUED",
        TraceAction.Signed => "SIGNED",
        _ => action.ToString()
    };
}
