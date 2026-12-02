using Tit.ToolContracts;

namespace Tit.ToolGateway.Bank;

/// <summary>
/// Collects the bank calls that failed and were retried while one tool call runs.
/// <see cref="Tools.ToolBase"/> opens a scope per call and copies the log into the result's meta,
/// so the agent can explain "the bank answered 500, the request was repeated and succeeded".
/// </summary>
public static class BankRetryLog
{
    private static readonly AsyncLocal<List<BankRetry>?> Current = new();

    public static Scope Begin()
    {
        var previous = Current.Value;
        Current.Value = [];
        return new Scope(previous);
    }

    public static void Record(BankRetry retry) => Current.Value?.Add(retry);

    public sealed class Scope(List<BankRetry>? previous) : IDisposable
    {
        public IReadOnlyList<BankRetry> Retries => Current.Value?.ToArray() ?? [];

        public void Dispose() => Current.Value = previous;
    }
}
