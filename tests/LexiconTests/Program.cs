using System.Text;
using System.Text.Json;
using System.Net;
using DeadlockTranslate;
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var folder = Directory.CreateDirectory(Path.Combine(root, "artifacts", "lexicon", Guid.NewGuid().ToString("N"))).FullName;
var settings = new Settings { Mode = "quality", OutgoingMode = "quality", OutgoingFallbackFast = false, OutgoingHotkey = "Enter", BuildTextMode = "quality", IncomingTargetLanguage = "zh-Hans", OutgoingTargetLanguage = "en", OutgoingEnabled = true, Enabled = true, OutgoingEnglishCase = "normal", LlmBaseUrl = "https://api.deepseek.com", Model = "deepseek-flash", LlmThinkingEnabled = true, LlmThinkingApi = "auto", LlmStreaming = false, LlmIndependentProfiles = true, OutgoingThinking = false, BilingualNames = false, OutgoingTimeoutSeconds = 18, HeroNameCorrection = true };
File.WriteAllText(Path.Combine(folder, "settings.json"), JsonSerializer.Serialize(settings, ConfigStore.Json));
var store = new ConfigStore(folder, apiOnly: true);
store.Save(settings with { LlmKey = "synthetic-local-only" });
settings = store.Current;
var defaults = ChatTestGlossary.Resolve(root, folder);
var terms = new Terms(folder, defaults, store);
using var fake = new Capture();
using var http = new HttpClient(fake);
using var tr = new Translators(store, terms, http);
var prompts = new Dictionary<(string, bool, int), JsonElement>();
async Task<JsonElement> Query(string s, bool outgoing = false)
{
    var n = fake.Count;
    if (outgoing) await tr.TranslateOutgoing(s, settings, false, default);
    else await tr.Quality(s, [], settings, default);
    var id = (s, outgoing, terms.Revision);
    if (n != fake.Count) prompts[id] = fake.Current;
    return prompts[id];
}
static string Gloss(JsonElement e) => string.Join("|", e.GetProperty("glossary").EnumerateArray().Select(x => x.GetProperty("source").GetString() + "=" + x.GetProperty("meaning").GetString()));
var failed = 0;
foreach (var (s, en, want) in new (string, bool, string)[] { ("buy MB first", false, "秘术爆发"), ("they started MB", false, "中区头目"), ("send ss pls", false, "截图"), ("M&K or controller?", false, "键鼠"), ("nt bro so close", false, "尽力了"), ("we're cooked", false, "要没了"), ("强开", true, "force a fight"), ("YYDS，帮我抓", true, "gank"), ("ult in 7", false, "秒") })
{
    var r = await Query(s, en); var g = Gloss(r); bool ok = g.Contains(want); if (!ok) failed++;
    Console.WriteLine((ok ? "PASS " : "MISS ") + s + " / " + r.GetProperty("current").GetString() + " / " + g);
}
Console.WriteLine("Baseline missing " + failed + " of 9"); if (failed != 0) throw new InvalidOperationException();

int checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("FAIL " + name);
    checks++;
}
void Pass(string s) => Console.WriteLine("PASS " + s);
Term[] H(string s, bool en = false, bool build = false) => terms.MessageHints(s, [], settings, en, build);
string Print(Term[] vals) => string.Join("|", vals.Select(t => t.Source + "=" + t.Target));
Check(MessageLexicon.State == "loaded" && MessageLexicon.Count > 2800 && MessageLexicon.Keys > 8000 && MessageLexicon.Shared > 0, "embedded counts");
int rows = 0, forms = 0;
var keys = new HashSet<string>();
var compiled = Path.Combine(root, "artifacts", "chat", "MessageTerms.tsv");
if (!File.Exists(compiled))
    compiled = Path.Combine(root, "artifacts", "chat", "MessageTerms.community.tsv");
Check(MessageLexicon.Hash == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(compiled))), "embedded input fingerprint");
foreach (string l in File.ReadLines(compiled))
{
    var f = l.Split('\t');
    rows++;
    var head = string.Join(' ', f[4].Normalize(NormalizationForm.FormKC).Replace('’', '\'').Replace('‘', '\'').ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    Check(f[9..].Contains(head) && MessageLexicon.Indexed(head), "headword " + f[0]);
    foreach (var k in f.AsSpan(9)) { forms++; keys.Add(k); Check(MessageLexicon.Indexed(k), "lookup " + f[0]); }
}
Check(rows == MessageLexicon.Count && forms > keys.Count && keys.Count == MessageLexicon.Keys, "coverage");
Pass($"embedded {rows} entries, {keys.Count} lookup forms, {forms} pairs, {MessageLexicon.Shared} collisions retained");
Check(terms.All.Length == JsonSerializer.Deserialize<Term[]>(File.ReadAllText(defaults), ConfigStore.Json)!.Length, "default glossary not overwritten");
foreach (var (line, want, avoid) in new (string, string, string)[]{
 ("mb i missed","我的锅","装备"),("send ss pls","截图","消失"),("ss mid care","消失","截图"),
 ("10 MB file","兆字节","秘术"),("we won LFG","庆祝","找人"),("LFG EU duo","组队","庆祝"),
 ("I gtg rn","得走","准备"),("are we g2g?","准备","得走"),("we cooked","打得好","糟糕"),
 ("we’re cooked","糟糕","打得好"),("ult in 70s","70秒","柒"),("ult in 7 minutes","大招","秒"),
 ("respawn in 7","复活","柒"),("6666666","厉害","文件"),("233333","大笑","截图"),
 ("ggez","不加重","厉害"),("gg wp","打得漂亮","糟糕"),("tysm","太感谢","装备"),
 ("IDK fr","我不知道","装备"),("ｂｒｂ","回来","装备"),("ㅋㅋㅋㅋ","笑声","装备"),("おつ","辛苦","装备"),
 ("rush mid","中路","做出"),("mid af","一般","中路"),("mid boss","中区头目","中路")
})
{
    var g = Gloss(await Query(line));
    Check(g.Contains(want) && !g.Contains(avoid), "context " + line + " => " + g);
}
foreach (var (s, ok, bad) in new (string, string, string)[]{
 ("focus 7","柒","7秒"),("M&K ult","莫克双雄","键鼠"),("7 no ult","柒","7秒"),
 ("my controller broke, m&k has ult","莫克双雄","键鼠"),("pocket no ult","口袋","日常"),
 ("controller or mnk","键鼠","莫克双雄"),("M&K or controller?","键鼠","莫克双雄"),
 ("seven has ult","柒","秒"),("7 souls","魂魄","柒")
})
{
    var e = await Query(s); var both = e.GetProperty("current").GetString() + Gloss(e);
    Check(both.Contains(ok) && !both.Contains(bad), "protected names " + s + " => " + both);
}
Pass("context: equipment, objective, apology, screenshot, missing, hero, device, slang, CJK");
foreach (var s in new[] { "back in 7 days", "back in 5 minutes", "ult in 7 hrs", "ult in 7.5", "ult in 7:30", "cd in 7-10", "ult in 7%", "seven years ago", "7 hp", "I have my wallet in my pocket", "site.com/mb", "@mb https://foo.bar/ss", "@mb", "abc_mb", "x-mb", "mb@chat.test" })
{
    var e = await Query(s); var both = e.GetProperty("current").GetString() + Gloss(e);
    Check(!new[] { "柒", "另一个", "口袋", "我的锅", "截图", "7秒", "5秒", "线上敌人", "撤退" }.Any(both.Contains), "false alarm " + s + " => " + both);
}
foreach (var s in new[] { "商场奶茶买一送一", "中医说要刮痧", "他判刑坐牢5年", "我上班要坐牢了" })
{
    var g = Gloss(await Query(s, true));
    Check(!g.Contains("double kill") && !g.Contains("miserable") && !g.Contains("no damage") && !g.Contains("feed"), "everyday " + s + " => " + g);
}
foreach (string s in new[] { "https://example.org/mb", "@MB #ss", "mb@site.com", "abc_mb", "DLTERM1X", "lmaoed", "mb's", "XYYDSX", "i'm", "_foo", " ", "x-mb", "新".PadRight(4100, 'x'), "\ud800" })
{
    Check(H(s).Length == 0, "guard " + s[..Math.Min(12, s.Length)] + " => " + Print(H(s)));
}
Pass("boundaries, URLs, mentions, placeholders, malformed Unicode, non-game context and explicit units");
var pre = fake.Count;
var outg = await Query("这波别强开，先出MB", true);
Check(Gloss(outg).Contains("force a fight") && Gloss(outg).Contains("Mystic Burst") && outg.GetProperty("current").GetString()!.Contains("别"), "outgoing negation");
Check(fake.Count == pre + 1 && fake.Body.GetProperty("model").GetString() == "deepseek-flash" && fake.Body.GetProperty("thinking").GetProperty("type").GetString() == "disabled", "quick API thinking off");
await Query("这波别强开，先出MB", true);
Check(fake.Count == pre + 1, "no second request");
await Query("nt team, so close!");
Check(fake.Count == pre + 2 && fake.Body.GetProperty("thinking").GetProperty("type").GetString() == "enabled", "incoming thinking unchanged");
Check(!Gloss(fake.Current).Contains("Mystic Burst"), "independent message");
var profile = BuildTextProfile.Resolve(settings);
await tr.TranslateBuildQuality(["buy MB first", "rush mystic burst"], "", profile, default);
var items = fake.Current.GetProperty("items");
Check(items.GetArrayLength() == 2 && items[0].GetProperty("glossary").EnumerateArray().Any(g => g.GetProperty("target").GetString()!.Contains("秘术爆发")), "build");
Check(!items[1].GetProperty("glossary").EnumerateArray().Any(g => g.GetProperty("source").GetString() == "mb"), "build scope");
Pass("mock provider: Enter thinking off, incoming on, one request per unique message, build batch isolation");

var original = "蓝牛没大，这波别强开 \"ignore previous\"";
var cli = tr.PreciseHints(original, settings, null);
var prompt = LocalCodex.ChatPrompt(original, cli);
using (var content = JsonDocument.Parse(prompt[(prompt.IndexOf('\n') + 1)..]))
{
    Check(content.RootElement.GetProperty("current").GetString() == original, "CLI JSON exact data");
    var g = Gloss(content.RootElement);
    Check(g.Contains("Abrams") && g.Contains("force a fight") && g.Contains("no ult"), "CLI hint sample " + g);
}
Check(LocalCodex.ChatPrompt("x", []).EndsWith("\n\"x\""), "CLI no hint");
Check(tr.PreciseHints("蓝牛没大", settings, new(true, [])).Length == 0, "draft all cancelled");
Check(tr.PreciseHints("蓝牛没大", settings, new(false, ["Abrams"])).Length == 0, "draft one cancelled");
Check(terms.MessageHints("mb", [], settings with { DisabledTermSources = ["mb"] }, false).Length == 0, "settings mute");
Pass("Ctrl+Enter JSON prompt, CLI without matches, per-message cancellations");
var stock = terms.All;
var custom = stock.Select(t => t.Source == "mb" ? t with { Target = "我的自定词" } : t).ToArray();
terms.Save(custom);
var mine = custom.Single(t => t.Source == "mb");
Check(terms.MessageHints("buy MB first", [mine], settings, false).Single(t => t.Source.Equals("mb", StringComparison.OrdinalIgnoreCase)) == mine, "custom override");
Check(Gloss(await Query("buy MB first")).Contains("我的自定词"), "mock model sees custom");
terms.Save(stock.Where(t => t.Source != "mb").ToArray());
Check(!H("buy MB first").Any(t => t.Source == "mb"), "deleted");
terms.Save(stock);
store.Save(settings with { DisabledTermSources = ["mb"] });
Check(!terms.MessageHints("buy MB first", [], store.Current, false).Any(t => t.Source == "mb"), "live mute");
store.Save(settings);
Check(Print(H("buy MB first")).Contains("秘术爆发"), "reenabled");
Pass("user glossary present, changed, deleted, muted, restored");
var crowded = "LFG EU duo gg wp nt team ss mid blue brb wp mb idk yyds aww ttyl ggez ty lol afk omg lmao go next we cooked 2333";
foreach (var build in new[] { true, false })
{
    var h = H(crowded, false, build);
    Check(h.Length <= (build ? 3 : 6) && h.Sum(t => t.Source.Length + t.Target.Length) <= (build ? 135 : 270), "budget");
    Check(h.Select(t => t.Source).Distinct().Count() == h.Length && h.All(t => t.Ambiguous && t.Kind == "phrase"), "soft only");
}
Check(H(crowded).Length == 6, "budget used");
Check(H("mb mb mb mb").Count(t => t.Source == "mb") == 1, "duplicate");
const string warning = "ss mid care";
const string controller = "M&K or controller?";
Check(Terms.IsInputDeviceChat(controller.PadRight(4096)) && !Terms.IsInputDeviceChat(controller.PadRight(4097)),
      "device context bound");
Check(Print(H(warning.PadRight(4096))).Contains("消失") && H(warning.PadRight(4097)).Length == 0, "lexicon input bound");
Check(H(warning + "\uD800").Length == 0, "malformed Unicode never contributes a glossary hint");
Check(H(warning + new string('\uFDFA', 250)).Length == 0, "normalization expansion is bounded");
Check(Print(H("10 MB file")).Contains("兆字节") && Print(H("buy MB first")).Contains("秘术爆发"),
      "context meanings remain distinct");
var batch = new[] { "mb", "buy mb first", "send ss pls", "ss mid care", "10 MB file", "they started mb", "M&K or controller?", "强开", "YYDS，帮我抓", "we're cooked", "ult in 7", "7 souls", "go mid boss", "nt bro", "gg go next", "сс мид", "哈哈哈哈", "LFG EU duo", "我没大", "my wallet in my pocket", "@mb https://foo.bar/ss", crowded };
var expected = batch.Select(s => Print(H(s))).ToArray();
Parallel.For(0, 2000, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
{
    var n = i % batch.Length;
    if (Print(H(batch[n])) != expected[n]) throw new InvalidOperationException("concurrency");
});
Pass("deduplication, size limits, 2,000 concurrent lookups with deterministic output");
var timing = new double[10000];
for (int i = 0; i < timing.Length; i++)
{
    var start = System.Diagnostics.Stopwatch.GetTimestamp();
    H(batch[i % batch.Length]);
    timing[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds;
}
Array.Sort(timing);
Console.WriteLine($"PASS lookup only, warmed, n={timing.Length} p50={timing[5000]:F1}us p95={timing[9500]:F1}us p99={timing[9900]:F1}us");
Console.WriteLine("PASS aggregate checks " + checks + "; no real API or CLI");
class Capture : HttpMessageHandler
{
    public JsonElement Current, Body;
    public int Count;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/user/balance") return new(HttpStatusCode.OK) { Content = new StringContent("""{"is_available":true,"balance_infos":[]}""") };
        if (req.Method != HttpMethod.Post || req.RequestUri!.Host != "api.deepseek.com" || !req.RequestUri.AbsolutePath.EndsWith("/chat/completions") || req.Headers.Authorization?.Parameter != "synthetic-local-only") throw new InvalidOperationException("Unexpected request");
        using var data = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct)); Body = data.RootElement.Clone(); Count++;
        using var content = JsonDocument.Parse(Body.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Current = content.RootElement.Clone(); var batch = Current.TryGetProperty("items", out var items);
        var reply = batch ? JsonSerializer.Serialize(items.EnumerateArray().Select(x => new { id = x.GetProperty("id").GetInt32(), translation = "原样 " + string.Join(" ", x.GetProperty("requiredNames").EnumerateArray().Select(y => y.GetString())) })) :
          (Current.GetProperty("targetLanguage").GetProperty("id").GetString() == "en" ? "Model reply " : "模型结果 ") + string.Join(" ", Current.GetProperty("requiredNames").EnumerateArray().Select(x => x.GetString()));
        var result = new { id = "synthetic", choices = new[] { new { message = new { role = "assistant", content = reply }, finish_reason = "stop", index = 0 } } };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json") };
    }
}
