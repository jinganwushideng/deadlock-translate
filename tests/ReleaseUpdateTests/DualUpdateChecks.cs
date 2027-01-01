using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DeadlockTranslate;

internal static class DualUpdateChecks
{
    internal static async Task Run(string root)
    {
        async Task Route(string test, RoutingFixture fixture, string[] attempts, string final, bool lite = false)
        {
            var folder = Path.Combine(root, test);
            using var updates = new ReleaseUpdates(folder, lite ? "0.1.2" : "0.7.6.2", fixture, lite: lite);
            await updates.StartDownloadAfterCheck(default);
            updates.StartDownload();
            var status = await WaitDownload(updates);
            Assert(status.Download == final && fixture.Attempts.SequenceEqual(attempts), test);
            Assert(fixture.Ranges.All(range => range == 2 || range == ReleaseUpdates.SpeedSampleBytes), "sample requests stay within 1 MiB");
            var cache = Directory.EnumerateFiles(folder, "state.json", SearchOption.AllDirectories).Single();
            Assert(!File.ReadAllText(cache).Contains("fixtureSignature", StringComparison.Ordinal), "signed URLs are absent from version cache");
            if (final == "ready") {
                var package = Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories).Single();
                Assert(package.EndsWith(fixture.InstallerName, StringComparison.Ordinal) &&
                    File.ReadAllText(package + ".sha256") == RoutingFixture.ExpectedHash, "ready package matches edition and trusted SHA-256");
                updates.StartDownload();
                await WaitDownload(updates);
                Assert(fixture.Attempts.SequenceEqual(attempts), "verified same-version package is reused");
            } else {
                Assert(status.DownloadError?.Contains("网盘", StringComparison.Ordinal) == true &&
                    !Directory.EnumerateFiles(folder, "*.part", SearchOption.AllDirectories).Any(), "failure removes partial and offers manual links");
            }
        }

        await Route("GitHub wins the real sample", new() { CnbDelay = 160 }, ["github"], "ready");
        await Route("CNB wins the real sample for Lite", new(lite: true) { GitHubDelay = 160 }, ["cnb"], "ready", lite: true);
        await Route("CNB failure retries the exact GitHub version", new() { GitHubDelay = 160, CnbBroken = true }, ["cnb", "github"], "ready");
        await Route("GitHub fails checksum and switches to CNB", new() { CnbDelay = 160, GitHubBroken = true }, ["github", "cnb"], "ready");
        await Route("both downloads fail", new() { CnbDelay = 160, GitHubBroken = true, CnbBroken = true }, ["github", "cnb"], "failed");
        await Route("GitHub API limit still allows its exact matching asset", new() { GitHubLimited = true, CnbDelay = 160 }, ["github"], "ready");
        await Route("slow reachable GitHub still downloads", new() { CnbMissing = true, GitHubDelay = 2300 }, ["github"], "ready");
        var unsafeRedirect = new RoutingFixture { UnsafeCnb = true };
        await Route("CNB rejects unapproved CDN paths", unsafeRedirect, ["github"], "ready");
        Assert(unsafeRedirect.UntrustedRequests == 0, "unsafe redirect is never followed");

        using (var conflict = new ReleaseUpdates(Path.Combine(root, "conflict"), "0.7.6.2",
            new RoutingFixture { CnbDifferentDigest = true, GitHubOmitsDigest = true })) {
            await conflict.StartDownloadAfterCheck(default);
            var status = await WaitDownload(conflict);
            Assert(status is { Available: false, Download: "failed" } && status.DownloadError?.Contains("不一致") == true,
                "conflicting same-version digests prevent downloads and future launch");
            Assert(!Directory.EnumerateFiles(Path.Combine(root, "conflict"), "*.exe", SearchOption.AllDirectories).Any(),
                "conflicting version does not publish a package");
        }

        using (var cnbOnly = new ReleaseUpdates(Path.Combine(root, "unpublished"), "0.7.6.2",
            new RoutingFixture { CnbUnpublished = true, GitHubMissing = true })) {
            var status = await cnbOnly.Check(false, default);
            Assert(!status.Available && status.Version == null, "raw version ahead of the release assets cannot advertise an update");
        }

        using (var lite = new ReleaseUpdates(Path.Combine(root, "lite-split"), "0.1.2",
            new RoutingFixture(lite: true) { GitHubMissing = true }, lite: true)) {
            var status = await lite.Check(false, default);
            Assert(status.Version == "0.1.2.1" && lite.CnbDownloadPage.EndsWith("/tag/lite-v0.1.2.1", StringComparison.Ordinal) &&
                lite.BaiduDownloadUrl.EndsWith("5bt0tbzCMjH1QTmMHX27YUw", StringComparison.Ordinal) &&
                lite.QuarkDownloadUrl.EndsWith("117199cfb0ee", StringComparison.Ordinal), "Lite reads only liteVersion and its own links");
        }
        Assert(ReleaseUpdates.ReadBaiduFolders(System.Text.Encoding.UTF8.GetBytes(Fixture.BaiduFolder("deadlock翻译精简版 1.2.1"))) == null,
            "ordinary Lite folder text cannot imply version 1.2.1");
        Assert(!ReleaseUpdates.IsPublicUpdatePage(ReleaseUpdates.CnbReleases+"/tag/lite-v0.1.2.1?token=test"), "published manual URL allowlist rejects query injection");
        await CheckExitPrompt(root);
        await CheckConsentedHandoff(root);
    }

    private static async Task CheckConsentedHandoff(string root)
    {
        foreach (bool lite in new[] { false, true })
        foreach (string scenario in new[] { "in-game", "busy", "denied", "cancel", "restart", "changed-version",
            "missing-record", "cancel-retry", "changed-cache" }) {
            var label = (lite ? "Lite " : "Full ") + scenario;
            var state = Path.Combine(root, "consent-" + lite + "-" + scenario);
            Directory.CreateDirectory(state);
            if (scenario != "missing-record") File.WriteAllText(Path.Combine(state, "install-manifest.json"), "{}");
            // No cached release digest. The final check must also retain the
            // digest fetched from the release server during this download.
            var fixture = new RoutingFixture(lite) { GitHubOmitsDigest = true, CnbMissing = true };
            using var updates = new ReleaseUpdates(state, lite ? "0.1.2" : "0.7.6.2", fixture, lite: lite);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ct = timeout.Token;
            var version = (await updates.Check(false, ct)).Version!;
            var confirmed = scenario == "changed-version" ? "0.0.9" : version;
            var dialog = new Dialog { Choice = new(true, false) };
            var starts = new List<ProcessStartInfo>();
            int attempts = 0, polls = 0, resumed = 0;
            bool Playing()
            {
                if (scenario is "cancel" or "changed-cache") return Volatile.Read(ref resumed) == 0;
                // Simulate a restart immediately after the final file hash and
                // another poll observing it before the next stable exit.
                return scenario == "restart" && ++polls is 3 or 4;
            }
            void Launch(ProcessStartInfo process)
            {
                attempts++;
                if (scenario == "denied") throw new System.ComponentModel.Win32Exception(5);
                if (attempts == 1 && scenario is "busy" or "cancel-retry") {
                    if (scenario == "cancel-retry") updates.CancelDownload();
                    throw new System.ComponentModel.Win32Exception(32);
                }
                starts.Add(process);
            }
            if (!updates.QueueUpdate(state, ct, Playing, Launch, confirmed))
                throw new Exception("unexpected rejection: " + label);
            if (scenario is "cancel" or "changed-cache") {
                while (updates.QueuedStatus?.State is "checking" or "downloading") await Task.Delay(10, ct);
                if (updates.QueuedStatus?.State != "waiting") throw new Exception("not waiting: " + label);
                if (scenario == "cancel") updates.CancelDownload();
                else {
                    var path = Directory.EnumerateFiles(state, fixture.InstallerName, SearchOption.AllDirectories).Single();
                    var bytes = File.ReadAllBytes(path);
                    bytes[2] ^= 1;
                    File.WriteAllBytes(path, bytes);
                    File.WriteAllText(path + ".sha256", Convert.ToHexString(SHA256.HashData(bytes)));
                }
                Volatile.Write(ref resumed, 1);
            }
            await updates.WaitForQueuedHandoff().WaitAsync(ct);
            await ExitUpdatePrompt.Run(updates, state, ct, dialog, () => true, () => false, Launch,
                _ => throw new InvalidOperationException("unregistered recovery launch"));
            Assert(dialog.Questions == 0, label + " never asks again after in-game consent");
            if (scenario is "in-game" or "busy" or "restart") {
                Assert(dialog.Failures == 0 && updates.QueuedInstallerLaunched &&
                    attempts == (scenario == "busy" ? 2 : 1) && starts.Count == 1 &&
                    (scenario != "restart" || polls >= 7) && starts[0].CreateNoWindow && !starts[0].UseShellExecute,
                    label + " launches once and only after a stable exit");
            } else if (scenario is "cancel" or "cancel-retry") {
                Assert(starts.Count == 0 && updates.QueuedStatus?.State == "cancelled" && dialog.Failures == 0,
                    label + " stops before launch without an error dialog");
            } else {
                Assert(starts.Count == 0 && attempts == (scenario == "denied" ? 1 : 0) &&
                    updates.QueuedStatus is { State: "failed" } failure && failure.Version == confirmed &&
                    dialog.Failures == 1 && !dialog.Opened &&
                    (scenario is not ("missing-record" or "changed-version") || fixture.Attempts.IsEmpty),
                    label + " prevents launch and reports the failure at exit");
            }
        }
    }

    private static async Task<UpdateStatus> WaitDownload(ReleaseUpdates updates)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true) {
            var status = updates.Status();
            if (status.Download != "downloading") return status;
            await Task.Delay(15, timeout.Token);
        }
    }

    private static async Task CheckExitPrompt(string root)
    {
        var installedRoot = Path.Combine(root, "exit-installed");
        Directory.CreateDirectory(installedRoot);
        File.WriteAllText(Path.Combine(installedRoot, "install-manifest.json"), "{}");
        var fixture = new RoutingFixture { GitHubDelay = 160 };
        var clock = DateTimeOffset.UtcNow;
        using var updates = new ReleaseUpdates(Path.Combine(root, "exit-updates"), "0.7.6.2", fixture, () => clock,
            exitReminderRoot: installedRoot);
        await updates.Check(false, default);
        var dialog = new Dialog();
        var starts = new List<ProcessStartInfo>();
        async Task Run(bool online = true, bool gameRunning = false) =>
            await ExitUpdatePrompt.Run(updates, installedRoot, default, dialog, () => online, () => gameRunning, starts.Add);
        await Run(online: false);
        await Run(gameRunning: true);
        updates.SetAutomatic(false);
        await Run();
        Assert(dialog.Questions == 0 && starts.Count == 0, "offline, game running, and automatic checks disabled skip exit prompt");
        using (var current = new ReleaseUpdates(Path.Combine(root, "exit-current"), "0.7.6.3", new RoutingFixture())) {
            await current.Check(false, default);
            await ExitUpdatePrompt.Run(current, installedRoot, default, dialog, () => true, () => false, starts.Add);
            Assert(dialog.Questions == 0, "same installed version exits normally without a prompt");
        }
        updates.SetAutomatic(true);
        dialog.Choice = new(false, true);
        await Run();
        Assert(dialog.Questions == 1 && !updates.Status().ExitReminderEnabled && fixture.Attempts.IsEmpty,
            "decline never installs and can persistently disable exit reminders");
        using (var lite = new ReleaseUpdates(Path.Combine(root, "exit-lite-profile"), "0.1.2", lite: true, exitReminderRoot: installedRoot)) {
            Assert(!lite.Status().ExitReminderEnabled && lite.Status().Automatic, "exit reminder preference is shared and independent of daily preference");
            lite.SetExitReminder(true);
        }
        dialog.Choice = new(true, false);
        long tick = 0;
        bool running = true;
        var playing = ReleaseUpdates.StableGameCheck(() => running, clock: () => tick);
        Assert(playing(), "playing blocks the queued installer");
        running = false;
        Assert(playing(), "a brief absence is not an exit");
        tick = 9_999;
        Assert(playing(), "the updater keeps the entire restart grace period");
        running = true;
        Assert(playing(), "a restart resets the grace period");
        running = false;
        tick = 10_000;
        Assert(playing(), "grace starts again after a restart");
        tick = 20_000;
        Assert(!playing(), "ten seconds of stable absence releases the installer");

        bool restarted = false;
        dialog.OnAsk = () => restarted = true;
        await ExitUpdatePrompt.Run(updates, installedRoot, default, dialog, () => true, () => restarted, starts.Add);
        Assert(starts.Count == 0 && fixture.Attempts.IsEmpty, "restart during consent cancels without downloading");
        dialog.OnAsk = null;
        clock = clock.AddMinutes(11);
        var before = fixture.GitHubChecks;
        await Run();
        Assert(fixture.GitHubChecks == before + 1 && dialog.ShownVersion == "0.7.6.3" && dialog.Failures == 0 &&
            starts.Count == 1 && starts[0].ArgumentList[0] == "--queued-update" &&
            !starts[0].UseShellExecute && starts[0].CreateNoWindow && string.IsNullOrEmpty(starts[0].Verb),
            "consent only launches the verified background worker without a browser, wizard or elevation request");
        await Run();
        Assert(dialog.Questions == 3 && starts.Count == 1, "installer handoff suppresses additional prompts and launches");

        foreach (bool lite in new[] { false, true }) {
            var state = Path.Combine(root, "failure-" + lite);
            Directory.CreateDirectory(state);
            File.WriteAllText(Path.Combine(state, "install-manifest.json"), "{}");
            var old = Path.Combine(state, ReleaseUpdates.InstallerStem(lite) + "-registered.exe");
            File.WriteAllText(old, "MZ-registered");
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(old)));
            using (var busy = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.None)) {
                var waiting = ReleaseUpdates.OpenInstallerForVerification(old, default);
                Assert(!waiting.IsCompleted, "short sharing violations on an installer are retried");
                busy.Dispose();
                await using var ready = await waiting;
                Assert(ready.Length == 13, "retry opens the same package for verification");
            }
            using (var busy = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.None))
            using (var cancel = new CancellationTokenSource()) {
                var waiting = ReleaseUpdates.OpenInstallerForVerification(old, cancel.Token);
                cancel.Cancel();
                try { (await waiting).Dispose(); throw new Exception("lock retry ignored cancellation"); }
                catch (OperationCanceledException) { Assert(true, "cancellation interrupts verification while a file is busy"); }
            }
            File.WriteAllText(Path.Combine(state, "installer-source.json"),
                JsonSerializer.Serialize(new { path = old, sha256 = hash, buildId = "fixture" }));
            var transport = new RoutingFixture(lite) { GitHubBroken = true, CnbBroken = true };
            using var service = new ReleaseUpdates(state, lite ? "0.1.2" : "0.7.6.2", transport,
                lite: lite, buildId: "fixture");
            await service.Check(false, default);
            var failures = new Dialog { Choice = new(true, false) };
            var installs = new List<ProcessStartInfo>();
            var recoveries = new List<ProcessStartInfo>();
            async Task Attempt(bool inGame = false, bool online = true) =>
                await ExitUpdatePrompt.Run(service, state, default, failures, () => online,
                    () => inGame, installs.Add, recoveries.Add);
            if (lite) {
                service.QueueUpdate(state, default, () => true, installs.Add);
                await service.WaitForQueuedHandoff().WaitAsync(TimeSpan.FromSeconds(10));
                await Attempt(inGame: true);
                Assert(failures.Failures == 0 && recoveries.Count == 0, "failed in-game download never interrupts play");
            }
            await Attempt(online: !lite);
            Assert(failures.Questions == (lite ? 0 : 1) && failures.Failures == 1 && failures.Opened &&
                installs.Count == 0 && recoveries.Count == 1 && recoveries[0].FileName == old &&
                recoveries[0].ArgumentList.SequenceEqual(["--update-recovery"]),
                "a failed transfer opens only the verified local recovery UI and reports the failure even offline");
            File.AppendAllText(old, "changed");
            Assert(!await service.TryOpenRecoveryInstaller(() => false, recoveries.Add, default) &&
                recoveries.Count == 1, "a modified previous installer is never opened for recovery");
            failures.Retry = true;
            transport.GitHubBroken = false;
            await Attempt();
            Assert(!failures.Opened && failures.Failures == 2 && recoveries.Count == 1 && installs.Count == 1 &&
                installs.Single().ArgumentList[0] == "--queued-update", "retry after a missing recovery EXE uses the confirmed version");
        }
    }

    private static void Assert(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    private sealed class Dialog : IExitUpdateDialog
    {
        public int Questions, Failures;
        public bool Opened, Retry;
        public Action? OnAsk;
        public ExitUpdateChoice Choice = new(false, false);
        public string? ShownVersion;
        public Task<ExitUpdateChoice> Ask(UpdateStatus status, Func<bool> gameRunning, CancellationToken ct)
        {
            Questions++;
            ShownVersion = status.Version;
            OnAsk?.Invoke();
            return Task.FromResult(Choice);
        }
        public Task<bool> ShowFailure(string error, bool recoveryOpened, Func<bool> gameRunning, CancellationToken ct)
        {
            if (gameRunning() || string.IsNullOrWhiteSpace(error)) throw new InvalidOperationException("invalid error window");
            Failures++;
            Opened = recoveryOpened;
            var retry = Retry;
            Retry = false;
            return Task.FromResult(retry);
        }
    }

    private sealed class RoutingFixture(bool lite = false) : HttpMessageHandler
    {
        private const string Version = "0.7.6.3";
        private const string LiteVersion = "0.1.2.1";
        private static readonly byte[] Package = CreatePackage();
        internal static readonly string ExpectedHash = Convert.ToHexString(SHA256.HashData(Package)).ToLowerInvariant();
        private string EditionVersion => lite ? LiteVersion : Version;
        private string Tag => (lite ? "lite-v" : "v") + EditionVersion;
        public string InstallerName => $"DeadlockTranslate{(lite ? "-Lite" : "")}-Setup-{EditionVersion}.exe";
        public int GitHubDelay, CnbDelay, GitHubChecks, UntrustedRequests;
        public bool GitHubBroken, CnbBroken, GitHubLimited, GitHubMissing, CnbMissing, CnbUnpublished, UnsafeCnb,
            CnbDifferentDigest, GitHubOmitsDigest;
        public ConcurrentQueue<string> Attempts { get; } = new();
        public ConcurrentQueue<long> Ranges { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var github = uri.Host == "github.com";
            var canonicalCnb = uri.Host == "cnb.cool";
            var url = $"{ReleaseUpdates.GitHubReleases}/download/{Tag}/{InstallerName}";
            var sum = ExpectedHash + "  " + InstallerName + "\n";
            if (uri.Host == "api.github.com") {
                Interlocked.Increment(ref GitHubChecks);
                if (GitHubLimited) return new(HttpStatusCode.TooManyRequests);
                if (GitHubMissing) return new(HttpStatusCode.NotFound);
                var json = JsonSerializer.Serialize(new { tag_name = Tag, draft = false, prerelease = false,
                    assets = new object[] {
                        new { name = InstallerName, browser_download_url = url, size = Package.Length,
                            digest = GitHubOmitsDigest ? null : "sha256:"+ExpectedHash },
                        new { name = InstallerName+".sha256", browser_download_url = url+".sha256", size = sum.Length }
                    }
                });
                return Text(lite ? "[" + json + "]" : json);
            }
            if (canonicalCnb && uri.AbsolutePath.EndsWith("version.json", StringComparison.Ordinal))
                return CnbMissing ? new(HttpStatusCode.NotFound) : Text(JsonSerializer.Serialize(new {
                    version = CnbUnpublished ? "0.7.6.4" : Version, liteVersion = LiteVersion
                }));
            if (canonicalCnb) {
                var expected = $"{ReleaseUpdates.CnbReleases}/download/{Tag}/{InstallerName}";
                if (CnbMissing || uri.AbsoluteUri != expected && uri.AbsoluteUri != expected + ".sha256") return new(HttpStatusCode.NotFound);
                var file = uri.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal) ? "checksum" : "package";
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(UnsafeCnb ? "https://asset.cnb.cool/untrusted/" + file
                    : "https://asset.cnb.cool/assets/r/" + file + "?fixtureSignature=do-not-store") } };
            }
            if (!github && (uri.Host != "asset.cnb.cool" || !uri.AbsolutePath.StartsWith("/assets/r/", StringComparison.Ordinal))) {
                if (uri.Host == "asset.cnb.cool") Interlocked.Increment(ref UntrustedRequests);
                return new(HttpStatusCode.NotFound);
            }
            if (github && uri.AbsoluteUri != url && uri.AbsoluteUri != url + ".sha256") return new(HttpStatusCode.NotFound);
            if (uri.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal) || uri.AbsolutePath.EndsWith("/checksum", StringComparison.Ordinal))
                return Text(!github && CnbDifferentDigest ? new string('0', 64) + "  " + InstallerName + "\n" : sum);
            if (request.Headers.Range?.Ranges.FirstOrDefault()?.To is long end) {
                Ranges.Enqueue(end + 1);
                if (end > 1) await Task.Delay(github ? GitHubDelay : CnbDelay, ct);
                return new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(Package, 0, (int)end + 1) {
                    Headers = { ContentRange = new ContentRangeHeaderValue(0, end, Package.Length) } } };
            }
            Attempts.Enqueue(github ? "github" : "cnb");
            if (github && GitHubBroken) {
                var corrupt = Package.ToArray();
                corrupt[2] = 0xec;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt) };
            }
            if (!github && CnbBroken) return new(HttpStatusCode.Forbidden);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Package) };
        }

        private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

        private static byte[] CreatePackage()
        {
            var bytes = new byte[ReleaseUpdates.SpeedSampleBytes + 32];
            bytes[0] = (byte)'M';
            bytes[1] = (byte)'Z';
            return bytes;
        }
    }
}
