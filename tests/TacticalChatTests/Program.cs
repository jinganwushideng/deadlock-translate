using DeadlockTranslate;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/tactical-chat/" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(folder);
var defaults = ChatTestGlossary.Resolve(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../")), folder);
int passed = 0;
void Check(bool value, string name) { if (!value) throw new Exception("FAIL " + name); Console.WriteLine("PASS " + name); passed++; }
var store = new ConfigStore(folder);
var s = store.Current with
{
    Mode = "smart",
    OutgoingHotkey = "Enter",
    OutgoingMode = "auto",
    OutgoingTargetLanguage = "en",
    IncomingTargetLanguage = "zh-Hans",
    BilingualNames = false,
    FastProvider = "azure",
    AzureKey = "offline-azure-fixture",
    OutgoingEnglishCase = "normal",
    LlmKey = "offline-fixture",
    LlmBaseUrl = "https://fixture.invalid/v1",
    Model = "fixture",
    OutgoingTimeoutSeconds = 18
};
store.Save(s); s = store.Current;
Check(new ConfigStore(folder).Current.Mode == "smart" && s.OutgoingHotkey == "Enter", "round trip smart and Enter");
var terms = new Terms(folder, defaults, store);
var expectedTerms = JsonSerializer.Deserialize<Term[]>(File.ReadAllBytes(defaults), ConfigStore.Json)!;
Check(expectedTerms.Length > 0 && terms.Count == expectedTerms.Length && terms.All.ToHashSet().SetEquals(expectedTerms),
      "selected default glossary loaded without dropping or changing any entries");
if (Path.GetFileName(defaults) != "fixture-defaults.json")
    Check(terms.Count > 1000, "full game glossary loaded");
using var mock = new Counter();
using var http = new HttpClient(mock);
using var t = new Translators(store, terms, http);
string? Local(string value) => t.LocalIncoming(value, s);
async Task<string> Send(string text) => await t.TranslateOutgoing(text, s, true, default);
Check(TacticalChat.Count > 7000, "expanded keys " + TacticalChat.Count);
Check(Local("Let's get the urn together.") == "一起运灵瓮", "urn is an objective");
Check(Local("LET’S GET THE URN TOGETHER!") == "一起运灵瓮", "curly apostrophe and emphasis");
Check(Local("Three enemies are pushing the left lane.") == "3个敌人在推左路", "lane, number and direction");
Check(Local("Save your ult for the next fight.") == "留大招打下一波", "ultimate call");
Check(Local("Seven is missing")?.Contains("消失") == true, "hero disappearance");
Check(Local("Abrams no ult")?.Contains("没大招") == true, "hero cooldown");
Check(Local("buy counterspell")?.Contains("法术反制") == true, "item directive");
Check(Local("I respawn in 23s.") == "我还要23秒复活", "arbitrary second counter");
Check(await Send("别开，等我大") == "Don't engage yet, wait for my ult.", "negated instruction");
Check(await Send("现在开团") == "Engage now!", "positive instruction");
Check(await Send("蓝牛没大") == "Abrams has no ult.", "hero shorthand");
Check(await Send("我还有17秒复活") == "I respawn in 17s.", "numeric precision");
Check(await Send("买法术反制") == "Buy Counterspell.", "local item name");
Check(await Send("对面掉两个，打中立") == "Two down, let's do Mid Boss.", "Mid Boss");
Check(await Send("我带线，你们拖一下") == "I'll split push, just stall.", "split push");
Check(await Send("他残了，能杀") == "He's low, we can kill him.", "low health");
Check(await Send("别送了，等复活") == "Stop feeding, wait for respawns.", "respawn call");
Check(mock.Calls == 0, "all commands offline");
foreach (var sample in new[] { "先别现在开团", "别开，等我大吗？", "等我1 2秒", "他没大才怪", "开团?", "蓝牛没大但是有闪", "他们三个人在左路还是右路", "🚫现在开团", "我2.5秒复活", "我-1秒复活", "我0秒复活", "我181秒复活", "集火无人知道的英雄" })
    Check(terms.Tactical(sample, true, s) == null, "skip partial / ambiguous " + sample);
Check(terms.Tactical("wait 10s?", false, s) == null, "questions do not become commands");
Check(terms.Tactical("don't wait 5s", false, s) == null, "retain extra negation");
Check(terms.Tactical("蓝牛没大", true, s with { DisabledTermSources = ["蓝牛"] }) == null, "blocked alias");
Check(terms.Tactical("我大还有17秒", true, s with { OutgoingTargetLanguage = "ja" }) == null, "English destination only");
Check(terms.Tactical("I'm going left lane", false, s with { IncomingTargetLanguage = "ja" }) == null, "Simplified Chinese destination only");
Check(terms.Tactical("现在开团", true, s with { Mode = "fast" }) == null, "old mode intact");
Check(!TacticalChat.Simple("Wait until he flanks") && !TacticalChat.Simple("Go there?") && TacticalChat.Simple("clear this wave"), "smart classifier");
var watch = Stopwatch.StartNew();
for (int i = 0; i < 1000; i++) { if (await Send("蓝牛没大") != "Abrams has no ult.") throw new Exception("alias"); }
Console.WriteLine($"BENCH 1000 local alias lookups {watch.Elapsed.TotalMilliseconds:F2} ms");
var cts = new CancellationTokenSource();
cts.Cancel(); try { await t.TranslateOutgoing("现在开团", s, true, cts.Token); throw new Exception("cancel"); } catch (OperationCanceledException) { Check(true, "cancelled call stays cancelled"); }
var same = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Send("试试这句离线测试用的话")));
Check(mock.Calls == 1 && same.All(x => x == "synthetic fast"), "one request for 6 consumers");
Check(await Send("试试这句离线测试用的话") == "synthetic fast" && mock.Calls == 1, "outgoing cache hit");
terms.Save(terms.All.Append(new Term("my unique offline ping", "只在此测试出现", "", "phrase")).ToArray());
Check(await Send("试试这句离线测试用的话") == "synthetic fast" && mock.Calls == 2, "glossary revision invalidates cache");
Check(Local("my unique offline ping") == "只在此测试出现", "custom glossary first");
var ctx = new HotkeyContext(true, true, true, true, false, false); var key = HotkeyChord.ParseSend("Enter"); var codex = HotkeyChord.ParseSend("Enter");
foreach (var flags in new[] { 0, 1 })
{
    var keys = new HotkeyState();
    HotkeyDecision Key(bool down, bool composing) => keys.Process(key, codex, true, 13, 28, flags, down, !down, ctx with { Composing = composing });
    Check(Key(true, true).Action == HotkeyAction.Pass, "candidate Enter goes to IME");
    Check(Key(true, false).Action == HotkeyAction.Pass, "repeat cannot steal candidate release");
    Check(Key(false, false).Action == HotkeyAction.Pass && Key(true, false).Action == HotkeyAction.Trigger, "next confirmed draft can send");
    Check(Key(false, false).Action == HotkeyAction.Suppress, "matching release consumed");
    keys.Seed(KeyModifiers.LeftControl);
    Check(Key(true, true).Action == HotkeyAction.Pass, "Ctrl cannot force a partial candidate"); Key(false, false);
    Check(Key(true, false).Codex, "precision after commit"); Key(false, false);
    keys.Seed(KeyModifiers.LeftShift); Check(Key(true, false).Action == HotkeyAction.Pass, "manual Shift Enter"); Key(false, false);
}
if (OperatingSystem.IsWindows())
{
    using var ime = new ImeCandidateGuard(() => 0); Check(ime.Available, "WinEvent registration");
}
var route = new OutgoingLanguageHotkeys(); route.Configure(s); route.Session("match");
route.Capture(1, 1000, preciseSend: true, guarded: true);
route.Capture(2, 1020, guarded: true);
route.Capture(3, 1030, 2, 9);
var list = route.Pending("match", 0, 1040);
Check(list.Length == 3 && list[0].Precise && list[0].Guarded && list[1].Guarded && !list[1].Precise && !list[2].Guarded, "distinct precision / plain / hint");
Check(route.ClaimCodex("match", "send-1", 1050) && !route.ClaimCodex("match", "send-1", 1051) && !route.ClaimCodex("match", "send-2", 1051), "one-time route");
foreach (var mode in new[] { "smart", "hybrid", "fast", "quality" })
{
    store.Save(s with { Mode = mode });
    var fake = new Fake(); await using var engine = new JobEngine(store, fake);
    async Task<JobView> Poll(string id, string text, bool first = false)
    {
        var until = Environment.TickCount64 + 3000;
        var result = engine.Exchange("test", [new Incoming(id, text, "demo", "team")], [id]).First();
        while (!result.Done && (!first || result.Text.Length == 0) && Environment.TickCount64 < until)
        {
            await Task.Delay(3); result = engine.Exchange("test", [], [id]).Single();
        }
        return result;
    }
    var a = await Poll("q", "clear this wave");
    Check(a.Done && fake.Normal == (mode == "quality" ? 0 : 1) && fake.Slow == (mode is "quality" or "hybrid" ? 1 : 0), mode + " routing");
    if (mode != "smart") continue;
    Check((await Poll("b", "clear this wave")).Done && fake.Normal == 1, "receive cache");
    var early = await Poll("c", "If he ults, wait until the fight is over", true);
    Check(early.Stage == "fast" && !early.Done, "preview precedes quality");
    var late = await Poll("c", "If he ults, wait until the fight is over");
    Check(late.Done && late.Stage == "quality" && late.Revision == 2 && fake.Slow == 1 && fake.Normal == 2, "upgrade once and dedup");
    fake.FailFast = true;
    var fallback = await Poll("d", "take this camp");
    Check(fallback.Done && fallback.Text == "precise" && fake.Slow == 2, "failure escalates once");
    fake.FailFast = false; fake.FailQuality = true;
    var partial = await Poll("e", "If they turn back, we can still live.");
    Check(partial.Done && partial.Text == "quick" && partial.Error == null && fake.Slow == 3, "quality failure retains preview");
    fake.FailFast = true;
    var fail = await Poll("f", "check lane again");
    Check(fail.Done && fail.Text == "" && fail.Error != null && fake.Slow == 4, "both fail, no paid retry");
    fake.FailFast = false;
    var first = engine.Exchange("test", [new Incoming("g", "If the fight starts do not go in")], ["g"]);
    engine.Exchange("next", [], []); await Task.Delay(150);
    Check(engine.Exchange("test", [], ["g"]).Length == 0 && engine.Scheduling.Unfinished == 0, "retired session does not leak");
}
store.Save(s with { LlmKey = "" });
var noKey = new Fake(); await using (var engine = new JobEngine(store, noKey))
{
    engine.Exchange("anonymous", [new Incoming("z", "If they come back hold our base")], ["z"]); await Task.Delay(100);
    Check(noKey.Normal == 1 && noKey.Slow == 0, "no model request without a key");
}

// Legacy profiles continue to use the user's own provider. Initializing
// the new indexes must never preflight a translation service.
var prior = mock.Calls;
ChatWarmup.Start(store);
Check(ChatWarmup.Status(store) == null && mock.Calls == prior, "no network warmup in standard profiles");
store.Save(s with { ModelOnly = true });
ChatWarmup.Start(store);
for (int i = 0; i < 200; i++)
{
    var status = JsonSerializer.Serialize(ChatWarmup.Status(store));
    if (status.Contains("loaded")) break;
    await Task.Delay(20);
}
Check(JsonSerializer.Serialize(ChatWarmup.Status(store)).Contains("loaded") && mock.Calls == prior,
    "local warmup loads the embedded index without a provider call");
Console.WriteLine($"TOTAL {passed}");
class Fake : ITranslator
{
    public int Normal, Slow; public bool FailFast, FailQuality;
    public Task<string> Fast(string text, Settings config, CancellationToken ct) { Interlocked.Increment(ref Normal); return FailFast ? Task.FromException<string>(new HttpRequestException()) : Task.FromResult("quick"); }
    public async Task<string> Quality(string text, string[] context, Settings config, CancellationToken ct) { Interlocked.Increment(ref Slow); await Task.Delay(90, ct); if (FailQuality) throw new HttpRequestException(); return "precise"; }
}
class Counter : HttpMessageHandler
{
    public int Calls;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (req.RequestUri!.Host != "api.cognitive.microsofttranslator.com" ||
            !req.Headers.TryGetValues("Ocp-Apim-Subscription-Key", out var keys) || keys.Single() != "offline-azure-fixture")
            throw new Exception("unexpected provider");
        Interlocked.Increment(ref Calls); await Task.Delay(45, ct);
        return new(HttpStatusCode.OK) { Content = new StringContent("""[{"translations":[{"text":"synthetic fast"}]}]""") };
    }
}
