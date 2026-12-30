using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using DeadlockTranslate;

if (args.FirstOrDefault() == "exec")
{
    Environment.ExitCode = await CliProcessTests.Child(args);
    return;
}

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var folder = Path.Combine(root, "artifacts", "api-only", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("FAIL " + name);
    Console.WriteLine("PASS " + name); passed++;
}
await ProfileTests.Run(folder, Check);
await CliProcessTests.Run(folder, Check);
var legacy = new Settings
{
    CodexEnabled = true,
    CodexFallbackLlm = true,
    Mode = "smart",
    OutgoingMode = "auto",
    OutgoingFallbackFast = true,
    OutgoingHotkey = "Enter",
    BuildTextMode = "hybrid",
    IncomingTargetLanguage = "zh-Hans",
    OutgoingTargetLanguage = "en",
    OutgoingEnabled = true,
    Enabled = true,
    OutgoingEnglishCase = "normal",
    LlmBaseUrl = "https://api.deepseek.com",
    Model = "deepseek-flash",
    LlmThinkingEnabled = true,
    LlmStreaming = false,
    FastProvider = "bing",
    BilingualNames = false,
    OutgoingTimeoutSeconds = 18
};
File.WriteAllText(Path.Combine(folder, "settings.json"), JsonSerializer.Serialize(legacy, ConfigStore.Json));
var store = new ConfigStore(folder, apiOnly: true);
static bool Only(Settings s) => s.Mode == "quality" && s.OutgoingMode == "quality" && s.BuildTextMode == "quality" && !s.OutgoingFallbackFast;
Check(Only(store.Current), "stale smart, auto, hybrid and fallback never enable MT");
foreach (var mode in new[] { "fast", "smart", "quality", "hybrid" })
{
    store.Save(legacy with { Mode = mode, OutgoingMode = "fast", OutgoingFallbackFast = true, LlmKey = "synthetic-local-only" });
    Check(Only(store.Current) && store.Current.OutgoingHotkey == "Enter", "legacy config save " + mode);
}
Check(Only(new ConfigStore(folder).Current), "persisted config is compatible with a quality-only route");
Check(!ApiConfigurationDiagnostics.Inspect(store, new("azure", Key: "dummy")).Ready, "Azure probe disabled");
var settings = store.Current;
var terms = new Terms(folder, Path.Combine(root, "src", "Bridge", "data", "terms.json"), store);
using var mock = new MockProvider();
using var http = new HttpClient(mock);
using var tr = new Translators(store, terms, http);
ChatWarmup.Start(store);
Check(mock.Total == 0, "no startup provider preflight");
Check(tr.LocalIncoming("Let's get the urn together.", settings) == null, "local command is a hint only");
try { await tr.Fast("retreat", settings, default); throw new Exception("fast allowed"); } catch (InvalidOperationException) { Check(mock.Total == 0, "fast request blocked before network"); }
try { await tr.TranslateBuildFast(["lane one", "lane two"], settings, default); throw new Exception("fast build allowed"); } catch (InvalidOperationException) { Check(mock.Total == 0, "fast build blocked before network"); }
var platform = new OutgoingLanguageHotkeys(); platform.Configure(settings); platform.Session("match");
int cliCalls = 0;
bool failCli = false;
Task<string> Cli(string text, string directory, CancellationToken ct, int budget)
{
    Interlocked.Increment(ref cliCalls);
    ct.ThrowIfCancellationRequested();
    return failCli ? Task.FromException<string>(new InvalidOperationException("synthetic CLI unavailable")) : Task.FromResult("Wait for us.");
}
await using var outgoing = new OutgoingService(store, tr, sendKeys: platform) { TranslateWithCli = Cli };
long clock() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
async Task<OutgoingView> Send(int index, string text, bool precise = false)
{
    platform.Capture(index, clock(), preciseSend: precise, guarded: true);
    var input = new OutgoingInput("send-" + index, text, "team");
    outgoing.Exchange("match", [input], []); outgoing.Exchange("match", [input], []);
    for (int i = 0; i < 240; i++)
    {
        var r = outgoing.Recent.Single(x => x.Id == input.Id);
        if (r.State == "ready")
        {
            // Acknowledge the fake local queue before submitting a second synthetic line.
            outgoing.Exchange("match", [], [input.Id]); return r;
        }
        if (r.State == "failed") return r;
        await Task.Delay(10);
    }
    throw new TimeoutException();
}
mock.Reply = "Fall back right now!";
var sent = await Send(1, "先撤退");
Check(sent.State == "ready" && sent.SendText == mock.Reply && mock.Total == 1, "Enter command translated by one API request");
Check(mock.Thinking == "disabled", "Enter disables thinking in this job only");
Check(mock.RetreatIntent, "unchanged command and explicit retreat intent supplied to model, no duplicate gloss");
var same = await Send(2, "先撤退");
Check(same.State == "ready" && mock.Total == 1, "only successful model output reused");
mock.Reply = "等他们走过桥。";
await using (var engine = new JobEngine(store, tr))
{
    async Task<JobView> Receive(string id, string text)
    {
        engine.Exchange("session", [new Incoming(id, text, "team")], [id]);
        for (int i = 0; i < 250; i++)
        {
            var v = engine.Exchange("session", [], [id]).Single();
            if (v.Done) return v;
            await Task.Delay(10);
        }
        throw new TimeoutException();
    }
    var simple = await Receive("s", "cross the bridge");
    Check(simple.Stage == "quality" && simple.Text == mock.Reply && mock.Total == 2, "short incoming uses model without MT preview");
    Check(mock.Thinking == "enabled", "incoming model thinking unchanged");
    mock.Reply = "咱们一起运灵瓮。";
    var command = await Receive("c", "Let's get the urn together.");
    Check(command.Stage == "quality" && command.Text == mock.Reply && mock.Total == 3 && mock.HasHint, "known call supplied to model instead of local shortcut");
    mock.Reply = "他们绕后时先别动。";
    var complex = await Receive("l", "If they come around the back, hold on.");
    Check(complex.Stage == "quality" && mock.Total == 4, "complex incoming has no parallel machine translation");
    Check(cliCalls == 0, "Enter and incoming never invoke CLI");
    var manual = await Send(5, "先等我们一下", true);
    Check(manual.State == "ready" && manual.SendText == "Wait for us." && cliCalls == 1 && mock.Total == 4, "Ctrl+Enter selects CLI once and bypasses API");
    mock.Reply = "Group up by the truck.";
    failCli = true;
    var recovered = await Send(6, "到卡车边集合", true);
    Check(recovered.State == "ready" && recovered.SendText == mock.Reply && cliCalls == 2 && mock.Total == 5, "failed explicit CLI falls back to API once");
    var build = BuildTextProfile.Resolve(settings);
    Check(build.Mode == "quality" && BuildTextCache.Key("hint", build, true, "v1", "context") != BuildTextCache.Key("hint", build, false, "v1", "context"), "quality/legacy build caches isolated");
    var buildReply = await tr.TranslateBuildQuality(["Take this route"], "", build, default);
    Check(buildReply.Single() == "走这条路线" && mock.Total == 6, "build translation uses model batch");
    mock.Fail = true;
    var bad = await Receive("e", "take the other way");
    Check(bad.Text.Length == 0 && bad.Error != null && mock.Total == 7, "failed model has no free retry");
}
var failure = await Send(3, "这波先不走河道");
Check(failure.State == "failed" && string.IsNullOrEmpty(failure.SendText) && mock.Total == 8 && cliCalls == 2, "API failure cannot send an original or use MT");
var calls = mock.Total;
store.Save(store.Current with { LlmKey = "" });
var missing = await Send(4, "去桥下等队友");
Check(missing.State == "failed" && string.IsNullOrEmpty(missing.SendText) && mock.Total == calls, "no key fails closed");
Check(mock.BadEndpoint == 0 && mock.Valid == mock.Total, "only authenticated chat completions with unchanged model");
using (var guarded = new HttpClient(new ModelTranslationTransport(mock)))
{
    foreach (string host in new[] { "edge.microsoft.com", "www.bing.com", "CN.BING.COM", "bing.com.", "api.cognitive.microsofttranslator.com", "api.translator.azure.cn" })
    {
        try { await guarded.GetAsync("https://" + host + "/"); throw new Exception("legacy provider allowed"); }
        catch (InvalidOperationException e) { Check(e.Message == ConfigStore.DisabledTranslator && mock.Total == calls, "blocked host " + host); }
    }
}
Console.WriteLine($"TOTAL {passed} · authenticated model calls {mock.Valid} · balance checks {mock.Balance}");

class MockProvider : HttpMessageHandler
{
    public string? Thinking;
    public int Balance;
    public string Reply = "provider"; public bool Fail, HasHint, RetreatIntent; public int Total, Valid, BadEndpoint;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (req.Method == HttpMethod.Get && req.RequestUri!.AbsoluteUri == "https://api.deepseek.com/user/balance" &&
           req.Headers.Authorization?.Parameter == "synthetic-local-only")
        {
            Interlocked.Increment(ref Balance);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"0","granted_balance":"0","topped_up_balance":"0"}]}""", Encoding.UTF8, "application/json") };
        }
        Console.WriteLine($"mock {req.Method} {req.RequestUri?.Host} {req.RequestUri?.AbsolutePath}");
        Interlocked.Increment(ref Total);
        if (req.Method != HttpMethod.Post || req.RequestUri!.Host != "api.deepseek.com" ||
          !req.RequestUri.AbsolutePath.EndsWith("/chat/completions") ||
          req.Headers.Authorization?.Parameter != "synthetic-local-only")
        {
            Interlocked.Increment(ref BadEndpoint);
            throw new InvalidOperationException("unexpected non-model connection");
        }
        using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
        var doc = body.RootElement;
        Thinking = doc.TryGetProperty("thinking", out var think) ? think.GetProperty("type").GetString() : null;
        if (doc.GetProperty("model").GetString() != "deepseek-flash") throw new Exception("model changed");
        string prompt = doc.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
        using var content = JsonDocument.Parse(prompt);
        var batch = content.RootElement.TryGetProperty("items", out _);
        HasHint = !batch && content.RootElement.GetProperty("glossary").GetArrayLength() > 0;
        // INTENT.1 resolves actionable calls before the stock glossary. Require a retreat,
        // not just a non-empty hints array. Incoming requests still require the real glossary.
        RetreatIntent = !batch &&
          content.RootElement.GetProperty("current").GetString() == "先撤退" &&
          content.RootElement.TryGetProperty("intent", out var intent) && intent.GetArrayLength() == 1 &&
          intent[0].GetString()!.Contains("fall back", StringComparison.OrdinalIgnoreCase) &&
          doc.GetProperty("messages")[0].GetProperty("content").GetString()!.Contains("using intent first") &&
          !content.RootElement.GetProperty("glossary").EnumerateArray().Any(h => h.GetProperty("source").GetString() is "撤" or "先撤" or "撤退");
        Interlocked.Increment(ref Valid);
        var value = batch ? """[{"id":0,"translation":"走这条路线"}]""" : Reply;
        var response = new { choices = new[] { new { message = new { role = "assistant", content = value }, finish_reason = "stop" } } };
        return new(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json")
        };
    }
}
