using System.IO.Compression;

namespace DeadlockTranslate;

internal sealed class GameLogExport
{
    private readonly string stateDirectory;
    private readonly Dictionary<string,string> diagnostics;
    private readonly GameLogSnapshot snapshot;
    internal IReadOnlyList<GameErrorExcerpt> Excerpts { get; }
    internal IReadOnlyList<GameDumpPreview> Dumps { get; }
    internal IReadOnlyList<string> DiagnosticNames { get; }
    internal string GameNote { get; }
    internal string DumpNote { get; }
    internal IReadOnlyDictionary<string, string> Supplemental => snapshot.Supplemental;

    private GameLogExport(string stateDirectory, Dictionary<string,string> diagnostics, GameLogSnapshot snapshot)
    {
        this.stateDirectory = stateDirectory;
        this.diagnostics = diagnostics;
        this.snapshot = snapshot;
        Excerpts = snapshot.Excerpts.AsReadOnly();
        Dumps = snapshot.Dumps.Select(item => item.Visible).ToArray();
        DiagnosticNames = diagnostics.Keys.Select(name => "同频诊断/" + name).ToArray();
        GameNote = snapshot.GameNote;
        DumpNote = snapshot.DumpNote;
    }

    internal static async Task<GameLogExport> Capture(string stateDirectory, string? explicitGame, DateTime utcNow,
        CancellationToken cancellation = default)
    {
        stateDirectory = GameLogSnapshot.LocalPath(stateDirectory);
        GameLogSnapshot.NoLinks(stateDirectory);
        // No call to Record: snapshotting leaves the runtime log and settings untouched.
        await using var log = new DiagnosticLog(stateDirectory);
        var diagnostic = await DiagnosticExport.Capture(stateDirectory, log, new { phase = "game-log-preview" }, null, cancellation, includeSupplementalLogs: false);
        return new(stateDirectory, diagnostic, GameLogSnapshot.Capture(stateDirectory, explicitGame, utcNow, true, cancellation));
    }

    internal string Export(bool includeGameText, IReadOnlyList<string> selectedDumps)
    {
        var confirmedDumps = snapshot.ConfirmDumps(selectedDumps);
        var directory = Path.Combine(stateDirectory, "diagnostics");
        GameLogSnapshot.NoLinks(directory);
        Directory.CreateDirectory(directory);
        GameLogSnapshot.NoLinks(directory);
        var name = "DeadlockTranslate-game-logs-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..12];
        var output = Path.Combine(directory, name + ".zip");
        var temporary = Path.Combine(directory, name + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                const string overview = "同频日志来自脱敏结构化诊断。Deadlock 控制台文件只保留已经预览的错误片段。\n";
                DiagnosticExport.WriteEntry(zip, "导出说明.txt", overview + (confirmedDumps.Count > 0
                    ? "本包含手动选中的原始游戏内存转储，转储可能保留账户、聊天、凭据和其他内存数据。请谨慎分享。\n"
                    : "本包未包含原始内存转储。\n"));
                foreach (var entry in diagnostics) DiagnosticExport.WriteEntry(zip, "同频诊断/" + entry.Key, entry.Value);
                if (includeGameText)
                {
                    foreach (var entry in Excerpts) DiagnosticExport.WriteEntry(zip, entry.ArchiveName, entry.Text);
                    foreach (var entry in Supplemental) DiagnosticExport.WriteEntry(zip, "Deadlock/" + entry.Key, entry.Value);
                }
                foreach (var (entry, bytes) in confirmedDumps)
                {
                    using var stream = zip.CreateEntry(entry.ArchiveName, CompressionLevel.Fastest).Open();
                    stream.Write(bytes);
                }
            }
            GameLogSnapshot.NoLinks(directory);
            File.Move(temporary, output);
            return output;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (GameLogSnapshot.PathFailure(e)) { }
        }
    }

}
