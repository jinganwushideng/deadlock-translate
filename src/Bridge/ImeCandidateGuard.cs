using System.Runtime.InteropServices;

namespace DeadlockTranslate;

// No composition string, keyboard history, candidate contents or process memory is read.
// This runs on the existing message-loop thread, outside the game process.
internal sealed class ImeCandidateGuard : IDisposable
{
    const uint Show = 0x8027, Hide = 0x8028, Change = 0x8029;
    private readonly Callback observer;
    private readonly Func<uint> gamePid;
    private IntPtr handle;
    private IntPtr owner;
    private IntPtr candidate;
    private long lastSignal;
    private delegate void Callback(IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, Callback callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    internal ImeCandidateGuard(Func<uint> activeGame)
    {
        gamePid = activeGame;
        observer = Observe;
        // OUTOFCONTEXT | SKIPOWNPROCESS. Registration failure only disables this extra signal.
        handle = SetWinEventHook(Show, Change, IntPtr.Zero, observer, 0, 0, 2);
    }
    internal bool Available => handle != IntPtr.Zero;
    private void Observe(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time)
    {
        if (type == Hide)
        {
            if (window == candidate || window == IntPtr.Zero) Reset();
            return;
        }
        var pid = gamePid();
        if (pid == 0) { Reset(); return; }
        var foreground = GetForegroundWindow();
        uint tid = GetWindowThreadProcessId(foreground, out uint activePid);
        if (activePid != pid || tid == 0 || window == IntPtr.Zero) return;
        GetWindowThreadProcessId(window, out uint windowPid);
        if (tid != thread && windowPid != pid) return;
        // A position change alone does not establish an active composition.
        if (type != Show && (window != candidate || owner != foreground)) return;
        owner = foreground;
        candidate = window;
        lastSignal = Environment.TickCount64;
    }
    internal bool Active(IntPtr foreground, long now)
    {
        if (owner == IntPtr.Zero) return false;
        if (owner != foreground || now - lastSignal > 30000 || (now - lastSignal > 300 && !IsWindowVisible(candidate)))
        {
            Reset(); return false;
        }
        return true;
    }
    internal void Reset() { owner = candidate = IntPtr.Zero; lastSignal = 0; }
    public void Dispose()
    {
        if (handle != IntPtr.Zero) { UnhookWinEvent(handle); handle = IntPtr.Zero; }
        GC.KeepAlive(observer);
    }
}
