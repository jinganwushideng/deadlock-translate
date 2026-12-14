using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DeadlockTranslate.Setup;

internal static class FirstSetupDesktopLauncher
{
    internal static void Start(ProcessStartInfo info)
    {
        using var current = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
        {
            using var process = Process.Start(info) ?? throw new IOException("无法启动翻译后台。");
            return;
        }

        // The desktop's token belongs to the actual interactive user. Starting from the
        // elevated setup token would give the backend and default browser elevation.
        var desktop = GetShellWindow();
        if (desktop == IntPtr.Zero || GetWindowThreadProcessId(desktop, out var shellPid) == 0)
            throw new IOException("无法确认当前 Windows 桌面用户，请登录原安装用户后重试。");
        using var shell = OpenProcess(0x1000, false, shellPid);
        if (shell.IsInvalid || !OpenProcessToken(shell, 0x000A, out var shellToken)) throw new Win32Exception();
        using (shellToken)
        using (var user = new WindowsIdentity(shellToken.DangerousGetHandle()))
        {
            if (current.User is not { } owner || user.User is not { } desktopOwner || !owner.Equals(desktopOwner) ||
                new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new IOException("无法以原安装用户的标准权限打开浏览器，请打开普通权限的安装器或跳过。");
            if (!DuplicateTokenEx(shellToken, 0x000B, IntPtr.Zero, 2, 1, out var token)) throw new Win32Exception();
            using (token)
            {
                // The verified application path is passed separately. The only variable
                // argument is the launcher's validated lowercase GUID.
                var command = new StringBuilder($"\"{info.FileName}\" {string.Join(' ', info.ArgumentList)}");
                var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
                if (!CreateProcessWithToken(token, 0, info.FileName, command, 0x08000000,
                    IntPtr.Zero, info.WorkingDirectory, ref startup, out var started)) throw new Win32Exception();
                CloseHandle(started.Thread);
                CloseHandle(started.Process);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, ConsoleWidth, ConsoleHeight, FillAttribute, Flags;
        public ushort ShowWindow, ReservedBytes;
        public IntPtr ReservedData, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle source, uint access, IntPtr security,
        int impersonationLevel, int type, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", EntryPoint = "CreateProcessWithTokenW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithToken(SafeAccessTokenHandle token, uint logonFlags, string executable,
        StringBuilder commandLine, uint creationFlags, IntPtr environment, string workingDirectory, ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
