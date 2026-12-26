using System.Collections.Concurrent;

namespace DeadlockTranslate;

// Shared by the game exchange, the disconnect timer and diagnostics readers.
// The exchange is serialized; readers must not take its lock or delay the game.
internal sealed class BridgeClientState
{
    internal ConcurrentDictionary<string, int> Traffic { get; } = new();
    internal EvidenceSnapshot? GameEvidence;
    internal BuildTextEvidence? BuildTextEvidence;
    internal string? Version;
    internal string? BuildId;
    internal const int LocalChatRevision=1;
    internal int PeerChatRevision=-1;
    internal int PreviewReady;
    internal int BackgroundReady;

    private int connected;
    internal bool MarkConnected() => Interlocked.Exchange(ref connected, 1) == 0;
    internal bool MarkDisconnected() => Interlocked.Exchange(ref connected, 0) == 1;
}
