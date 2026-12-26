namespace DeadlockTranslate;

// Build the same immutable indexes used by translation, once per process. Neither
// probing /health nor opening an ordinary profile should block on the first match.
internal static class ChatWarmup
{
    private static readonly Lazy<Task> Work = new(() => Task.Run(Initialize));

    internal static void Start(ConfigStore store)
    {
        if (store.ApiOnly) _ = Work.Value;
    }

    private static void Initialize()
    {
        // No config reads, network, user data or prompt cache entries.
        _ = TacticalIntent.Apply("先别上，等我", [], [], _ => false, _ => false);
        _ = MessageLexicon.Count;
        _ = MessageLexicon.Enrich("wait for me", [], false, false, _ => false, _ => false);
    }

    internal static object? Status(ConfigStore store)
    {
        if (!store.ApiOnly) return null;
        if (!Work.IsValueCreated || !Work.Value.IsCompleted) return new { state = "loading" };
        if (Work.Value.IsFaulted)
        {
            _ = Work.Value.Exception; // Never include exception text in public diagnostics.
            return new { state = "unavailable" };
        }
        return new
        {
            state = MessageLexicon.State,
            entries = MessageLexicon.Count,
            keys = MessageLexicon.Keys,
            shared = MessageLexicon.Shared,
            edition = MessageLexicon.Edition
        };
    }
}
