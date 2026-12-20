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
        "optional-step-failed", "step-invalid-result", "child-process", "ui-failure", "installer-source-unavailable",
        "backend-stop-confirmation", "update-announcement-marker-unavailable", "update-announcement",
        "update-announcement-unavailable", "elevation", "first-setup-load-failed", "first-setup-saved",
        "first-setup-tour-unavailable", "first-setup-ended"
    ];
    private static readonly string[] SafeActions = ["inspect", "install", "update", "uninstall", "repair", "deep", "plan", "preflight", "verify"];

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
        var action = SafeActions.FirstOrDefault(value => string.Equals(value, String(data, "action"), StringComparison.OrdinalIgnoreCase));
        return JsonSerializer.Serialize(new { at = Time(root), kind, version = Version(root), action,
            elapsedMs = Number(data, "elapsedMs"), exitCode = Number(data, "exitCode"),
            nativeError = Number(data, "nativeError"), started = Boolean(data, "started"),
            approved = Boolean(data, "approved"), elevated = Boolean(data, "elevated") });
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
