using System.Runtime.InteropServices;

namespace DeadlockVoiceLab.Audio;

public sealed partial class WasapiProcessCapture
{
    private static readonly Guid AudioSessionManagerId = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private const int AudioSessionActive = 1;
    private const int DeviceInvalidated = unchecked((int)0x88890004);
    private const int ResourcesInvalidated = unchecked((int)0x88890026);
    private const int EndpointNotFound = unchecked((int)0x80070490);

    private static void CaptureGameOutput(
        int pid, TaskCompletionSource<bool> ready, Action<float[], bool> frames,
        Action<bool>? routeChanged, CancellationToken token)
    {
        // The worker can receive the HUD and microphone updates while waiting for the game to open a session.
        routeChanged?.Invoke(false);
        ready.TrySetResult(true);
        string? preferred = null;
        while (!token.IsCancellationRequested)
        {
            var endpoint = FindGameOutput(pid, preferred);
            if (endpoint != null)
            {
                preferred = endpoint;
                try
                {
                    RunCaptureLoop("system", null, ready, frames, token, endpoint,
                        routeStillActive: () => FindGameOutput(pid, endpoint) == endpoint,
                        captureStarted: () => routeChanged?.Invoke(true));
                }
                catch (COMException ex) when (ex.HResult is DeviceInvalidated or ResourcesInvalidated or EndpointNotFound)
                {
                    // Device removal and format changes are recovered by looking for the game session again.
                }
                routeChanged?.Invoke(false);
            }
            token.WaitHandle.WaitOne(400);
        }
    }

    private static string? FindGameOutput(int pid, string? preferred)
    {
        var type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator)!;
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
        try
        {
            if (preferred != null && enumerator.GetDevice(preferred, out var preferredDevice) == 0)
            {
                try
                {
                    if (preferredDevice.GetState(out var state) == 0 && state == 1 && HasGameSession(preferredDevice, pid))
                        return preferred;
                }
                finally { Marshal.ReleaseComObject(preferredDevice); }
            }
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0 /* render */, 1 /* active */, out var devices));
            try
            {
                Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
                for (uint index = 0; index < count; index++)
                {
                    if (devices.Item(index, out var device) != 0) continue;
                    try
                    {
                        if (device.GetId(out var id) == 0 && HasGameSession(device, pid)) return id;
                    }
                    finally { Marshal.ReleaseComObject(device); }
                }
                return null;
            }
            finally { Marshal.ReleaseComObject(devices); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static bool HasGameSession(IMMDevice device, int pid)
    {
        var iid = AudioSessionManagerId;
        if (device.Activate(ref iid, (int)CLSCTX_ALL, IntPtr.Zero, out var managerObject) != 0) return false;
        try
        {
            if (managerObject is not IAudioSessionManager2 manager || manager.GetSessionEnumerator(out var sessions) != 0)
                return false;
            try
            {
                if (sessions.GetCount(out var count) != 0) return false;
                for (int index = 0; index < count; index++)
                {
                    if (sessions.GetSession(index, out var sessionObject) != 0) continue;
                    try
                    {
                        if (sessionObject is IAudioSessionControl2 session &&
                            session.GetProcessId(out var owner) == 0 && owner == (uint)pid &&
                            session.GetState(out var state) == 0 && state == AudioSessionActive)
                            return true;
                    }
                    finally { Marshal.ReleaseComObject(sessionObject); }
                }
                return false;
            }
            finally { Marshal.ReleaseComObject(sessions); }
        }
        finally { Marshal.ReleaseComObject(managerObject); }
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, uint streamFlags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, uint streamFlags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.Interface)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr displayName);
        [PreserveSig] int SetDisplayName(IntPtr displayName, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr iconPath);
        [PreserveSig] int SetIconPath(IntPtr iconPath, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int GetSessionIdentifier(out IntPtr identifier);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr identifier);
        [PreserveSig] int GetProcessId(out uint processId);
    }
}

