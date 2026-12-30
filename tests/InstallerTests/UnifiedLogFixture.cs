using System.IO.Compression;
using System.Text.Json;
using DeadlockTranslate.Setup;

internal static class UnifiedLogFixture
{
    internal static void Run(string fixture)
    {
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            Console.WriteLine("PASS " + message);
        }

        Directory.CreateDirectory(fixture);
        var state = Path.Combine(fixture, "状态");
        var game = Path.Combine(fixture, "游戏");
        var citadel = Path.Combine(game, "game", "citadel");
        var addons = Path.Combine(citadel, "addons");
        var bin = Path.Combine(game, "game", "bin", "win64");
        var logs = Path.Combine(state, "logs");
        var installer = Path.Combine(fixture, "installer.log");
        Directory.CreateDirectory(addons);
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(citadel, "gameinfo.gi"), "SearchPaths\n{\n  Game citadel/addons\n}\n");
        File.WriteAllText(Path.Combine(citadel, "pak01_dir.vpk"), "game fixture");
        File.WriteAllText(Path.Combine(addons, "pak90_dir.vpk"), "addon fixture");
        File.WriteAllText(Path.Combine(bin, "deadlock.exe"), "game fixture");
        var dumpFile = Path.Combine(bin, "deadlock_fixture_error.mdmp");
        File.WriteAllText(dumpFile, "MDMPraw-dump-private-value");
        var secrets = new[] { @"C:\Users\YOUR_USER\secret", "76561198765432100", "203.0.113.173", "sk-" + new string('X', 24),
            "ecafe002ecafe002ecafe002ecafe002", "private-chat-value", "+private-launch-value", "raw-dump-private-value" };
        var allSecrets = string.Join(" ", secrets.Take(secrets.Length - 1));
        var console = Path.Combine(citadel, "console.log");
        File.WriteAllLines(console,
        [
            "[DLT] bridge response error (no message content logged)",
            "[DLT] console payload " + allSecrets,
            "[Panorama] Unrecognized panel type PopupSettingsDropDown " + allSecrets,
            "[Engine] error say_team " + allSecrets,
            "[Engine] error launch options " + allSecrets
        ]);
        var runtime = Path.Combine(logs, "runtime-current.jsonl");
        File.WriteAllText(runtime, JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, component = "backend", @event = "Started",
            data = new { elapsedMs = 11, message = allSecrets, token = allSecrets } }) + "\n");
        File.WriteAllText(Path.Combine(state, "settings.json"), allSecrets);
        File.WriteAllText(Path.Combine(state, "install-manifest.json"), JsonSerializer.Serialize(new
        {
            target = Path.Combine(addons, "pak90_dir.vpk"), version = "0.7.7", runtimeFolder = allSecrets,
            gameinfoBefore = allSecrets, gameinfoChanged = true
        }));
        var session = $"2026-12-17 12:00:00.000 +08:00  {allSecrets}\n";
        File.WriteAllText(installer, session);
        var ev = new { at = DateTimeOffset.UtcNow, kind = "step-failed", data = new { action = "install", elapsedMs = 10, message = allSecrets } };
        File.WriteAllText(Path.Combine(fixture, "installer-events.jsonl"), JsonSerializer.Serialize(ev) + "\n");
        UnifiedLogExport Capture() => UnifiedLogExport.Capture(state, installer, null, session,
            JsonSerializer.Serialize(new { events = new[] { ev } }), "{}", DateTime.UtcNow);
        File.Move(console, console + ".saved");
        Check(Capture().PreviewText.Contains("-condebug") && !File.Exists(console),
            "missing game logs explain how to enable logging without creating a file");
        File.Move(console + ".saved", console);
        File.SetLastWriteTimeUtc(console, DateTime.UtcNow.AddDays(-8));
        Check(Capture().PreviewText.Contains("超过 7 天未更新") && Capture().PreviewText.Contains("-condebug"),
            "expired console logs explain how to get current game logs");
        File.SetLastWriteTimeUtc(console, DateTime.UtcNow);
        var bundle = Capture();
        Check(!bundle.PreviewText.Contains("-condebug"), "current game logs do not ask to reconfigure Steam");
        var output = Path.Combine(fixture, "unified.zip");
        Check(!File.Exists(output) && bundle.Dumps.Count == 1 && bundle.PreviewText.Contains("PopupSettingsDropDown"),
            "preview is read-only and lists game text and eligible dumps");
        bundle.WriteZip(output, []);
        using (var zip = ZipFile.OpenRead(output))
        {
            string Entry(string name)
            {
                using var input = new StreamReader(zip.GetEntry(name)!.Open());
                return input.ReadToEnd();
            }
            Check(new[] { UnifiedLogExport.InstallerDirectory, UnifiedLogExport.RuntimeDirectory, UnifiedLogExport.GameDirectory }
                .All(name => zip.GetEntry(name) != null), "all three folders in ZIP");
            Check(Entry(UnifiedLogExport.GameDirectory + "dlt-mod-console.log").Contains("[DLT] bridge response error"),
                "known DLT console message retained");
            Check(Entry(UnifiedLogExport.GameDirectory + "mod-install-state.json").Contains("pak90_dir.vpk"),
                "safe package metadata retained");
            using var metadata = JsonDocument.Parse(Entry(UnifiedLogExport.GameDirectory + "mod-install-state.json"));
            Check(metadata.RootElement.GetProperty("searchPaths").GetProperty("addons").GetBoolean(), "known addons search path detected");
            Check(Entry(UnifiedLogExport.RuntimeDirectory + "logs/runtime-current.jsonl").Contains("Started"), "runtime metadata retained");
            Check(Entry(UnifiedLogExport.InstallerDirectory + "installer-events-history.jsonl").Contains("step-failed"), "installer event retained");
            Check(Entry(UnifiedLogExport.GameDirectory + "console.log.errors.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1,
                "chat and launch lines suppressed");
            Check(!zip.Entries.Any(entry => entry.Name.EndsWith(".mdmp")), "default archive excludes raw dumps");
            Check(zip.Entries.All(entry => secrets.All(secret => !Entry(entry.FullName).Contains(secret, StringComparison.OrdinalIgnoreCase))),
                "no path, Steam ID, IP, API key, pairing code, chat, launch option or dump content disclosed");
        }
        File.WriteAllText(dumpFile, "MDMPother-dump-private-value");
        try
        {
            bundle.WriteZip(Path.Combine(fixture, "tampered.zip"), [bundle.Dumps[0].ArchiveName]);
            throw new InvalidOperationException("changed dump was accepted");
        }
        catch (IOException) { }
        Check(!File.Exists(Path.Combine(fixture, "tampered.zip")), "changed opted-in dump leaves no archive");

        var linkType = "symbolic links";
        try
        {
            foreach (var entry in new[] { console, runtime })
            {
                File.Move(entry, entry + ".original");
                try { File.CreateSymbolicLink(entry, entry + ".original"); }
                catch { File.Move(entry + ".original", entry); throw; }
            }
        }
        catch (IOException e) when (OperatingSystem.IsWindows() && (e.HResult & 0xffff) == 1314)
        {
            // With no file symlink privilege, exercise the reparse guard on each parent instead.
            linkType = "parent junctions";
            foreach (var dir in new[] { citadel, logs })
            {
                var target = dir + "-external";
                Directory.Move(dir, target);
                var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
                start.Environment["DLT_LINK_FIXTURE"] = dir;
                start.Environment["DLT_TARGET_FIXTURE"] = target;
                foreach (var arg in new[]{"-NoProfile", "-NonInteractive", "-Command",
                    "New-Item -ItemType Junction -Path $env:DLT_LINK_FIXTURE -Target $env:DLT_TARGET_FIXTURE -ErrorAction Stop | Out-Null"})
                    start.ArgumentList.Add(arg);
                using var child = System.Diagnostics.Process.Start(start)!;
                child.WaitForExit();
                Check(child.ExitCode == 0 && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint), "created isolated junction");
            }
            Check(File.Exists(console) && File.Exists(runtime), "fixture files readable through junctions");
        }
        var linked = Capture();
        linked.WriteZip(Path.Combine(fixture, "link-check.zip"), []);
        using var linkedZip = ZipFile.OpenRead(Path.Combine(fixture, "link-check.zip"));
        Check(linkedZip.GetEntry(UnifiedLogExport.GameDirectory + "dlt-mod-console.log") == null &&
              linkedZip.GetEntry(UnifiedLogExport.RuntimeDirectory + "logs/runtime-current.jsonl") == null,
            $"console and runtime {linkType} rejected");
    }
}
