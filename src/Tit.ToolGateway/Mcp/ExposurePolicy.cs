using Tit.ToolContracts;

namespace Tit.ToolGateway.Mcp;

/// <summary>
/// Which descriptors the model may see for a given session step. Keeps the active
/// set at most ten tools: a local model loses accuracy beyond that.
/// </summary>
public sealed class ExposurePolicy
{
    public const string Idle = "IDLE";
    public const string Toolloop = "TOOL_LOOP";
    public const string Prepare = "PREPARE";
    public const string Draft = "DRAFT";
    public const string AwaitConfirm = "AWAIT_CONFIRM";
    public const string AwaitReconcile = "AWAIT_RECONCILE";
    public const string Explain = "EXPLAIN";

    private static readonly HashSet<string> Core = new(StringComparer.Ordinal)
    {
        "documents.search",
        "documents.get",
        "counterparties.find",
        "accounts.get_balance",
        "finance.calculate",
        "reports.forecast",
        "drafts.create",
        "documents.save",
        // Read-only profile of the caller: the list of accounts is needed to pick a debit
        // account for a balance or a forecast when the user did not name one.
        "client.get"
    };

    private static readonly HashSet<string> PrepareSet = new(Core, StringComparer.Ordinal);

    private static readonly HashSet<string> DraftSet = new(StringComparer.Ordinal)
    {
        "documents.search",
        "documents.get",
        "counterparties.find",
        "accounts.get_balance",
        "drafts.create",
        "drafts.update",
        "drafts.cancel",
        "documents.save",
        "documents.set_favorite",
        "confirmations.request_payment"
    };

    private static readonly HashSet<string> AwaitConfirmOnly = new(StringComparer.Ordinal)
    {
        "confirmations.get_status"
    };

    private static readonly HashSet<string> AwaitReconcileOnly = new(StringComparer.Ordinal)
    {
        "confirmations.get_status",
        "documents.get"
    };

    /// <summary>Exposes the core set for normal steps, a draft set in DRAFT, and a narrow set in confirm states.</summary>
    public bool IsExposed(ToolDescriptor descriptor, string step)
    {
        var name = descriptor.Name;

        return step switch
        {
            Idle or Toolloop or Explain => Core.Contains(name),
            Prepare => PrepareSet.Contains(name),
            Draft => DraftSet.Contains(name),
            AwaitConfirm => AwaitConfirmOnly.Contains(name),
            AwaitReconcile => AwaitReconcileOnly.Contains(name),
            _ => false
        };
    }

    public static bool IsKnownStep(string step) => step is
        Idle or Toolloop or Prepare or Draft or AwaitConfirm or AwaitReconcile or Explain;
}
