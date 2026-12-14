using DeadlockTranslate.Setup;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;

if (args.Length != 2 || args[1] is not ("full" or "lite"))
    throw new ArgumentException("Pass the isolated published DeadlockTranslate.exe and full or lite.");

var executable = Path.GetFullPath(args[0]);
var runtime = Path.GetDirectoryName(executable)!;
var state = Path.Combine(Path.GetTempPath(), "dlt-first-setup-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(state);
var pairingPath = Path.Combine(state, "fixture-pairing.key");
var pairing = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
File.WriteAllText(pairingPath, pairing);
using var identity = WindowsIdentity.GetCurrent();
var scope = new Scope(Hash(identity.User!.Value), ScopeOf(state), ScopeOf(runtime));
var (httpPort, tlsPort) = AllocatePorts();
var origin = $"http://localhost:{httpPort}";
var control = $"/control/{pairing}";
using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
{
    BaseAddress = new Uri(origin),
    Timeout = TimeSpan.FromSeconds(10)
};
var passed = 0;
var cookie = "";
Process? backend = null;

try
{
    var absentState = Path.Combine(state, "invalid-instance");
    await Invoke(absentState, "--settings", "--first-setup", Guid.NewGuid().ToString("N"));
    Check(!Directory.Exists(absentState), "inactive CLI does not start a backend or create a profile");
    using var existing = new InstallerEvents();
    backend = Start(state, "--settings");
    await WaitForHealth();

    using var ordinary = await Request(HttpMethod.Post, control + "/session");
    var ordinaryUrl = (await Json(ordinary))["url"]!.GetValue<string>();
    using var ordinaryLogin = await Request(HttpMethod.Get, new Uri(ordinaryUrl).PathAndQuery);
    Check(ordinaryLogin.StatusCode == HttpStatusCode.Found && ordinaryLogin.Headers.Location?.OriginalString == "/", "ordinary settings still opens the root even while installer-shaped events exist");
    cookie = Cookie(ordinaryLogin);
    using var unadmitted = await Api(HttpMethod.Get, GuideApi(existing.Id));
    Check(unadmitted.StatusCode == HttpStatusCode.Gone, "named events alone cannot admit the browser guide");
    using var game = await Request(HttpMethod.Get, $"/in-game/{pairing}");
    Check(game.IsSuccessStatusCode && game.Headers.Location is null, "the in-game settings page never redirects into first setup");
    using var foreignHost = await Request(HttpMethod.Get, GuideApi(existing.Id), request => request.Headers.Host = "outside.invalid");
    Check(foreignHost.StatusCode == HttpStatusCode.Forbidden, "foreign Host is refused");

    using var wrongKey = await Admit(existing.Id, route: "/control/" + new string('0', 48) + "/first-setup");
    using var wrongScope = await Admit(existing.Id, requested: scope with { Runtime = "another-runtime" });
    using var browserOrigin = await Admit(existing.Id, configure: request => request.Headers.Add("Origin", origin));
    using var browserFetch = await Admit(existing.Id, configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
    using var noRequestHeader = await Admit(existing.Id, header: false);
    Check(wrongKey.StatusCode == HttpStatusCode.NotFound && wrongScope.StatusCode == HttpStatusCode.Conflict, "native start requires pairing and the matching user, profile, and runtime");
    Check(browserOrigin.StatusCode == HttpStatusCode.NotFound && browserFetch.StatusCode == HttpStatusCode.NotFound && noRequestHeader.StatusCode == HttpStatusCode.NotFound,
        "native start rejects web requests and calls without the request header");
    using var malformed = await Admit("../" + existing.Id);
    using var wrongCase = await Admit(new string('A', 32));
    var partialId = Guid.NewGuid().ToString("N");
    using var partial = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DLT-FirstSetup-{partialId}-completed");
    using var oneEvent = await Admit(partialId);
    using var preSkipped = new InstallerEvents();
    preSkipped.Skipped.Set();
    using var signaled = await Admit(preSkipped.Id);
    Check(new[] { malformed, wrongCase, oneEvent, signaled }.All(response => response.StatusCode == HttpStatusCode.Gone), "invalid IDs, partial events and already skipped sessions cannot start");

    await Invoke(state, "--settings", "--first-setup", existing.Id);
    Check(!backend.HasExited, "explicit installer CLI reuses the matching running backend");
    using var reused = await Admit(existing.Id);
    var reusedData = await Json(reused);
    Check(reused.IsSuccessStatusCode && reusedData["alreadyActive"]!.GetValue<bool>() && reusedData["url"] == null, "repeated admission does not open another browser");
    using var competitor = new InstallerEvents();
    using var busy = await Admit(competitor.Id);
    Check(busy.StatusCode == HttpStatusCode.Conflict, "another live ID cannot replace the active installer step");

    var setupPage = "/first-setup/" + existing.Id;
    using var oldStandalone = await Request(HttpMethod.Get, setupPage);
    using var anonymousApi = await Request(HttpMethod.Get, GuideApi(existing.Id).Replace("/api/", "/API/"));
    Check(oldStandalone.StatusCode == HttpStatusCode.NotFound && anonymousApi.StatusCode == HttpStatusCode.Unauthorized,
        "standalone form is gone and setup API requires the settings cookie");
    var grant = new Uri(ordinaryUrl + setupPage);
    using var wrongToken = await Request(HttpMethod.Get, $"/settings/{new string('0', 48)}{setupPage}");
    using var early = await Request(HttpMethod.Get, grant.PathAndQuery);
    Check(wrongToken.StatusCode == HttpStatusCode.NotFound && early.StatusCode == HttpStatusCode.Gone,
        "no automatic web tour before the native step finishes");
    using var page = await Api(HttpMethod.Get, "/");
    using var script = await Request(HttpMethod.Get, "/first-setup.js");
    using var styles = await Request(HttpMethod.Get, "/first-setup.css");
    var pageBody = await page.Content.ReadAsStringAsync();
    var setupToken = grant.Segments[2].TrimEnd('/');
    Check(page.IsSuccessStatusCode && script.IsSuccessStatusCode && styles.IsSuccessStatusCode &&
        pageBody.Contains("first-setup.js") && pageBody.Contains("first-setup.css") && !pageBody.Contains(setupToken),
        "the real settings page loads the tour assets without exposing a token");
    Check(page.Headers.GetValues("Referrer-Policy").Single() == "no-referrer" && page.Headers.CacheControl?.NoStore == true, "the guide disables caching and does not send a referrer");
    using var native = await FirstSetupClient.AttachAsync(state, runtime, pairingPath, existing.Id, tlsPort, CancellationToken.None);
    var nativeLanguages = await native.GetLanguagesAsync(CancellationToken.None);
    var nativeConfig = await native.GetConfigAsync(CancellationToken.None);
    Check(nativeLanguages.Count > 1 && nativeConfig["settings"] is JsonObject, "native wizard reads settings and languages over pinned local TLS");
    using var active = await Api(HttpMethod.Get, GuideApi(existing.Id));
    var flags = await Json(active);
    Check(flags["active"]!.GetValue<bool>() && flags["lite"]!.GetValue<bool>() == (args[1] == "lite"), "active metadata reports the running edition");

    using var config = await Api(HttpMethod.Get, "/api/config", guided: existing.Id);
    var before = await Json(config);
    var revision = before["revision"]!.GetValue<string>();
    var settings = before["settings"]!;
    settings["incomingSkipChinese"] = true;
    using var missingTag = await Api(HttpMethod.Put, "/api/config", settings, existing.Id);
    Check((int)missingTag.StatusCode == 428, "guided edits require a revision");
    var saved = await native.SaveAsync(settings.AsObject(), revision, CancellationToken.None);
    var savedRevision = saved["revision"]!.GetValue<string>();
    Check(savedRevision != revision, "the active guide saves through the ordinary settings API");

    try
    {
        await native.SaveAsync(settings.AsObject(), revision, CancellationToken.None);
        throw new InvalidOperationException("stale setup save was accepted");
    }
    catch (FirstSetupConflictException) { Check(true,"installer receives a distinct stale revision error"); }
    var sample = new { provider = "quality", text = "离线试译", direction = "incoming" };
    using var noRevision = await Api(HttpMethod.Post, "/api/test", sample, existing.Id);
    using var staleRevision = await Api(HttpMethod.Post, "/api/test", sample, existing.Id, revision);
    Check((int)noRevision.StatusCode == 428 && staleRevision.StatusCode == HttpStatusCode.Conflict, "guided test requires the latest settings revision before any provider call");
    const string localSample = "离线试译";
    using var localTest = await Api(HttpMethod.Post, "/api/test", new { provider = "fast", text = localSample, direction = "incoming" }, existing.Id, savedRevision);
    Check((await Json(localTest))["translation"]!.GetValue<string>() == localSample, "guided test uses the saved settings through the existing offline Chinese-skip path");

    using var foreignOrigin = await Api(HttpMethod.Post, GuideApi(existing.Id) + "/completed", new { }, requestOrigin: "https://outside.invalid");
    using var noAjaxHeader = await Api(HttpMethod.Post, GuideApi(existing.Id) + "/completed", new { }, header: false);
    Check(foreignOrigin.StatusCode == HttpStatusCode.Forbidden && noAjaxHeader.StatusCode == HttpStatusCode.Forbidden && !existing.Completed.WaitOne(0),
        "notifications require the settings Origin and custom header");
    var result = await native.TestAsync("fast", localSample, "incoming", savedRevision, CancellationToken.None);
    Check(result == localSample, "installer test uses the current revision and the normal translation API");
    using var completed = await Api(HttpMethod.Post, GuideApi(existing.Id) + "/completed", new { }, existing.Id);
    Check((await Json(completed))["ok"]!.GetValue<bool>() && existing.Completed.WaitOne(0) && !existing.Skipped.WaitOne(0), "completion signals only the installer's completed event");
    using var login = await Request(HttpMethod.Get, grant.PathAndQuery);
    Check(login.StatusCode == HttpStatusCode.Found && login.Headers.Location?.OriginalString == "/#first-setup",
        "the web handoff redirects to real settings after installation without retaining the token");
    cookie = Cookie(login);
    using var stale = await Api(HttpMethod.Put, "/api/config", settings, existing.Id, savedRevision);
    using var replay = await Api(HttpMethod.Post, GuideApi(existing.Id) + "/skipped", new { });
    using var oldPage = await Api(HttpMethod.Get, grant.PathAndQuery);
    Check(stale.StatusCode == HttpStatusCode.Gone && replay.StatusCode == HttpStatusCode.Gone && oldPage.StatusCode == HttpStatusCode.Gone, "completion retires the page, saves, and notifications");

    using var admitted = await Admit(competitor.Id);
    Check(!(await Json(admitted))["alreadyActive"]!.GetValue<bool>(), "a fresh installer step can replace a finished step");
    competitor.Skipped.Set();
    settings["incomingSkipChinese"] = false;
    using var afterSkip = await Api(HttpMethod.Put, "/api/config", settings, competitor.Id, savedRevision);
    using var afterSkipProbe = await Api(HttpMethod.Post, "/api/test", sample, competitor.Id, savedRevision);
    Check(afterSkip.StatusCode == HttpStatusCode.Gone && afterSkipProbe.StatusCode == HttpStatusCode.Gone, "installer skip immediately blocks stale browser saves and probes");

    string closedId;
    using (var closed = new InstallerEvents())
    {
        closedId = closed.Id;
        using var opened = await Admit(closedId);
        opened.EnsureSuccessStatusCode();
        using var beforeClosing = await Api(HttpMethod.Get, GuideApi(closedId));
        beforeClosing.EnsureSuccessStatusCode();
    }
    using var afterClose = await Api(HttpMethod.Get, GuideApi(closedId));
    Check(afterClose.StatusCode == HttpStatusCode.Gone, "closing the installer events revokes the page without an outstanding Bridge handle");
    using var racing = new InstallerEvents();
    using var racingAdmission = await Admit(racing.Id);
    racingAdmission.EnsureSuccessStatusCode();
    var outcomes = await Task.WhenAll(
        Api(HttpMethod.Post, GuideApi(racing.Id) + "/completed", new { }, racing.Id),
        Api(HttpMethod.Post, GuideApi(racing.Id) + "/skipped", new { }));
    using var raceComplete = outcomes[0];
    using var raceSkip = outcomes[1];
    Check(outcomes.Count(response => response.IsSuccessStatusCode) == 1 && outcomes.Count(response => response.StatusCode == HttpStatusCode.Gone) == 1 &&
        racing.Completed.WaitOne(0) != racing.Skipped.WaitOne(0), "concurrent browser actions can signal only one terminal event");
    using var normalSave = await Api(HttpMethod.Put, "/api/config", settings, revision: savedRevision);
    Check(normalSave.IsSuccessStatusCode, "ordinary settings can still save after the guide is retired");

    await Stop();
    using var fresh = new InstallerEvents();
    backend = Start(state, "--settings", "--first-setup", fresh.Id);
    await WaitForHealth();
    using var freshAdmission = await Admit(fresh.Id);
    var freshGrant = await Json(freshAdmission);
    Check(freshGrant["alreadyActive"]!.GetValue<bool>(), "initial standalone installer CLI admits first setup before a second request");
    using var newControl = await Request(HttpMethod.Post, control + "/session");
    var freshRoute = new Uri((await Json(newControl))["url"]!.GetValue<string>());
    using var freshLogin = await Request(HttpMethod.Get, freshRoute.PathAndQuery);
    cookie = Cookie(freshLogin);
    using var skipped = await Api(HttpMethod.Post, GuideApi(fresh.Id) + "/skipped", new { });
    Check((await Json(skipped))["ok"]!.GetValue<bool>() && fresh.Skipped.WaitOne(0) && !fresh.Completed.WaitOne(0), "browser skip signals only the installer's skipped event");
    using var skippedGrant = await Request(HttpMethod.Get, freshRoute.PathAndQuery+"/first-setup/"+fresh.Id);
    Check(skippedGrant.StatusCode==HttpStatusCode.Gone,"skip does not activate the browser tour");
    await Stop();

    var logs = string.Join('\n', Directory.EnumerateFiles(Path.Combine(state, "logs"), "*.jsonl").Select(File.ReadAllText));
    Check(!logs.Contains(ordinaryUrl) && !logs.Contains(setupToken) && !logs.Contains(existing.Id) && !logs.Contains(fresh.Id),
        "runtime logs contain neither settings tokens nor installer IDs");
    Console.WriteLine($"{args[1]} first setup passed {passed} checks.");
}
finally
{
    if (backend is not null)
    {
        if (!backend.HasExited) backend.Kill();
        await backend.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        backend.Dispose();
    }
}

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    passed++;
    Console.WriteLine("PASS " + message);
}

static string Hash(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
static string ScopeOf(string directory) => Hash(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant());
static string Cookie(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
static string GuideApi(string id) => "/api/first-setup/" + id;
static async Task<JsonNode> Json(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<JsonNode>())!;

Process Start(string profile, params string[] extra)
{
    var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = runtime };
    info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(state, "bundle-cache");
    foreach (var arg in new[] { "--no-shell", "--no-hotkey", "--data-dir", profile, "--pairing-file", pairingPath,
                           "--port", httpPort.ToString(), "--https-port", tlsPort.ToString() }.Concat(extra))
        info.ArgumentList.Add(arg);
    return Process.Start(info) ?? throw new InvalidOperationException("Could not start the fixture backend.");
}

async Task Invoke(string profile, params string[] extra)
{
    using var process = Start(profile, extra);
    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
    finally { if (!process.HasExited) process.Kill(); }
    if (process.ExitCode != 0) throw new InvalidOperationException("Fixture CLI did not exit successfully.");
}

async Task WaitForHealth()
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    while (true)
    {
        if (backend?.HasExited == true) throw new InvalidOperationException("Fixture backend exited before health was available.");
        try
        {
            using var ready = await http.GetAsync("/health", timeout.Token);
            if (ready.IsSuccessStatusCode) return;
        }
        catch (HttpRequestException) { }
        await Task.Delay(50, timeout.Token);
    }
}

async Task Stop()
{
    if (backend is null) return;
    using var stopped = await Api(HttpMethod.Post, "/api/stop");
    stopped.EnsureSuccessStatusCode();
    await backend.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    if (backend.ExitCode != 0) throw new InvalidOperationException("Fixture backend did not stop cleanly.");
    backend.Dispose();
    backend = null;
}

async Task<HttpResponseMessage> Request(HttpMethod method, string route, Action<HttpRequestMessage>? configure = null)
{
    using var request = new HttpRequestMessage(method, route);
    configure?.Invoke(request);
    return await http.SendAsync(request);
}

Task<HttpResponseMessage> Api(HttpMethod method, string route, object? body = null, string? guided = null,
    string? revision = null, string? requestOrigin = null, bool header = true) => Request(method, route, request =>
{
    request.Headers.Add("Cookie", cookie);
    if (method != HttpMethod.Get) request.Headers.Add("Origin", requestOrigin ?? origin);
    if (header) request.Headers.Add("X-DLT-Request", "1");
    if (guided is not null) request.Headers.Add("X-DLT-First-Setup", guided);
    if (revision is not null) request.Headers.Add("If-Match", '"' + revision + '"');
    if (body is not null) request.Content = JsonContent.Create(body);
});

Task<HttpResponseMessage> Admit(string id, Scope? requested = null, string? route = null,
    Action<HttpRequestMessage>? configure = null, bool header = true) => Request(HttpMethod.Post, route ?? control + "/first-setup", request =>
{
    if (header) request.Headers.Add("X-DLT-Request", "1");
    request.Content = JsonContent.Create(new { id, scope = requested ?? scope });
    configure?.Invoke(request);
});

static (int Http, int Tls) AllocatePorts()
{
    using var first = new TcpListener(IPAddress.Loopback, 0);
    using var second = new TcpListener(IPAddress.Loopback, 0);
    first.Start();
    second.Start();
    return (((IPEndPoint)first.LocalEndpoint).Port, ((IPEndPoint)second.LocalEndpoint).Port);
}

internal sealed record Scope(string Owner, string Data, string Runtime);

internal sealed class InstallerEvents : IDisposable
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public EventWaitHandle Completed { get; }
    public EventWaitHandle Skipped { get; }

    public InstallerEvents()
    {
        Completed = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DLT-FirstSetup-{Id}-completed");
        Skipped = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DLT-FirstSetup-{Id}-skipped");
    }

    public void Dispose()
    {
        Completed.Dispose();
        Skipped.Dispose();
    }
}
