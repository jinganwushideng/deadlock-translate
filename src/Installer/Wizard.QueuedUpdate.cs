using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace DeadlockTranslate.Setup;

public sealed record QueuedInstallRequest(string PreviousVersion, string RecordHash, int BackendPid)
{
    internal static QueuedInstallRequest Parse(string[] args, int index)
    {
        if (index < 0 || index + 3 >= args.Length || args[index] != "--queued-update" ||
            (index != 0 && !(index == 2 && args[0] == "--owner")) ||
            !(args.Length == index + 4 || (args.Length == index + 5 && args[^1] == "--wait-previous")) ||
            args[index + 1].StartsWith('v') ||
            ReleaseUpdates.ParseVersion(args[index + 1]) is not { } previous ||
            ReleaseUpdates.ParseVersion(InstallerVersion.Current) is not { } target || target <= previous ||
            args[index + 2].Length != 64 || !args[index + 2].All(Uri.IsHexDigit) ||
            !int.TryParse(args[index + 3], out int pid) || pid < 0)
            throw new ArgumentException("自动更新所选版本或安装记录无效。");
        return new(args[index + 1], args[index + 2], pid);
    }
}

// This path runs before any window is constructed. Only a failed, consented
// update returns to the interactive installer. Double-clicks never enter here.
internal static class QueuedUpdate
{
    private static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    private static string Text(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.String } field ? field.GetString()! : "";
    private static bool Yes(JsonElement value, string name) => Field(value, name).ValueKind == JsonValueKind.True;
    private static bool No(JsonElement value, string name) => Field(value, name).ValueKind == JsonValueKind.False;
    private static bool Empty(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.Array } items && items.GetArrayLength() == 0;

    internal static async Task<string?> Run(QueuedInstallRequest update)
    {
        var audit = new InstallerAudit();
        var state = InstallerCompletion.State;
        var playing = ReleaseUpdates.StableGameCheck(ReleaseUpdates.GameRunning);
        try
        {
            audit.Record("background-update-start", new { from = update.PreviousVersion });
            await WaitForOldUpdateBackend(update.BackendPid, CancellationToken.None);
            using var package = new Package();
            await package.Prepare(_ => { }, CancellationToken.None);
            var runner = new Runner(package, _ => { }, audit);
            var result = await Apply(update, state, runner.Run, playing, CancellationToken.None);
            using var releases = InstallerCompletion.CreateUpdates(state);
            await InstallerCompletion.Remember(state, audit, releases, result, cleanup: true);
            audit.Record("background-update-complete", new { from = update.PreviousVersion });
            return null;
        }
        catch (Exception error)
        {
            // Never open an error window or request UAC over a restarted game.
            await WaitForGameExit(playing, CancellationToken.None);
            if (error is InstallStepException step && Text(step.Failure, "code") == "access-denied" &&
                !HasRollbackIssue(step.Failure) && RestartQueuedUpdateElevated(update))
            {
                audit.Record("background-update-restarted", new { elevated = true });
                return null;
            }
            audit.Record("background-update-failed", new { type = error.GetType().Name, message = InstallerAudit.Redact(error.Message) });
            return InstallerAudit.Redact(error.Message);
        }
    }

    internal static async Task WaitForGameExit(Func<bool> playing, CancellationToken ct)
    {
        while (playing()) await Task.Delay(500, ct);
        ct.ThrowIfCancellationRequested();
    }

    private static bool HasRollbackIssue(JsonElement failure) =>
        Field(failure, "rollback").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && !Empty(failure, "rollback");

    internal static async Task<JsonElement> Apply(QueuedInstallRequest update, string state,
        Func<Dictionary<string, object?>, CancellationToken, Task<JsonElement>> run, Func<bool> playing, CancellationToken ct)
    {
        // Re-inspect after a restart or a sharing violation. Never reuse a prior
        // review fingerprint, change Steam, accept conflicts or repair silently.
        for (int retries = 0; ; )
        {
            try
            {
                return await ApplyReviewed(update, state, run, playing, ct);
            }
            catch (InstallStepException error) when (Text(error.Failure, "code") == "game-restarted" &&
                Text(error.Failure, "stage") is "queued-update" or "update-preflight" or "update-commit" &&
                !HasRollbackIssue(error.Failure))
            {
                // The PowerShell worker may have seen a restart between two
                // polls. Even a very short restart needs a fresh exit grace period.
                if (!playing())
                    await WaitForGameExit(ReleaseUpdates.StableGameCheck(playing, initiallyPlaying: true), ct);
            }
            catch (InstallStepException error) when (retries < 2 &&
                Field(error.Failure, "nativeError") is { ValueKind: JsonValueKind.Number } code &&
                code.TryGetInt32(out int nativeError) && nativeError is 32 or 33 or 1175 &&
                !HasRollbackIssue(error.Failure))
            {
                await Task.Delay(1000 * ++retries, ct);
            }
        }
    }

    private static async Task<JsonElement> ApplyReviewed(QueuedInstallRequest update, string state,
        Func<Dictionary<string, object?>, CancellationToken, Task<JsonElement>> run, Func<bool> playing, CancellationToken ct)
    {
        while (true)
        {
            await WaitForGameExit(playing, ct);
            var request = new Dictionary<string, object?> {
                ["action"] = "inspect", ["state"] = state, ["mode"] = "install",
                ["game"] = "", ["runtime"] = "", ["steam"] = "", ["configureSteam"] = false,
                ["stopSteam"] = false, ["queuePreviousVersion"] = update.PreviousVersion,
                ["reviewedRecordHash"] = update.RecordHash
            };
            var snapshot = await run(request, ct);
            if (!Empty(snapshot, "pending"))
                throw new IOException("发现未完成的安装，请先在安装器中恢复。");
            if (!Yes(snapshot, "installed") || Text(snapshot, "installedVersion") != update.PreviousVersion ||
                string.IsNullOrWhiteSpace(Text(snapshot, "game")) || string.IsNullOrWhiteSpace(Text(snapshot, "runtime")))
                throw new IOException("当前安装记录与确认更新时不一致，请在安装器中重新检查。");
            if (playing()) continue;
            request["action"] = "plan";
            request["game"] = Text(snapshot, "game");
            request["runtime"] = Text(snapshot, "runtime");
            request["steam"] = Text(snapshot, "steam");
            var plan = await run(request, ct);
            if (playing()) continue;
            if (Yes(plan, "blocked") && Field(plan, "preflight") is { ValueKind: JsonValueKind.Array } checks)
                foreach (var check in checks.EnumerateArray())
                    if (Yes(check, "blocking")) throw new InstallStepException(check);
            if (!No(plan, "blocked") || !No(plan, "gameRunning") || !Yes(plan, "installed") ||
                Text(plan, "version") != update.PreviousVersion ||
                Text(plan, "installedEdition") != (BuildInfo.IsLite ? "lite" : "full") ||
                !string.Equals(Text(plan, "recordHash"), update.RecordHash, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Text(plan, "game"), Text(snapshot, "game"), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Text(plan, "runtime"), Text(snapshot, "runtime"), StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(Text(plan, "reviewFingerprint")))
                throw new IOException("安装位置、版本或安装记录与确认时不一致，已停止覆盖更新。");
            if (!No(plan, "needsReadOnlyConsent"))
                throw new IOException("游戏配置文件为只读，需要你在安装器中确认是否临时解除只读。");
            if (!Yes(Field(plan, "certificate"), "ready"))
                throw new IOException("本机 HTTPS 证书尚未就绪，请先在安装器中检查证书。");
            if (!No(plan, "needsGameRepair"))
                throw new IOException("游戏中的同频资源包与记录不一致，请先检查或修复游戏资源包。");
            if (!No(plan, "needsRepair"))
                throw new IOException("检测到同频程序文件缺失或与安装记录不一致，请先运行「一键体检」。");
            if (!Empty(plan, "conflicts"))
                throw new IOException("发现需要确认的其他 Mod。自动更新没有停用它们，请检查共存选项。");
            request["action"] = "apply";
            request["reviewFingerprint"] = Text(plan, "reviewFingerprint");
            ct.ThrowIfCancellationRequested();
            if (playing()) continue;
            var result = await run(request, ct);
            if (!Yes(result, "coreDone")) throw new IOException("覆盖更新未完成，请查看安装日志。");
            if (!Yes(result, "complete") || Yes(result, "pendingSteam"))
                throw new IOException("核心文件已更新，仍有项目需要处理。请在安装器中查看一键体检和安装日志。");
            return result;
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

    private static bool RestartQueuedUpdateElevated(QueuedInstallRequest update)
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
