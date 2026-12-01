using Tit.Agent.Explain;

namespace Tit.Agent.Tests;

public sealed class ExplainTests
{
    [Fact]
    public void Explain_has_facts_and_gaps()
    {
        var trace = new Trace(
        [
            new TraceEvent(TraceAction.ToolCallAllowed, "accounts.get_balance", "Остаток 24950.00 BYN", DateTimeOffset.UtcNow),
            new TraceEvent(TraceAction.ToolCallAllowed, "finance.calculate", "24950.00-3400.00=21550.00", DateTimeOffset.UtcNow)
        ],
        ["BANK_ERROR: банк вернул 500 по documents.search"]);

        var explanation = ExplanationBuilder.Build(trace);

        Assert.NotEmpty(explanation.Facts);
        Assert.NotEmpty(explanation.Gaps);
        Assert.NotNull(explanation.Math);
    }

    [Fact]
    public void Explain_marks_denied_tool_as_gap()
    {
        var trace = new Trace(
            [new TraceEvent(TraceAction.ToolCallDenied, "sign", "TOOL_NOT_ALLOWED", DateTimeOffset.UtcNow)],
            []);

        var explanation = ExplanationBuilder.Build(trace);

        Assert.NotEmpty(explanation.Facts);
        Assert.Contains(explanation.Gaps, g => g.Contains("sign"));
    }
}
