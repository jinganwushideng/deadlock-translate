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
        async Task Run(bool online = true, bool gameRunning = false, bool manualOnly = false) =>
            await ExitUpdatePrompt.Run(updates, installedRoot, default, dialog, () => online, () => gameRunning, starts.Add, manualOnly);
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
        await Run(manualOnly: true);
        Assert(dialog.ManualPage == updates.CnbDownloadPage && fixture.Attempts.IsEmpty && starts.Count == 0,
            "compatibility mode opens a release page without queuing an installer");
        clock = clock.AddMinutes(11);
        var before = fixture.GitHubChecks;
        await Run();
        Assert(fixture.GitHubChecks == before + 1 && dialog.ShownVersion == "0.7.6.3" && dialog.Progress == 1 &&
            starts.Count == 1 && starts[0].ArgumentList[0] == "--queued-update", "normal exit refreshes an older cache and only consent installs the prompted version");
        await Run();
        Assert(dialog.Questions == 3 && starts.Count == 1, "installer handoff suppresses additional prompts and launches");
    }

    private static void Assert(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    private sealed class Dialog : IExitUpdateDialog
    {
        public int Questions, Progress;
        public ExitUpdateChoice Choice = new(false, false);
        public string? ShownVersion, ManualPage;

        public Task<ExitUpdateChoice> Ask(UpdateStatus status, bool manualOnly, Func<bool> gameRunning, CancellationToken ct)
        {
            Questions++;
            ShownVersion = status.Version;
            return Task.FromResult(Choice);
        }
        public async Task ShowProgress(Task handoff, Action cancel, CancellationToken ct)
        {
            Progress++;
            await handoff;
        }
        public Task ShowFailure(string error, string quark, string baidu, CancellationToken ct) => throw new InvalidOperationException(error);
        public Task OpenManual(string page, string alternate, CancellationToken ct)
        {
            ManualPage = page;
            return Task.CompletedTask;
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
