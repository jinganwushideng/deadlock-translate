using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace DeadlockTranslate.Setup;

internal enum FirstSetupOutcome { Waiting, Completed, Skipped }

internal sealed class FirstSetupSession : IDisposable
{
    private readonly Signal completed;
    private readonly Signal skipped;
    private readonly CancellationTokenSource cancellation = new();

    internal string Id { get; }
    internal CancellationToken Token => cancellation.Token;
    internal FirstSetupOutcome Outcome => completed.WaitOne(0) ? FirstSetupOutcome.Completed :
        skipped.WaitOne(0) ? FirstSetupOutcome.Skipped : FirstSetupOutcome.Waiting;

    internal FirstSetupSession()
    {
        Id = Guid.NewGuid().ToString("N");
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new IOException("无法确认当前 Windows 用户。");
        // A normal-integrity backend under this SID can signal even if Setup was elevated.
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(
            $"D:P(A;;0x00100002;;;{owner})S:(ML;;NW;;;ME)", 1, out var descriptor, IntPtr.Zero))
            throw new Win32Exception();
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            completed = new Signal(ref attributes, $"Local\\DLT-FirstSetup-{Id}-completed");
            try { skipped = new Signal(ref attributes, $"Local\\DLT-FirstSetup-{Id}-skipped"); }
            catch { completed.Dispose(); throw; }
        }
        finally { LocalFree(descriptor); }
    }

    public void Dispose()
    {
        if (completed.SafeWaitHandle.IsClosed) return;
        // A backend retaining a reference observes invalidation before either name is released.
        if (Outcome == FirstSetupOutcome.Waiting) SetEvent(skipped.SafeWaitHandle);
        cancellation.Cancel();
        skipped.Dispose();
        completed.Dispose();
        cancellation.Dispose();
    }

    private sealed class Signal : WaitHandle
    {
        internal Signal(ref SecurityAttributes attributes, string name)
        {
            var handle = CreateEventEx(ref attributes, name, 1, 0x00100002);
            var error = Marshal.GetLastPInvokeError();
            if (handle.IsInvalid || error == 183)
            {
                handle.Dispose();
                throw new Win32Exception(error);
            }
            SafeWaitHandle = handle;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int InheritHandle;
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW",
        CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string sddl, uint revision, out IntPtr descriptor, IntPtr size);

    [DllImport("kernel32.dll", EntryPoint = "CreateEventExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEventEx(ref SecurityAttributes attributes, string name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(SafeWaitHandle handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
