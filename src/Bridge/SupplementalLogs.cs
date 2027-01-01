using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DeadlockTranslate;

internal static class SupplementalLogs
{
    private static readonly string[] InstallerKinds =
    [
        "session", "step-start", "step-start-failed", "step-timeout", "step-cancel-request", "step-worker-stopped",
        "file-operation", "trace-read-failed", "step-missing-result", "step-failed", "step-complete", "integrity-report",
        "reinstall-plan", "game-migration-plan", "game-location-recovery", "runtime-location-choice", "runtime-relocation-plan",
        "optional-step-failed", "preflight-failed", "step-invalid-result", "child-process", "ui-failure", "installer-source-unavailable",
        "backend-stop-confirmation", "update-announcement-marker-unavailable", "update-announcement",
        "update-announcement-unavailable", "elevation", "first-setup-load-failed", "first-setup-saved",
        "first-setup-tour-unavailable", "first-setup-ended", "update-cache-cleanup"
    ];
    private static readonly string[] SafeActions = ["inspect", "install", "update", "uninstall", "repair", "deep", "plan", "preflight", "verify",
        "apply", "recover", "health", "steam-review", "steam-retry", "steam-accounts", "restore-transaction", "certificate", "remove-certificate"];

    // No free-form messages, command lines, filenames supplied by players, account IDs or request data.
    private static string? Known(JsonElement data, string field, params ReadOnlySpan<string> allowed)
    {
        var text = String(data, field);
        return text != null && allowed.Contains(text) ? text : null;
    }

    internal static string? InstallerFailureCode(JsonElement data, string field = "code") => Known(data, field,
        "operation-failed", "access-denied", "file-locked", "file-is-directory", "parent-is-file", "read-only",
        "disk-full", "path-too-long", "linked-path", "atomic-replace-unsupported", "file-changed", "cancelled",
        "game-not-found", "game-restarted", "operation-active", "recovery-required", "queued-update-version",
        "queued-update-review", "backend-instance-changed", "backend-owner-mismatch", "backend-stop-confirmation",
        "backend-stop-timeout", "backend-stop-failed", "runtime-choice-required", "runtime-location-unconfirmed",
        "runtime-pairing-invalid", "runtime-path-invalid", "runtime-path-unavailable", "reinstall-path-unavailable",
        "record-invalid", "record-path-invalid", "record-missing-reinstall", "record-runtime-mismatch", "missing-manifest",
        "invalid-manifest", "invalid-pairing-format", "pairing-vpk-mismatch", "missing-file", "missing-file-hash",
        "hash-mismatch", "version-mismatch", "build-mismatch", "package-file-unsupported", "package-hash-mismatch",
        "package-pairing-mismatch", "vpk-ambiguous", "vpk-record-invalid", "vpk-recovery-duplicate", "vpk-resource-conflict",
        "vpk-search-limited", "vpk-uninstall-unconfirmed", "vpk-unreadable-conflict", "translator-review-required",
        "backup-mismatch", "steam-manual-fallback", "steam-duplicate-game-record", "steam-no-game-record",
        "steam-preview-budget", "duplicate-preflight", "child-start-failed", "child-startup-timeout", "child-preview-timeout",
        "child-no-result", "child-invalid-result", "child-reported-failure");

    private static string? Stage(JsonElement data) => Known(data, "stage",
        "inspect", "plan", "apply", "health", "recover", "install", "uninstall", "repair", "update", "deep",
        "operation", "review", "record-review", "record-rebuild", "record-inspection", "record-preflight", "recover-record",
        "preflight", "core-preflight", "install-preflight", "core-install-preflight", "core-update-preflight",
        "core-repair-preflight", "core-uninstall-preflight", "uninstall-preflight", "script-Manage-Mod",
        "script-Update-Mod", "script-Configure-Steam", "steam-preflight", "steam-configuration", "steam-uninstall-preview",
        "steam-uninstall", "steam-review", "steam-retry", "steam-launch-options", "steam-log-receipt", "certificate",
        "remove-certificate", "restore-transaction", "queued-update", "installation-lock", "installation-record",
        "hash-read", "space-preflight", "directory-preflight", "game-location", "gameinfo", "gameinfo-preflight",
        "game-vpk", "game-vpk-commit", "package-validation", "runtime-files", "runtime-commit", "runtime-copy",
        "runtime-preflight", "reinstall-preflight", "stop-backend", "safe-boundary", "vpk-commit", "vpk-preflight",
        "vpk-recovery", "vpk-inspection", "duplicate-repair", "translator-backup", "translator-replace",
        "migration-old-vpk", "migration-record", "conflict-disable", "conflict-record", "install-gameinfo",
        "install-record", "install-vpk", "repair-gameinfo", "repair-record", "uninstall-gameinfo", "uninstall-record",
        "uninstall-vpk", "uninstall-ysb-chat-order", "commit", "edition-profile-commit", "update-commit", "update-file",
        "update-preflight", "rollback-gameinfo", "rollback-interrupted", "rollback-migration-record", "rollback-profile",
        "rollback-uninstall-vpk", "rollback-translator");

    private static string? Script(JsonElement data) => Known(data, "script",
        "Manage-Mod.ps1", "Update-Mod.ps1", "Configure-Steam.ps1", "Trust-Local-Https.ps1");
    private static string? ChildOutcome(JsonElement data) => Known(data, "outcome", "complete", "child-start-failed",
        "child-startup-timeout", "child-preview-timeout", "child-no-result", "child-invalid-result", "child-reported-failure");
    private static string? HResult(JsonElement data) =>
        String(data, "hresult") is { Length: 10 } code && code.StartsWith("0x", StringComparison.Ordinal) &&
        code[2..].All(Uri.IsHexDigit) ? code : null;
    private static string? VpkDigest(JsonElement data, string field) =>
        String(data, field) is { Length: 64 } digest && digest.All(Uri.IsHexDigit) ? digest.ToLowerInvariant() : null;
    private static object Failure(JsonElement failure)
    {
        var child = Field(failure, "childProcess");
        return new {
            code = InstallerFailureCode(failure), causeCode = InstallerFailureCode(failure, "causeCode"), stage = Stage(failure),
            nativeError = Number(failure, "nativeError"), hresult = HResult(failure),
            rollbackIssues = Field(failure, "rollback") is { ValueKind: JsonValueKind.Array } list ? list.GetArrayLength() : (int?)null,
            childProcess = child.ValueKind == JsonValueKind.Object ? new {
                script = Script(child), stage = Stage(child), outcome = ChildOutcome(child),
                failureCode = InstallerFailureCode(child, "failureCode"), exitCode = Number(child, "exitCode"),
                probe = Boolean(child, "probe"), elapsedMs = Number(child, "elapsedMs")
            } : null
        };
    }

    internal static Dictionary<string, string> Installer(string logPath)
    {
        var directory = Path.GetDirectoryName(logPath)!;
        var entries = new Dictionary<string, string>();
        if (Read(logPath) is { } log) entries["installer-history.log"] = InstallerText(log);
        if (Read(Path.Combine(directory, "installer-events.jsonl")) is { } events)
            entries["installer-events-history.jsonl"] = ProjectLines(events, InstallerEvent);
        return entries;
    }

    internal static string InstallerText(string source)
    {
        var output = new StringBuilder();
        foreach (var line in source.Split('\n'))
        {
            var end = line.IndexOf("  ", StringComparison.Ordinal);
            if (end < 0 || !DateTimeOffset.TryParseExact(line[..end], "yyyy-MM-dd HH:mm:ss.fff zzz",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var message = line[(end + 2)..].TrimEnd('\r');
            if (message is not ("检查已取消。" or "已保留旧后台，当前步骤已暂停。" or "启动项已复制。" or "完整日志已导出。"))
                message = "[详情已省略，请见结构化事件]";
            output.AppendLine($"{at:O}  {message}");
        }
        return output.ToString();
    }

    internal static string InstallerSession(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return string.Join("\n", doc.RootElement.GetProperty("events").EnumerateArray().Select(InstallerEvent).OfType<string>());
    }

    internal static Dictionary<string, string> Runtime(string stateDirectory)
    {
        var entries = new Dictionary<string, string>();
        foreach (var name in new[] { "runtime-current.jsonl", "runtime-1.jsonl", "runtime-2.jsonl", "runtime-3.jsonl" })
            if (Read(Path.Combine(stateDirectory, "logs", name)) is { } content)
                entries["logs/" + name] = ProjectLines(content, RuntimeEvent);
        return entries;
    }

    internal static string? Manifest(string stateDirectory)
    {
        if (Read(Path.Combine(stateDirectory, "install-manifest.json")) is not { } content) return null;
        try
        {
            using var doc = JsonDocument.Parse(content);
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object) return null;
            return JsonSerializer.Serialize(new { version = Version(data), hasTarget = String(data, "target") != null,
                hasRuntimeFolder = String(data, "runtimeFolder") != null, gameinfoChanged = Boolean(data, "gameinfoChanged"),
                hasVpkHash = String(data, "vpkHash") is { Length: 64 } hash && hash.All(Uri.IsHexDigit) });
        }
        catch (JsonException) { return null; }
    }

    internal static string ProcessState() => JsonSerializer.Serialize(new
    {
        bridgeRunning = Running("DeadlockTranslate"), steamRunning = Running("steam"), gameRunning = Running("deadlock")
    });

    private static bool Running(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Length > 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static string? InstallerEvent(JsonElement root)
    {
        var kind = String(root, "kind");
        if (kind == null || !InstallerKinds.Contains(kind)) return null;
        var data = Field(root, "data");
        if (kind == "update-cache-cleanup")
            return JsonSerializer.Serialize(new { at = Time(root), kind, version = Version(root),
                removed = Number(data, "removed"), bytes = Number(data, "bytes"), deferred = Number(data, "deferred") });
        var action = SafeActions.FirstOrDefault(value => string.Equals(value, String(data, "action"), StringComparison.OrdinalIgnoreCase));
        var projected = new Dictionary<string, object?>
        {
            ["at"] = Time(root), ["kind"] = kind, ["version"] = Version(root), ["action"] = action,
            ["elapsedMs"] = Number(data, "elapsedMs"), ["exitCode"] = Number(data, "exitCode"),
            ["nativeError"] = Number(data, "nativeError"), ["started"] = Boolean(data, "started"),
            ["approved"] = Boolean(data, "approved"), ["elevated"] = Boolean(data, "elevated")
        };
        switch (kind)
        {
            case "step-start":
                projected["mode"] = Known(data, "mode", "install", "repair", "uninstall");
                break;
            case "step-start-failed":
            case "step-timeout":
            case "step-cancel-request":
                projected["stage"] = Stage(data);
                projected["hresult"] = HResult(data);
                break;
            case "child-process":
                projected["script"] = Script(data);
                projected["stage"] = Stage(data);
                projected["outcome"] = ChildOutcome(data);
                projected["failureCode"] = InstallerFailureCode(data, "failureCode");
                projected["probe"] = Boolean(data, "probe");
                projected["hresult"] = HResult(data);
                if (Field(data, "operationAt") is { ValueKind: JsonValueKind.String } stamp && stamp.TryGetDateTimeOffset(out var time))
                    projected["operationAt"] = time;
                break;
            case "step-failed":
            case "optional-step-failed":
            case "preflight-failed":
                projected["failure"] = Failure(Field(data, "failure"));
                break;
            case "reinstall-plan":
                projected["reinstall"] = new {
                    kind = Known(data, "kind", "fresh", "fresh-directory", "reinstall-in-place"),
                    identity = Known(data, "identity", "verified-runtime", "empty", "unrecognized"),
                    recordState = Known(data, "recordState", "missing", "invalid", "ready")
                };
                break;
            case "integrity-report":
                var vpk = Field(data, "gameVpk");
                var runtime = Field(data, "runtimeIntegrity");
                var expected = VpkDigest(vpk, "expectedHash");
                var actual = VpkDigest(vpk, "actualHash");
                projected["gameVpk"] = new {
                    state = Known(vpk, "state", "ready", "missing", "renamed", "occupied", "duplicate"),
                    expectedHashPrefix = expected?[..16], actualHashPrefix = actual?[..16],
                    hashesMatch = expected != null && actual != null ? (bool?)(expected == actual) : null,
                    requiresRepair = Boolean(vpk, "requiresRepair"), blocked = Boolean(vpk, "blocked"),
                    exactCount = Number(data, "exactCount"), unreadableCount = Number(data, "unreadableCount"),
                    independentCount = Number(data, "independentCount"), replacementOffered = Boolean(data, "replacementOffered"),
                    candidateHashPrefix = VpkDigest(data, "candidateHash")?[..16]
                };
                projected["runtimeIntegrity"] = new {
                    healthy = Boolean(runtime, "healthy"), requiresRepair = Boolean(runtime, "requiresRepair"),
                    pairingFormatValid = Boolean(runtime, "pairingFormatValid"), pairingMatchesVpk = Boolean(runtime, "pairingMatchesVpk"),
                    recordVpkMatches = Boolean(runtime, "recordVpkMatches"),
                    issueCodes = Field(runtime, "issues") is { ValueKind: JsonValueKind.Array } issues
                        ? issues.EnumerateArray().Select(issue => InstallerFailureCode(issue)).OfType<string>().Distinct().Take(16).ToArray() : []
                };
                break;
            case "file-operation":
                projected["stage"] = Stage(data);
                projected["outcome"] = Known(data, "outcome", "missing", "invalid", "ready", "backed-up",
                    "renamed", "duplicate", "occupied", "restored", "failed", "qol-ignored", "backed-up-and-disabled");
                break;
        }
        return JsonSerializer.Serialize(projected);
    }

    private static string? RuntimeEvent(JsonElement root)
    {
        var component = String(root, "component");
        var name = String(root, "event");
        if (component is not ("backend" or "game" or "hotkey" or "translation" or "sending" or "export") ||
            !Enum.TryParse<LogKind>(name, out var kind) || kind.ToString() != name) return null;
        var data = Field(root, "data");
        var reason = String(data, "reason");
        return JsonSerializer.Serialize(new { at = Time(root), component, @event = kind.ToString(), version = Version(data),
            reason = Enum.TryParse<LogReason>(reason, out var value) && value.ToString() == reason ? reason : null,
            elapsedMs = Number(data, "elapsedMs"), count = Number(data, "count"), httpStatus = Number(data, "httpStatus"),
            win32Error = Number(data, "win32Error"), flag = Boolean(data, "flag") });
    }

    private static string ProjectLines(string text, Func<JsonElement, string?> project)
    {
        var output = new StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length is 0 or > 16384) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (project(doc.RootElement) is { } item) output.AppendLine(item);
            }
            catch (JsonException) { }
        }
        return output.ToString();
    }

    private static string? Read(string path)
    {
        try
        {
            GameLogSnapshot.NoLinks(GameLogSnapshot.LocalPath(path));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 1024 * 1024) return null;
            var bytes = new byte[(int)stream.Length];
            var count = stream.ReadAtLeast(bytes, bytes.Length, false);
            return Encoding.UTF8.GetString(bytes, 0, count).TrimStart('\uFEFF');
        }
        catch (Exception e) when (GameLogSnapshot.PathFailure(e)) { return null; }
    }

    private static JsonElement Field(JsonElement root, string field) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(field, out var value) ? value : default;
    private static string? String(JsonElement root, string key) => Field(root, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static double? Number(JsonElement root, string key) =>
        Field(root, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var result) && double.IsFinite(result) ? result : null;
    private static bool? Boolean(JsonElement root, string key) => Field(root, key).ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };
    private static DateTimeOffset? Time(JsonElement root) =>
        Field(root, "at") is { ValueKind: JsonValueKind.String } at && at.TryGetDateTimeOffset(out var result) ? result : null;
    private static string? Version(JsonElement root) =>
        String(root, "version") is { Length: > 0 and <= 16 } version && System.Version.TryParse(version, out var parsed) ? parsed.ToString() : null;
}
