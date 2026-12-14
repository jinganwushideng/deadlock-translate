namespace DeadlockTranslate;

internal sealed class FirstSetupSession
{
    internal const string Header = "X-DLT-First-Setup";

    private readonly object gate = new();
    private string? activeId;
    private string? pendingTour;
    private long expiresAt;

    // The installer may close as soon as the operating system accepts the URL.
    // A short, single-use grant bridges that gap without retaining installer handles.
    internal bool TakeTour(string id)
    {
        lock (gate)
        {
            if (pendingTour != id) return false;
            pendingTour = null;
            return Environment.TickCount64 <= expiresAt;
        }
    }

    internal enum Admission { Started, AlreadyActive, Busy, Gone }

    internal static bool IsId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool HasPendingInstaller(string id) => WithPendingEvents(id);

    internal Admission Admit(string id)
    {
        lock (gate)
        {
            if (!WithPendingEvents(id)) return Admission.Gone;
            if (activeId == id) return Admission.AlreadyActive;
            if (activeId is { } current && WithPendingEvents(current)) return Admission.Busy;
            pendingTour = null;
            activeId = id;
            return Admission.Started;
        }
    }

    internal bool IsActive(string id)
    {
        lock (gate) return IsActiveLocked(id);
    }

    internal IResult WhileActive(string id, Func<IResult> action)
    {
        lock (gate) return IsActiveLocked(id) ? action() : Gone();
    }

    internal bool Signal(string id, bool completed)
    {
        lock (gate)
        {
            if (activeId != id) return false;
            var signaled = WithPendingEvents(id, completed);
            activeId = null;
            if (signaled && completed)
            {
                pendingTour = id;
                expiresAt = Environment.TickCount64 + 120_000;
            }
            return signaled;
        }
    }

    internal static IResult Gone() => Results.StatusCode(StatusCodes.Status410Gone);

    private bool IsActiveLocked(string id)
    {
        if (activeId != id) return false;
        if (WithPendingEvents(id)) return true;
        activeId = null;
        return false;
    }

    private static bool WithPendingEvents(string id, bool? complete = null)
    {
        if (!IsId(id)) return false;
        try
        {
            var prefix = $@"Local\DLT-FirstSetup-{id}";
            if (!EventWaitHandle.TryOpenExisting(prefix + "-completed", out var completed)) return false;
            using (completed)
            {
                if (!EventWaitHandle.TryOpenExisting(prefix + "-skipped", out var skipped)) return false;
                using (skipped)
                {
                    // The installer holds both manual-reset events for the lifetime of its step.
                    // Do not retain handles across requests, config writes, or the desktop launch.
                    if (WaitHandle.WaitAny([completed, skipped], 0) != WaitHandle.WaitTimeout) return false;
                    return complete switch
                    {
                        true => completed.Set(),
                        false => skipped.Set(),
                        null => true
                    };
                }
            }
        }
        catch (UnauthorizedAccessException) { return false; }
    }
}

internal sealed record FirstSetupControlRequest(string Id, InstanceScope Scope);
