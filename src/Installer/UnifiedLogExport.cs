using System.IO.Compression;
using System.Text;

namespace DeadlockTranslate.Setup;

internal sealed class UnifiedLogExport
{
    internal const string InstallerDirectory = "1-安装包日志/";
    internal const string RuntimeDirectory = "2-Mod运行日志/";
    internal const string GameDirectory = "3-游戏日志/";
    private readonly Dictionary<string, string> entries;
    private readonly GameLogSnapshot game;

    private UnifiedLogExport(Dictionary<string, string> entries, GameLogSnapshot game)
    {
        this.entries = entries;
        this.game = game;
    }

    internal IReadOnlyList<GameDumpPreview> Dumps => game.Dumps.Select(dump => dump.Visible).ToArray();
    internal string PreviewText => string.Join("\r\n\r\n", entries.Select(entry =>
        entry.Key.StartsWith(GameDirectory, StringComparison.Ordinal) ? entry.Key + "\r\n" + entry.Value : entry.Key))
        + "\r\n\r\n" + game.GameNote + "\r\n" + game.DumpNote;

    internal static UnifiedLogExport Capture(string state, string installerLogPath, string? gameDirectory,
        string sessionLog, string sessionEvents, string environment, DateTime utcNow)
    {
        state = GameLogSnapshot.LocalPath(state);
        GameLogSnapshot.NoLinks(state);
        var game = GameLogSnapshot.Capture(state, gameDirectory, utcNow, includeDumpPreview: true);
        var entries = new Dictionary<string, string>
        {
            [InstallerDirectory + "installer-session.log"] = SupplementalLogs.InstallerText(sessionLog),
            [InstallerDirectory + "installer-events.jsonl"] = SupplementalLogs.InstallerSession(sessionEvents),
            [InstallerDirectory + "environment.json"] = environment,
            [RuntimeDirectory + "process-state.json"] = SupplementalLogs.ProcessState()
        };
        foreach (var entry in SupplementalLogs.Installer(installerLogPath)) entries.Add(InstallerDirectory + entry.Key, entry.Value);
        foreach (var entry in SupplementalLogs.Runtime(state)) entries.Add(RuntimeDirectory + entry.Key, entry.Value);
        if (SupplementalLogs.Manifest(state) is { } manifest) entries.Add(RuntimeDirectory + "install-manifest.json", manifest);
        foreach (var entry in game.Supplemental) entries.Add(GameDirectory + entry.Key, entry.Value);
        foreach (var entry in game.Excerpts) entries.Add(GameDirectory + Path.GetFileName(entry.ArchiveName), entry.Text);
        return new(entries, game);
    }

    internal void WriteZip(string path, IReadOnlyList<string> selectedDumps)
    {
        var dumps = game.ConfirmDumps(selectedDumps);
        path = GameLogSnapshot.LocalPath(path);
        var directory = Path.GetDirectoryName(path)!;
        GameLogSnapshot.NoLinks(path);
        var temporary = Path.Combine(directory, ".DeadlockTranslate-logs-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                void Add(string name, string text)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                    writer.Write(text);
                }
                archive.CreateEntry(InstallerDirectory);
                archive.CreateEntry(RuntimeDirectory);
                archive.CreateEntry(GameDirectory);
                Add("README.txt", "本包包含预览所列的安装器事件、Mod 后台运行事件与筛选后的游戏日志。\n" +
                    (dumps.Count == 0 ? "未附加游戏内存转储。\n" : "已附加手动勾选的原始内存转储，可能包含账户、聊天和凭据。\n") +
                    game.GameNote + "\n" + game.DumpNote);
                foreach (var entry in entries) Add(entry.Key, entry.Value);
                foreach (var (entry, bytes) in dumps)
                {
                    using var stream = archive.CreateEntry(GameDirectory + entry.ArchiveName["Deadlock/".Length..], CompressionLevel.Fastest).Open();
                    stream.Write(bytes);
                }
            }
            GameLogSnapshot.NoLinks(path);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (GameLogSnapshot.PathFailure(e)) { }
        }
    }
}
