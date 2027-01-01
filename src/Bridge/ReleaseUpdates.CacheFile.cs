using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeadlockTranslate;

internal sealed partial class ReleaseUpdates
{
    // Hold the exact file from inspection through deletion. Closing a read
    // stream and then deleting by path could remove a different user's file
    // substituted while the installer was being hashed.
    private static class CacheFile
    {
        private const uint ReadAndDelete = 0x80000000 | 0x00010000;
        private const uint OpenExisting = 3, OpenReparsePoint = 0x00200000;
        private const int FileDispositionInfo = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfoByHandle
        {
            public FileAttributes Attributes;
            public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoByHandle info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref byte data, uint length);

        internal static FileStream Open(string path)
        {
            NoLinks(path);
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            var handle = CreateFileW(Path.GetFullPath(path), ReadAndDelete, FileShare.None, IntPtr.Zero,
                OpenExisting, OpenReparsePoint, IntPtr.Zero);
            try {
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
                    throw new IOException("更新缓存文件被占用或无法确认归属。");
                NoLinks(path);
                return new FileStream(handle, FileAccess.Read);
            } catch { handle.Dispose(); throw; }
        }

        internal static void Remove(FileStream file)
        {
            byte delete = 1;
            if (!SetFileInformationByHandle(file.SafeFileHandle, FileDispositionInfo, ref delete, sizeof(byte)))
                throw new IOException("暂时无法清理更新缓存。", Marshal.GetLastPInvokeError());
        }
    }
}
