using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeadlockTranslate;

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

static Dictionary<string,string> TextEntries(string path)
{
    using var archive = ZipFile.OpenRead(path);
    return archive.Entries.Where(entry => !entry.Name.EndsWith(".mdmp", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(entry => entry.FullName, entry =>
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        });
}

static string Proof(string html)
{
    var match = Regex.Match(html, "name=\"proof\" value=\"([a-f0-9]{64})\"");
    Check(match.Success, "confirmation token missing");
    return match.Groups[1].Value;
}

static Task<HttpResponseMessage> Submit(HttpClient client, string url, string key, string choice,
    bool text = false, string? dump = null, string? origin = null)
{
    var fields = new Dictionary<string,string> { ["proof"] = key, ["choice"] = choice };
    if (text) fields["gameText"] = "yes";
    if (dump != null) fields["dumps"] = dump;
    using var form = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
    form.Headers.Add("Origin", origin ?? new Uri(url).GetLeftPart(UriPartial.Authority));
    return client.SendAsync(form);
}

var fixture = Path.Combine(Path.GetTempPath(), "同频 日志预览 " + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
try
{
    var state = Path.Combine(fixture, "同频 数据");
    var root = Path.Combine(fixture, "游戏 目录");
    var citadel = Path.Combine(root, "game", "citadel");
    var bin = Path.Combine(root, "game", "bin", "win64");
    Directory.CreateDirectory(citadel);
    Directory.CreateDirectory(bin);
    Directory.CreateDirectory(Path.Combine(state, "logs"));
    File.WriteAllText(Path.Combine(citadel, "gameinfo.gi"), "synthetic");
    File.WriteAllText(Path.Combine(citadel, "pak01_dir.vpk"), "synthetic");
    File.WriteAllText(Path.Combine(bin, "deadlock.exe"), "synthetic");
    var console = Path.Combine(citadel, "console.log");
    var dump = Path.Combine(bin, "deadlock_synthetic_20260101_accessviolation.mdmp");
    var dumpBytes = "MDMPsynthetic-raw-only"u8.ToArray();
    File.WriteAllBytes(dump, dumpBytes);
    File.WriteAllBytes(Path.Combine(bin, "deadlock_synthetic_invalid_error.mdmp"), "unrelated fake bytes"u8.ToArray());
    var oldLog = Path.Combine(citadel, "console.log.1");
    File.WriteAllText(oldLog, "[Engine] Error older than window\n");
    File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-8));
    File.WriteAllLines(console, new[]
    {
        "[Panorama] Unrecognized panel type PopupSettingsDropDown. Synthetic private user",
        "[Panorama] Failed to load panorama/layout/popups/popup_settings.xml in X:\\Fixture\\Sensitive",
        "[Engine] assert: Exception code 0x80000003. Synthetic stack at X:\\Fixture\\Hidden",
        "[RenderSystem] DXGI_ERROR_DEVICE_REMOVED",
        "[ResourceSystem] Failed to load custom/path-meow.png",
        "[GameChat] chat: Synthetic-room-text Error Exception code 0x80000003",
        "[Engine] Error SteamId 00000000000 Steam-alias-fixture",
        "[Engine] fatal launch options +private-launch-fake",
        "[Panorama] error api_key=fakecredential",
        "[Client] command line failed -synthetic-option",
        "ERROR: name=synthetic-display-name <script>badfixture</script>"
    });
    var record = Path.Combine(state, "install-manifest.json");
    File.WriteAllText(record, JsonSerializer.Serialize(new { target = Path.Combine(citadel, "addons", "pak90_dir.vpk") }));
    File.WriteAllText(Path.Combine(state, "settings.json"), "synthetic personal settings excluded");
    File.WriteAllText(Path.Combine(state, "installer-status.json"), "[]");
    await using (var log = new DiagnosticLog(state))
    {
        log.Record("backend", LogKind.Started, new(Stage: "settings", Version: "0.1.2"));
        await log.FlushAsync();
    }

    var privateValues = new[]
    {
        "synthetic private user", "Fixture", "path-meow", "Synthetic-room-text", "Steam-alias-fixture", "private-launch-fake",
        "fakecredential", "synthetic-option", "synthetic-display-name", "badfixture", "synthetic-raw-only"
    };
    void PrivateValuesAbsent(string text)
    {
        Check(privateValues.All(value => !text.Contains(value, StringComparison.OrdinalIgnoreCase)), "a fixture secret was disclosed");
    }

    var snapshot = await GameLogExport.Capture(state, null, DateTime.UtcNow);
    Check(snapshot.Excerpts.Count == 1 && snapshot.Excerpts[0].Count == 5, "approved recent snippets or recent-window limits");
    Check(snapshot.Dumps.Count == 1 && snapshot.Dumps[0].Type == "accessviolation", "dump catalog and magic header");
    Check(snapshot.DiagnosticNames.Contains("同频诊断/logs/runtime-0.jsonl"), "structured diagnostics missing");
    var snippet = snapshot.Excerpts[0].Text;
    foreach (var needle in new[] { "PopupSettingsDropDown", "popup_settings.xml", "0x80000003", "DXGI_ERROR_DEVICE_REMOVED", "[ResourceSystem]" })
        Check(snippet.Contains(needle, StringComparison.Ordinal), "a safe error fragment is missing");
    PrivateValuesAbsent(snippet);
    var diagnostics = Path.Combine(state, "diagnostics");
    Check(!Directory.Exists(diagnostics), "preview created a diagnostics directory");

    async Task<string?> UsePreview(string choice, bool includeText, string? wantDump = null)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        var address = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? zip = null;
        var host = GameLogExportWindow.Show(state, root, stop.Token, url => address.TrySetResult(url), path => zip = path);
        var url = await address.Task.WaitAsync(stop.Token);
        Check(new Uri(url).Host == "127.0.0.1", "preview server did not bind to IPv4 loopback");
        using (var wrongHost = new HttpRequestMessage(HttpMethod.Get, url))
        {
            wrongHost.Headers.Host = "other.local";
            using var failed = await client.SendAsync(wrongHost);
            Check(failed.StatusCode == HttpStatusCode.NotFound, "incorrect Host was accepted");
        }
        using var page = await client.GetAsync(url);
        Check(page.IsSuccessStatusCode && page.Headers.CacheControl?.NoStore == true &&
            page.Headers.Contains("Content-Security-Policy"), "preview response was not private and uncached");
        var markup = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Check(markup.Contains("PopupSettingsDropDown") && markup.Contains("原始转储未经脱敏") &&
            markup.Contains("确认导出 ZIP") && !Regex.IsMatch(markup, "name=\"dumps\"[^>]*\\bchecked\\b"), "preview details or default dump selection");
        PrivateValuesAbsent(markup);
        var key = Proof(markup);
        using (var replay = await client.GetAsync(url))
            Check(replay.StatusCode == HttpStatusCode.Forbidden, "single-use preview URL reopened");
        using (var invalid = await Submit(client, url, key, "export", origin: "http://outside.test"))
            Check(invalid.StatusCode == HttpStatusCode.Forbidden, "cross-origin request accepted");
        using (var invalid = await Submit(client, url, new string('0', 64), "export"))
            Check(invalid.StatusCode == HttpStatusCode.Forbidden, "incorrect approval token accepted");
        var priorArchives = Directory.Exists(diagnostics) ? Directory.GetFiles(diagnostics, "*.zip").Length : 0;
        Check(zip == null, "preview or a rejected action exported a file");
        using var accepted = await Submit(client, url, key, choice, includeText, wantDump);
        var result = await accepted.Content.ReadAsStringAsync();
        await host.WaitAsync(stop.Token);
        if (choice == "cancel")
        {
            Check(result.Contains("已取消导出") && zip == null, "cancel response or reveal");
            Check((Directory.Exists(diagnostics) ? Directory.GetFiles(diagnostics, "*.zip").Length : 0) == priorArchives,
                "cancel left an archive on disk");
        }
        else Check(result.Contains("日志包已保存") && zip != null && File.Exists(zip), "confirmed export failed to save and reveal");
        return zip;
    }

    await UsePreview("cancel", false);
    var normal = await UsePreview("export", true);
    var entries = TextEntries(normal!);
    Check(entries[snapshot.Excerpts[0].ArchiveName] == snippet, "ZIP does not match preview");
    Check(entries["同频诊断/logs/runtime-0.jsonl"].Contains("Started"), "diagnostic event omitted");
    Check(entries.Keys.All(name => name != "settings.json" && !name.EndsWith("console.log", StringComparison.Ordinal)), "private or raw file name shipped");
    PrivateValuesAbsent(string.Join("\n", entries.Values));
    using (var archive = ZipFile.OpenRead(normal!))
        Check(archive.Entries.All(entry => !entry.FullName.EndsWith(".mdmp")), "raw dump selected by default");

    var dumpsOnly = await UsePreview("export", false, snapshot.Dumps[0].ArchiveName);
    using (var archive = ZipFile.OpenRead(dumpsOnly!))
    {
        using var stream = archive.GetEntry(snapshot.Dumps[0].ArchiveName)!.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        Check(memory.ToArray().SequenceEqual(dumpBytes), "explicit dump bytes did not match");
        Check(archive.GetEntry(snapshot.Excerpts[0].ArchiveName) == null, "unchecked excerpts exported");
    }

    File.AppendAllText(console, "[Engine] Error after approval preview\n");
    var frozen = TextEntries(snapshot.Export(true, []));
    Check(frozen[snapshot.Excerpts[0].ArchiveName] == snippet, "console updates entered prior preview");
    var originalWrite = File.GetLastWriteTimeUtc(dump);
    File.WriteAllBytes(dump, "MDMPsynthetic-raw-edited"u8.ToArray());
    File.SetLastWriteTimeUtc(dump, originalWrite);
    var previous = Directory.GetFiles(diagnostics).Length;
    var changedRejected = false;
    try { snapshot.Export(true, [snapshot.Dumps[0].ArchiveName]); }
    catch (IOException) { changedRejected = true; }
    Check(changedRejected && Directory.GetFiles(diagnostics).Length == previous, "changed dump was included or left a partial file");
    Check(!Directory.GetFiles(diagnostics, "*.tmp").Any(), "ZIP temporary file remained");

    var missingState = Path.Combine(fixture, "空白 同频");
    var noData = await GameLogExport.Capture(missingState, "X:relative", DateTime.UtcNow);
    Check(noData.GameNote.Contains("仅导出") && noData.Dumps.Count == 0 && !Directory.Exists(missingState), "missing-data preview");
    Check(TextEntries(noData.Export(false, [])).ContainsKey("同频诊断/status.json"), "translator-only export unavailable");
    File.WriteAllText(record, JsonSerializer.Serialize(new { target = Path.Combine(citadel, "outside", "pak90_dir.vpk") }));
    Check((await GameLogExport.Capture(state, "", DateTime.UtcNow)).Excerpts.Count == 0, "non-game record target accepted");

    var junction = Path.Combine(fixture, "游戏 链接");
    using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{root}\"")
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
    })!)
    {
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, "could not create the isolated fixture junction");
    }
    Check((await GameLogExport.Capture(state, junction, DateTime.UtcNow)).Excerpts.Count == 0, "linked game directory accepted");
    Directory.Delete(junction);

    var large = string.Join("\n", Enumerable.Repeat("[Engine] Failed to load internal resource", 165)) + "\n";
    File.WriteAllText(console, new string('p', 1024 * 1024) + "\n" + large);
    Check((await GameLogExport.Capture(state, root, DateTime.UtcNow)).Excerpts.Single().Count == 150, "excerpt line limit failed");

    // Run the real listener with an expired preview without writing any package.
    using (var stop = new CancellationTokenSource())
    {
        var address = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = GameLogExportWindow.Show(state, root, stop.Token, url => address.TrySetResult(url));
        var url = await address.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        try { await host; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var terminated = false;
        try { using var response = await client.GetAsync(url); }
        catch (HttpRequestException) { terminated = true; }
        Check(terminated, "closed preview left a listening process");
    }

    Console.WriteLine("Game log export fixtures passed.");
}
finally
{
    Directory.Delete(fixture, true);
}
