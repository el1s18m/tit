using System.Collections.Concurrent;

namespace Tit.ToolGateway.Drafts;

/// <summary>Gateway-owned view of a draft. The model only ever sees a draft id, never the truth.</summary>
public sealed record DraftSnapshot(
    long DraftId,
    long ClientId,
    string SessionId,
    IReadOnlyDictionary<string, string?> Attributes,
    string State);

/// <summary>In-memory draft lifecycle for one gateway instance (v2 is single-instance).</summary>
public sealed class DraftStore
{
    private readonly ConcurrentDictionary<long, DraftSnapshot> _drafts = new();

    public void Put(DraftSnapshot draft) => _drafts[draft.DraftId] = draft;

    public DraftSnapshot? Get(long draftId) =>
        _drafts.TryGetValue(draftId, out var draft) ? draft : null;

    /// <summary>Returns only a draft owned by this client and session; another client sees nothing.</summary>
    public DraftSnapshot? GetOwned(long draftId, long clientId, string sessionId) =>
        _drafts.TryGetValue(draftId, out var draft)
        && draft.ClientId == clientId
        && string.Equals(draft.SessionId, sessionId, StringComparison.Ordinal)
            ? draft
            : null;

    public void Update(DraftSnapshot draft) => _drafts[draft.DraftId] = draft;

    public static string StateFromStatus(int statusId) => statusId switch
    {
        17000 => "DRAFT",
        17010 => "READY",
        17020 => "SIGNED",
        17030 => "REJECTED",
        17041 => "EXECUTED",
        _ => "DRAFT"
    };
}
