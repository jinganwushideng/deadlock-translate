using System.Diagnostics;
using System.Text.Json.Serialization;

namespace DeadlockTranslate;

public readonly record struct GameProcessIdentity(int Id, long Started);

public sealed record GamePrivilegeStatus(bool? Detected, bool? Elevated, bool? SameUser)
{
    [JsonIgnore]
    public GameProcessIdentity? Process { get; init; }
}

// Diagnostics and the permission watch share a three-second cache.
public sealed class GamePrivilegeDiagnostics
{
    readonly object gate = new();
    readonly Func<GamePrivilegeStatus> sample;
    readonly Func<long> clock;
    GamePrivilegeStatus cached = new(null, null, null);
    long checkedAt;
    bool checkedOnce;

    public GamePrivilegeDiagnostics(Func<GamePrivilegeStatus>? sample = null, Func<long>? clock = null, string? expectedExecutable = null)
    {
        this.sample = sample ?? (() => Sample(expectedExecutable));
        this.clock = clock ?? (() => Environment.TickCount64);
    }
    public GamePrivilegeStatus Inspect(bool force = false)
    {
        lock (gate)
        {
            var now = clock();
            if (force || !checkedOnce || now - checkedAt >= 3000)
            {
                try { cached = sample(); }
                catch { cached = new(null, null, null); }
                checkedAt = now; checkedOnce = true;
            }
            return cached;
        }
    }
    static GamePrivilegeStatus Sample(string? expectedExecutable)
    {
        var candidates = new List<Process>();
        try
        {
            using var self=Process.GetCurrentProcess();
            var session=self.SessionId;
            candidates.AddRange(Process.GetProcessesByName("deadlock"));
            candidates.AddRange(Process.GetProcessesByName("citadel"));
            if (candidates.Count == 0) return new(false, null, null);
            var selected = new List<Process>(); var unknownPath = false;
            foreach (var process in candidates)
            {
                try { if(process.SessionId!=session)continue; }
                catch(InvalidOperationException) { continue; }
                if (string.IsNullOrWhiteSpace(expectedExecutable)) { selected.Add(process); continue; }
                var path = GameProcess.ImagePath(process.Id);
                if (path == null) { unknownPath = true; continue; }
                if (string.Equals(path, expectedExecutable, StringComparison.OrdinalIgnoreCase)) selected.Add(process);
            }
            if (selected.Count == 0) return new(unknownPath ? null : false, null, null);
            var elevation = selected.Select(p => StartupCompatibility.ProcessElevated(p.Id)).ToArray();
            var users = selected.Select(p => StartupCompatibility.SameUser(p.Id)).ToArray();
            var status = new GamePrivilegeStatus(true,
                elevation.All(v => v == true) ? true : elevation.All(v => v == false) ? false : null,
                users.Any(v => v == false) ? false : users.All(v => v == true) ? true : null);
            if (selected.Count == 1 && !string.IsNullOrWhiteSpace(expectedExecutable) &&
                status is { Elevated: true, SameUser: true })
            {
                var game = selected[0];
                try { status = status with { Process = new(game.Id, game.StartTime.ToFileTimeUtc()) }; }
                catch (InvalidOperationException) { /* The process may have exited during sampling. */ }
                catch (System.ComponentModel.Win32Exception) { /* No process identity means no automatic prompt. */ }
            }
            return status;
        }
        finally { foreach (var process in candidates) process.Dispose(); }
    }
}
