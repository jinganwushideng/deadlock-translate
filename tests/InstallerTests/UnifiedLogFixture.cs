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
        var child = new { action = "plan", script = "Configure-Steam.ps1", stage = "steam-uninstall-preview",
            outcome = "child-reported-failure", failureCode = "steam-no-game-record", elapsedMs = 451, exitCode = 1,
            probe = false, arguments = allSecrets, operationAt = DateTimeOffset.UtcNow };
        var failure = new { code = "file-locked", stage = "vpk-preflight", message = allSecrets, path = allSecrets, remedy = allSecrets,
            rollback = new[] { allSecrets }, nativeError = 32, hresult = "0x80070020", childProcess = child };
        object Ev(string kind, object data) => new { at = DateTimeOffset.UtcNow, kind, data };
        var digest = new string('a', 64);
        object[] events = [
            Ev("step-start", new { action = "plan", mode = "uninstall", game = allSecrets }),
            Ev("step-failed", new { action = "apply", elapsedMs = 10, failure }),
            Ev("optional-step-failed", new { action = "apply", failure }),
            Ev("preflight-failed", new { action = "plan", failure }),
            Ev("child-process", child),
            Ev("step-timeout", new { action = "plan", stage = child.stage, elapsedMs = 60210 }),
            Ev("reinstall-plan", new { kind = "reinstall-in-place", identity = "verified-runtime", recordState = "invalid", runtime = allSecrets }),
            Ev("integrity-report", new { gameVpk = new { state = "occupied", expectedHash = digest, actualHash = new string('b',64),
                target = allSecrets, requiresRepair = true }, runtimeIntegrity = new { healthy = false, pairingMatchesVpk = false,
                    issues = new[] { new { code = "hash-mismatch", file = allSecrets }, new { code = "private-chat-value", file = allSecrets } } },
                replacementOffered = true, exactCount = 1, candidateHash = digest }),
            Ev("step-failed", new { action = allSecrets, failure = new { code = "private-chat-value", stage = "private-chat-value", hresult = allSecrets } }),
            Ev("child-process", new { action = allSecrets, stage = allSecrets, script = allSecrets, outcome = allSecrets, failureCode = allSecrets }),
            Ev("integrity-report", new { gameVpk = new { state = "private-chat-value", actualHash = allSecrets }, candidateHash = allSecrets }),
            Ev("update-cache-cleanup", new { removed = 2, bytes = 3000, deferred = 1, path = allSecrets })
        ];
        File.WriteAllLines(Path.Combine(fixture, "installer-events.jsonl"), events.Select(item=>JsonSerializer.Serialize(item)));
        UnifiedLogExport Capture() => UnifiedLogExport.Capture(state, installer, null, session,
            JsonSerializer.Serialize(new { events }), "{}", DateTime.UtcNow);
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
            foreach (var name in new[] { "installer-events-history.jsonl", "installer-events.jsonl" })
            {
                var text = Entry(UnifiedLogExport.InstallerDirectory + name);
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line=>JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
                Check(lines.Length==events.Length && lines[0].GetProperty("mode").GetString()=="uninstall", name+" keeps the reviewed mode");
                foreach (var line in lines[1..4])
                {
                    var detail = line.GetProperty("failure");
                    Check(detail.GetProperty("code").GetString()=="file-locked" && detail.GetProperty("stage").GetString()=="vpk-preflight" &&
                        detail.GetProperty("nativeError").GetInt32()==32 && detail.GetProperty("hresult").GetString()=="0x80070020" &&
                        detail.GetProperty("rollbackIssues").GetInt32()==1 && detail.GetProperty("childProcess").GetProperty("script").GetString()==child.script,
                        name+" keeps structured failures and omits raw details");
                }
                Check(lines[4].GetProperty("script").GetString()==child.script && lines[4].GetProperty("stage").GetString()==child.stage &&
                    lines[4].GetProperty("failureCode").GetString()==child.failureCode && lines[4].GetProperty("outcome").GetString()==child.outcome &&
                    lines[5].GetProperty("stage").GetString()==child.stage, name+" preserves child and timeout attribution");
                var reinstall = lines[6].GetProperty("reinstall");
                var vpk = lines[7].GetProperty("gameVpk");
                Check(reinstall.GetProperty("identity").GetString()=="verified-runtime" && reinstall.GetProperty("kind").GetString()=="reinstall-in-place" &&
                    reinstall.GetProperty("recordState").GetString()=="invalid" && vpk.GetProperty("state").GetString()=="occupied" &&
                    !vpk.GetProperty("hashesMatch").GetBoolean() && vpk.GetProperty("candidateHashPrefix").GetString()==digest[..16] &&
                    vpk.GetProperty("replacementOffered").GetBoolean() && !text.Contains(digest) &&
                    lines[7].GetProperty("runtimeIntegrity").GetProperty("issueCodes").GetArrayLength()==1,
                    name+" preserves reinstall and VPK evidence with short digest prefixes only");
                Check(lines[8].GetProperty("failure").GetProperty("code").ValueKind==JsonValueKind.Null &&
                    lines[9].GetProperty("script").ValueKind==JsonValueKind.Null && lines[10].GetProperty("gameVpk").GetProperty("actualHashPrefix").ValueKind==JsonValueKind.Null &&
                    lines[11].GetProperty("removed").GetInt32()==2, name+" rejects unknown fields and keeps cleanup counters");
            }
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
                using var linkProcess = System.Diagnostics.Process.Start(start)!;
                linkProcess.WaitForExit();
                Check(linkProcess.ExitCode == 0 && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint), "created isolated junction");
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
