using System.Diagnostics;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private Process? gameLogProcess;
    private EventWaitHandle? closeGameLogPreview;

    private void OpenGameLogExport()
    {
        if (!ready || busy || writing || step == FirstSetupPage || preview) return;
        if (gameLogProcess is { HasExited: false })
        {
            Log("游戏日志预览已打开。请切换到浏览器，或等待预览过期后重试。");
            return;
        }
        StopGameLogPreview();

        try
        {
            // The verified embedded runtime has this entry even before the first
            // installation, or while the currently installed edition is older.
            var executable = Package.SafePath(package.Payload, "DeadlockTranslate.exe");
            Package.NoLinks(executable);
            if (!File.Exists(executable)) throw new IOException("内置运行包不完整。");
            var id = Guid.NewGuid().ToString("N");
            closeGameLogPreview = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\DLTGameLog-" + id);
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = package.Payload
            };
            info.ArgumentList.Add("--game-log-export");
            info.ArgumentList.Add("--data-dir");
            info.ArgumentList.Add(state);
            info.ArgumentList.Add("--game-log-cancel");
            info.ArgumentList.Add(id);
            var gameDirectory = Clean(game.Text);
            if (gameDirectory.Length != 0)
            {
                // The export command independently checks the game's fixed files
                // and rejects linked or non-local paths before reading anything.
                info.ArgumentList.Add("--game-dir");
                info.ArgumentList.Add(gameDirectory);
            }
            gameLogProcess = Process.Start(info) ?? throw new IOException("无法启动游戏日志预览。");
            Log("已请求在浏览器中打开游戏日志预览。请查看内容后确认导出。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            StopGameLogPreview();
            const string message = "无法启动游戏日志预览。请重新打开完整安装器，或从同频程序目录打开「导出游戏日志」。";
            Log(message);
            if (!suppressDialogs) MessageBox.Show(this, message, "同频 · 导出游戏日志", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void StopGameLogPreview()
    {
        // The package directory is deleted when the installer closes. First give
        // the isolated preview process time to release its executable and listener.
        closeGameLogPreview?.Set();
        try { gameLogProcess?.WaitForExit(2500); }
        finally
        {
            gameLogProcess?.Dispose();
            closeGameLogPreview?.Dispose();
            gameLogProcess = null;
            closeGameLogPreview = null;
        }
    }
}
