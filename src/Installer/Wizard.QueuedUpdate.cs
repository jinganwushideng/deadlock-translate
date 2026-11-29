using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace DeadlockTranslate.Setup;

public sealed record QueuedInstallRequest(string PreviousVersion, string RecordHash, int BackendPid)
{
    internal static QueuedInstallRequest Parse(string[] args, int index)
    {
        if (index + 3 >= args.Length ||
            ReleaseUpdates.ParseVersion(args[index + 1]) is not { } previous ||
            ReleaseUpdates.ParseVersion(InstallerVersion.Current) is not { } target || target <= previous ||
            args[index + 2].Length != 64 || !args[index + 2].All(Uri.IsHexDigit) ||
            !int.TryParse(args[index + 3], out int pid) || pid < 0)
            throw new ArgumentException("自动更新所选版本或安装记录无效。");
        return new(args[index + 1], args[index + 2], pid);
    }
}

public sealed partial class Wizard
{
    private async Task ApplyQueuedUpdate(QueuedInstallRequest update)
    {
        step = 3;
        Draw();
        await Work(async () =>
        {
            var ct = operationCancellation!.Token;
            try
            {
                await WaitForOldUpdateBackend(update.BackendPid, ct);
                if (Items(Field(snapshot, "pending")).Any())
                    throw new IOException("发现未完成的安装，请先在安装器中恢复。");
                var request = Request("plan");
                request["configureSteam"] = false;
                request["queuePreviousVersion"] = update.PreviousVersion;
                request["reviewedRecordHash"] = update.RecordHash;
                plan = await runner!.Run(request);
                if (Flag(plan, "blocked"))
                {
                    var failure = Items(Field(plan, "preflight")).First(item => Flag(item, "blocking"));
                    throw new InstallStepException(failure);
                }
                if (Flag(plan, "needsReadOnlyConsent") || Flag(plan, "gameRunning") ||
                    Flag(plan, "needsRepair") || Flag(plan, "needsGameRepair") ||
                    !Flag(Field(plan, "certificate"), "ready") || Items(Field(plan, "conflicts")).Any())
                    throw new IOException("当前安装需要确认或修复，请在安装器中检查并继续。");
                request["action"] = "apply";
                request["game"] = Str(plan, "game");
                request["runtime"] = Str(plan, "runtime");
                request["reviewFingerprint"] = Str(plan, "reviewFingerprint");
                var result = await ApplyQueuedUpdateWithRetry(request, ct);
                if (!Flag(result, "coreDone")) throw new IOException("覆盖更新未完成，请查看安装日志。");
                completedRuntime = Str(result, "runtime");
                completionNotes = !Flag(result, "complete");
                foreach (var warning in Items(Field(result, "warnings"))) Log(warning.GetString()!);
                try { await Task.Run(SaveInstallerSource); }
                catch (Exception e) { audit.Record("installer-source-unavailable", new { type = e.GetType().Name }); }
                Log("同频已更新至 " + InstallerVersion.Current + "。可以从 Steam 启动游戏。");
                step = 4;
            }
            catch (InstallStepException error) when (Str(error.Failure, "code") == "access-denied")
            {
                if (!RestartQueuedUpdateElevated(update)) throw;
                closeAfterWork = true;
            }
            finally
            {
                if (step == 3 && !closeAfterWork) step = 0;
            }
        }, true);
    }

    private async Task<JsonElement> ApplyQueuedUpdateWithRetry(Dictionary<string, object?> request, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await runner!.Run(request, ct); }
            catch (InstallStepException error) when (attempt < 2 &&
                Field(error.Failure, "nativeError") is { ValueKind: JsonValueKind.Number } code &&
                code.TryGetInt32(out int nativeError) && nativeError is 32 or 1175 &&
                !Items(Field(error.Failure, "rollback")).Any() && !ReleaseUpdates.GameRunning())
            {
                Log("Windows 暂时占用了更新文件，正在重新校验并重试。");
                await Task.Delay(1000 * (attempt + 1), ct);
            }
        }
    }

    private static async Task WaitForOldUpdateBackend(int pid, CancellationToken ct)
    {
        if (pid == 0) return;
        Process backend;
        try { backend = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (backend)
        {
            if (!backend.ProcessName.Equals("DeadlockTranslate", StringComparison.OrdinalIgnoreCase)) return;
            try { await backend.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct); }
            catch (TimeoutException) { throw new IOException("旧同频后台尚未退出，请关闭后台后继续更新。"); }
        }
    }

    private bool RestartQueuedUpdateElevated(QueuedInstallRequest update)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User == null || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in new[] { "--owner", identity.User.Value, "--queued-update", update.PreviousVersion, update.RecordHash, "0", "--wait-previous" })
            start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            return process != null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
