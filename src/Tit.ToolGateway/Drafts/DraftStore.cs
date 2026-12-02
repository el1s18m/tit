using System.Collections.Concurrent;

namespace Tit.ToolGateway.Drafts;

/// <summary>Gateway-owned view of a draft. The model only ever sees a draft id, never the truth.</summary>
public sealed record DraftSnapshot(
    long DraftId,
    long ClientId,
    string SessionId,
    IReadOnlyDictionary<string, string?> Attributes,
    string State);

/// <summary>
/// In-memory draft lifecycle for one gateway instance (v2 is single-instance).
/// Drafts are keyed by (client_id, session_id, draft_id): an id from another session
/// resolves to nothing, so a model cannot reach across sessions even by guessing.
/// </summary>
public sealed class DraftStore
{
    private readonly record struct Key(long ClientId, string SessionId, long DraftId);

    private readonly ConcurrentDictionary<Key, DraftSnapshot> _drafts = new();

    public void Put(DraftSnapshot draft) => _drafts[KeyOf(draft)] = draft;

    /// <summary>Returns only a draft owned by this client and session; another session sees nothing.</summary>
    public DraftSnapshot? GetOwned(long draftId, long clientId, string sessionId) =>
        _drafts.TryGetValue(new Key(clientId, sessionId, draftId), out var draft) ? draft : null;

    public void Update(DraftSnapshot draft) => _drafts[KeyOf(draft)] = draft;

    private static Key KeyOf(DraftSnapshot draft) =>
        new(draft.ClientId, draft.SessionId, draft.DraftId);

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
