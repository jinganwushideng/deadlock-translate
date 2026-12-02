namespace DeadlockTranslate;

// A declined or failed automatic request is not repeated for the same process.
internal sealed class GameElevationRequest
{
    private readonly object gate = new();
    private readonly HashSet<GameProcessIdentity> attempted = [];
    private bool pending;

    public bool TryBegin(GameProcessIdentity process, bool manual)
    {
        lock (gate)
        {
            if (pending || !manual && attempted.Contains(process)) return false;
            pending = true;
            return true;
        }
    }

    public void MarkRequested(GameProcessIdentity process)
    {
        lock (gate) attempted.Add(process);
    }

    public void Complete()
    {
        lock (gate) pending = false;
    }
}
