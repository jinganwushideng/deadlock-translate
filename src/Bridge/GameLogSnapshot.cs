using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

internal sealed record GameErrorExcerpt(string ArchiveName, string SourceName, DateTime LastWriteUtc, string Text, int Count);
internal sealed record GameDumpPreview(string ArchiveName, long Bytes, DateTime LastWriteUtc, string Type);

internal sealed record GameLogSnapshot(List<GameErrorExcerpt> Excerpts, List<GameLogSnapshot.DumpCandidate> Dumps,
    Dictionary<string, string> Supplemental, string GameNote, string DumpNote)
{
    private const int ConsoleTailBytes = 1024 * 1024;
    private const int MaxErrorsPerLog = 150;
    private const int MaxDumpCount = 2;
    private const int MaxDumpBytes = 16 * 1024 * 1024; // At most 32 MiB in one export.
    private const int MaxDumpDirectoryEntries = 4096;
    private const int RecentDays = 7;
    private static readonly Regex DumpName = new(
        @"^deadlock_(?:[a-z0-9_-]{1,100}_)?(error|accessviolation)\.mdmp$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex VpkName = new(@"^pak[0-9]{2,3}_dir\.vpk$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex EnginePrefix = new(
        @"^(?:\[[0-9:. /-]{1,25}\]\s*)?\[?(Engine|Panorama|ResourceSystem|Vulkan|RenderSystem|Dx11|Filesystem|VScript|SteamNetSockets|Client|Server|Console)\]?\s*[: -]\s*(.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ErrorWord = new(
        @"\b(error|fatal|failed|failure|assert(?:ion)?|crash(?:ed)?|corrupt(?:ed)?|invalid|exception|device lost|not found|unrecognized)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex SensitiveContext = new(
        @"(^|[\s\[<])(?:chat|say(?:_team)?|whisper|player|steamid|account|launch(?:\s+(?:options|arguments))?|command\s*line|cmdline|argv|password|authorization|bearer|token|api[_ -]?key|cookie)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal sealed record DumpCandidate(GameDumpPreview Visible, string Path, byte[] Digest);
    internal static GameLogSnapshot Capture(string stateDirectory, string? explicitGame, DateTime utcNow,
        bool includeDumpPreview, CancellationToken cancellation = default)
    {
        var game = ValidateGame(explicitGame) ?? RecordedGame(stateDirectory);
        if (game == null)
            return new([], [], new(), "没有可验证的 Deadlock 安装目录。可以仅导出同频诊断。", "");

        var cutoff = utcNow.AddDays(-RecentDays);
        var dlt = new List<string>();
        var supplemental = new Dictionary<string, string>();
        var excerpts = new List<GameErrorExcerpt>();
        var consolePresent = false;
        var consoleRecent = false;
        var unreadable = false;
        foreach (var name in new[] { "console.log", "console.log.1" })
        {
            cancellation.ThrowIfCancellationRequested();
            var path = Path.Combine(game, "game", "citadel", name);
            try
            {
                NoLinks(path);
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                consolePresent = true;
                if (info.LastWriteTimeUtc < cutoff) continue;
                consoleRecent = true;
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var errors = ReadErrors(file, dlt);
                if (errors.Length > 0)
                    excerpts.Add(new("Deadlock/" + name + ".errors.txt", "game/citadel/" + name,
                        info.LastWriteTimeUtc, string.Join("\n", errors) + "\n", errors.Length));
            }
            catch (Exception e) when (PathFailure(e)) { unreadable = true; }
        }
        var gameNote = excerpts.Count > 0 ? "已筛选过去 7 天内更新的控制台日志。每个文件读取末尾 1 MiB，最多保留 150 条固定错误片段。"
            : unreadable ? "控制台日志不可读取或路径含链接，已跳过。可以仅导出同频诊断。"
            : consoleRecent ? "最近 7 天的控制台日志中没有可安全导出的错误片段。可以仅导出同频诊断。"
            : (consolePresent ? "Deadlock 控制台日志已超过 7 天未更新。" : "未找到 Deadlock 控制台日志。")
              + "请在安装器的「启动项管理」确认有 -condebug，从 Steam 重启游戏并复现问题后再导出。当前可仅导出同频诊断。";
        supplemental["mod-install-state.json"] = InstallState(game);
        if (dlt.Count > 0) supplemental["dlt-mod-console.log"] = string.Join("\n", dlt) + "\n";
        var (dumps, dumpNote) = includeDumpPreview ? ScanDumps(game, cutoff, cancellation) : (new List<DumpCandidate>(), "");
        return new(excerpts, dumps, supplemental, gameNote, dumpNote);
    }

    internal List<(GameDumpPreview Entry, byte[] Bytes)> ConfirmDumps(IReadOnlyList<string> selectedDumps)
    {
        var dumps = Dumps;
        if (selectedDumps.Count > MaxDumpCount ||
            selectedDumps.Distinct(StringComparer.Ordinal).Count() != selectedDumps.Count ||
            selectedDumps.Any(name => !dumps.Any(item => item.Visible.ArchiveName == name)))
            throw new ArgumentException("转储选择不在这次预览中。");

        // Freeze exactly the bytes that were fingerprinted in the preview. Verify every
        // opted-in dump before creating any archive, even if a timestamp was restored.
        var confirmedDumps = new List<(GameDumpPreview Entry, byte[] Bytes)>();
        foreach (var item in dumps.Where(item => selectedDumps.Contains(item.Visible.ArchiveName)))
        {
            try
            {
                using var file = OpenDump(item.Path);
                if (file.Length != item.Visible.Bytes) throw new InvalidDataException();
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                if (!CryptographicOperations.FixedTimeEquals(item.Digest, SHA256.HashData(bytes))) throw new InvalidDataException();
                confirmedDumps.Add((item.Visible, bytes));
            }
            catch (Exception e) when (PathFailure(e))
            {
                throw new IOException("选中的内存转储已变化或不再可读。请取消并重新打开预览。", e);
            }
        }

        return confirmedDumps;
    }


    private static string? SafeModSignal(string line)
    {
        var index = line.IndexOf("[DLT] ", StringComparison.Ordinal);
        if (index < 0) return null;
        var signal = line[(index + 6)..];
        if (signal is "bridge response error (no message content logged)" or
            "adapter callback failed; see diagnostic counters" or
            "loading localhost bridge; GetTitle=function" or
            "loading localhost bridge; GetTitle=undefined" or
            "channel: no writable native channel; task kept unsent" or
            "channel: party translation requires a matching backend; draft preserved" or
            "channel: capture: unsupported channel; draft preserved" or
            "channel: language target requires a matching backend; draft preserved" or
            "channel: backend has no SendText for a bilingual task; refused instead of sending English only") return "[DLT] " + signal;
        if (signal.StartsWith("chat adapter ", StringComparison.Ordinal))
            return "[DLT] chat adapter HTTPS initializing";
        return "[DLT] [详情已省略]";
    }

    private static string InstallState(string game)
    {
        var citadel = Path.Combine(game, "game", "citadel");
        var addons = Path.Combine(citadel, "addons");
        var info = Path.Combine(citadel, "gameinfo.gi");
        var managedPackages = new List<int>();
        var otherPackageCount = 0;
        bool? readOnly = null;
        bool? addonsSearchPath = null;
        try
        {
            NoLinks(addons);
            foreach (var file in Directory.EnumerateFiles(addons, "*_dir.vpk").Take(4096))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                var name = Path.GetFileName(file);
                if (VpkName.IsMatch(name) && int.TryParse(name.AsSpan(3, name.IndexOf('_') - 3), out var index))
                    managedPackages.Add(index);
                else otherPackageCount++;
            }
        }
        catch (Exception e) when (PathFailure(e)) { }
        try
        {
            NoLinks(info);
            readOnly = (File.GetAttributes(info) & FileAttributes.ReadOnly) != 0;
            using var input = new FileStream(info, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length <= 1024 * 1024)
            {
                var bytes = new byte[(int)input.Length];
                input.ReadExactly(bytes);
                addonsSearchPath = Regex.IsMatch(Encoding.UTF8.GetString(bytes),
                    """(?im)^\s*"?Game"?[ \t]+"?(?:citadel[/\\])?addons(?:[/\\])?"?(?:[ \t]*$|[ \t]+//)""");
            }
        }
        catch (Exception e) when (PathFailure(e)) { }
        return JsonSerializer.Serialize(new { addons = managedPackages.Distinct().Order().Select(i => $"pak{i:00}_dir.vpk"),
            otherPackageCount, gameInfoReadOnly = readOnly, searchPaths = new { addons = addonsSearchPath } });
    }

    private static string[] ReadErrors(FileStream file, List<string> dlt)
    {
        var length = file.Length;
        var offset = Math.Max(0, length - ConsoleTailBytes);
        file.Seek(offset, SeekOrigin.Begin);
        var bytes = new byte[(int)(length - offset)];
        var read = file.ReadAtLeast(bytes, bytes.Length, false);
        var lines = Encoding.UTF8.GetString(bytes, 0, read).Split('\n');
        var errors = new List<string>();
        // A tail that starts mid-line and a line still being written are ignored.
        for (var index = lines.Length - 2; index >= (offset == 0 ? 0 : 1) ; index--)
        {
            var line = lines[index];
            if (line.Length > 2048) continue;
            var clean = line.Trim();
            if (dlt.Count < 200 && SafeModSignal(clean) is { } signal) dlt.Add(signal);
            if (errors.Count < MaxErrorsPerLog && SafeExcerpt(clean) is { } excerpt) errors.Add(excerpt);
        }
        errors.Reverse();
        return errors.ToArray();
    }

    private static string? SafeExcerpt(string line)
    {
        // Build output only from literals. No raw line, matched identifier, path
        // or arbitrary value can enter the preview or become part of the ZIP.
        if (SensitiveContext.IsMatch(line)) return null;
        var match = EnginePrefix.Match(line);
        var context = match.Success ? match.Groups[2].Value : line;
        bool Has(string literal) => context.Contains(literal, StringComparison.OrdinalIgnoreCase);
        if (Has("DXGI_ERROR_DEVICE_REMOVED")) return "[RenderSystem] DXGI_ERROR_DEVICE_REMOVED";
        if (Has("DXGI_ERROR_DEVICE_HUNG")) return "[RenderSystem] DXGI_ERROR_DEVICE_HUNG";
        if (Has("VK_ERROR_DEVICE_LOST")) return "[Vulkan] VK_ERROR_DEVICE_LOST";
        if (!ErrorWord.IsMatch(context)) return null;
        if ((match.Success || context.StartsWith("Unrecognized panel type", StringComparison.OrdinalIgnoreCase)) &&
            Has("unrecognized panel type"))
            return Has("PopupSettingsDropDown")
                ? "[Panorama] Unrecognized panel type: PopupSettingsDropDown"
                : "[Panorama] Unrecognized panel type: [已省略]";
        if (Has("panorama/layout/popups/popup_settings.xml") &&
            (Has("corrupt") || Has("failed") || Has("error")))
            return "[Panorama] 游戏设置布局读取失败: panorama/layout/popups/popup_settings.xml";
        if (match.Success || context.StartsWith("Exception code", StringComparison.OrdinalIgnoreCase))
        {
            if (Has("0x80000003")) return "[Engine] Exception 0x80000003 (breakpoint)";
            if (Has("0xc0000005")) return "[Engine] Exception 0xC0000005 (access violation)";
        }
        if (!match.Success) return null;
        return match.Groups[1].Value.ToLowerInvariant() switch
        {
            "engine" or "console" => "[Engine] 错误或断言: [详情已省略]",
            "panorama" => "[Panorama] 界面错误: [详情已省略]",
            "resourcesystem" => "[ResourceSystem] 资源读取错误: [详情已省略]",
            "vulkan" or "rendersystem" or "dx11" => "[RenderSystem] 渲染错误: [详情已省略]",
            "filesystem" => "[Filesystem] 文件访问错误: [详情已省略]",
            "vscript" => "[VScript] 脚本错误: [详情已省略]",
            "steamnetsockets" or "client" or "server" => "[Network] 客户端、服务器或网络错误: [详情已省略]",
            _ => null
        };
    }

    private static (List<DumpCandidate> Dumps, string Note) ScanDumps(string game, DateTime cutoff, CancellationToken cancellation)
    {
        var folder = Path.Combine(game, "game", "bin", "win64");
        var dumps = new List<DumpCandidate>();
        try
        {
            NoLinks(folder);
            var candidates = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                .Take(MaxDumpDirectoryEntries + 1).ToArray();
            if (candidates.Length > MaxDumpDirectoryEntries)
                return (dumps, "转储目录超过读取上限，本次未扫描原始转储。");
            var found = new List<(FileInfo File, string Type)>();
            foreach (var path in candidates)
            {
                var match = DumpName.Match(Path.GetFileName(path));
                if (!match.Success) continue;
                var entry = new FileInfo(path);
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LastWriteTimeUtc < cutoff) continue;
                found.Add((entry, match.Groups[1].Value.Equals("error", StringComparison.OrdinalIgnoreCase) ? "error" : "accessviolation"));
            }
            foreach (var (file, type) in found.Where(item => item.File.Length is > 4 and <= MaxDumpBytes)
                         .OrderByDescending(item => item.File.LastWriteTimeUtc)
                         .ThenBy(item => item.File.Name, StringComparer.OrdinalIgnoreCase)
                         .Take(MaxDumpCount))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using var stream = OpenDump(file.FullName);
                    if (stream.Length != file.Length) continue;
                    var visible = new GameDumpPreview($"Deadlock/原始内存转储/deadlock-{dumps.Count + 1}-{type}.mdmp",
                        stream.Length, file.LastWriteTimeUtc, type);
                    dumps.Add(new(visible, file.FullName, SHA256.HashData(stream)));
                }
                catch (Exception e) when (PathFailure(e)) { }
            }
            var note = dumps.Count == 0
                ? found.Count == 0 ? "未发现最近 7 天的 Deadlock 内存转储。" : "找到转储，但文件过大、不可读取或格式不符。"
                : found.Count > dumps.Count ? "只列出最近的可读取转储。最多 2 个，每个最多 16 MiB。" : "";
            return (dumps, note);
        }
        catch (Exception e) when (PathFailure(e)) { return (dumps, "游戏内存转储目录不可读取，已跳过。"); }
    }

    private static FileStream OpenDump(string path)
    {
        NoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 4 or > MaxDumpBytes) throw new InvalidDataException();
            Span<byte> header = stackalloc byte[4];
            stream.ReadExactly(header);
            if (!header.SequenceEqual("MDMP"u8)) throw new InvalidDataException();
            stream.Position = 0;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private static string? RecordedGame(string stateDirectory)
    {
        try
        {
            var record = Path.Combine(stateDirectory, "install-manifest.json");
            NoLinks(record);
            using var file = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is < 2 or > 1024 * 1024) return null;
            using var doc = JsonDocument.Parse(file);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("target", out var targetValue) ||
                targetValue.ValueKind != JsonValueKind.String || targetValue.GetString() is not { } target) return null;
            target = LocalPath(target);
            if (!VpkName.IsMatch(Path.GetFileName(target))) return null;
            var addons = Directory.GetParent(target);
            if (addons?.Name.Equals("addons", StringComparison.OrdinalIgnoreCase) != true ||
                addons.Parent?.Name.Equals("citadel", StringComparison.OrdinalIgnoreCase) != true ||
                addons.Parent.Parent?.Name.Equals("game", StringComparison.OrdinalIgnoreCase) != true) return null;
            NoLinks(addons.FullName);
            return ValidateGame(addons.Parent.Parent.Parent?.FullName);
        }
        catch (Exception e) when (PathFailure(e) || e is JsonException) { return null; }
    }

    private static string? ValidateGame(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            path = LocalPath(path);
            foreach (var marker in new[] { "game/citadel/gameinfo.gi", "game/citadel/pak01_dir.vpk", "game/bin/win64/deadlock.exe" })
            {
                var full = Path.Combine(path, marker);
                NoLinks(full);
                if (!File.Exists(full)) return null;
            }
            return path;
        }
        catch (Exception e) when (PathFailure(e)) { return null; }
    }

    internal static string LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("路径必须是本地绝对路径。");
        var full = Path.GetFullPath(path);
        if (Path.GetPathRoot(full)?.Length != 3 || full.AsSpan(2).Contains(':'))
            throw new IOException("日志导出仅支持本地磁盘目录。");
        return full;
    }

    internal static void NoLinks(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("日志路径包含链接。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static bool PathFailure(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
