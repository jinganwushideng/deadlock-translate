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

static string Intent(JsonElement e) => e.TryGetProperty("intent", out var f) ? string.Join(" / ", f.EnumerateArray().Select(x => x.GetString())) : "";
int faults = 0;
foreach (var (line, want, forbid) in new (string, string, string)[]{
 ("走走走，打不过","retreat","go go go"),
 ("走走走，能打","engage","retreat"),
 ("快走，对面人多","retreat","engage"),
 ("别撤，这波能打","stay","retreat now"),
 ("先撤，等我复活再打","retreat first","attack now"),
 ("他们在撤，别追","enemy","we retreat"),
 ("他在等你弹反，别重拳","he is waiting to parry you","for you to parry"),
 ("别近战，他等你弹反","he is waiting to parry you","for you to parry"),
 ("他等你交完弹反再出拳","you parry","he is waiting to parry you"),
 ("我被他弹反了","he parried me","I parried him"),
 ("他被我弹反了","I parried him","he parried me"),
 ("我掩护你撤","I cover you","you cover me"),
 ("你掩护我撤","you cover me","I cover you"),
 ("守护神能打了，别管人","Patron is vulnerable","winnable"),
 ("守护神还不能打，先拆神龛","not vulnerable","winnable"),
 ("笑死，差点把自己送了","almost died","fed myself"),
 ("你别急，我不是说你菜","calm down","take it slow")
})
{
    var p = await Query(line, true); var a = Intent(p); var g = Gloss(p);
    var success = a.Contains(want, StringComparison.OrdinalIgnoreCase) && !(g + " " + a).Contains(forbid, StringComparison.OrdinalIgnoreCase);
    if (!success) faults++;
    Console.WriteLine((success ? "PASS " : "MISS ") + line + " | " + p.GetProperty("current").GetString() + " | " + a + " | " + g);
}
Console.WriteLine("Intent fixtures missed " + faults + " / 17"); if (faults != 0) return 1;

int assertions = 0;
void Expect(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException("FAIL " + label);
    assertions++;
}
foreach (var line in new[]{"走走走，去中路","走走走","跟我走别掉队","他们走了，我们打不过","没说让你撤","他们在撤销标记","要不要撤？",
 "别等你弹反，别重拳","我在等你弹反，别重拳","他们没撤","我没被他弹反","守护神马上能打了","守护神能打赢吗？",
 "咱们能打过守护神","小心守护神能打到你","守护神能打到我们","他以为我被弹反了","差点送了个快递",
 "没叫你撤退","不是让你掩护我撤","别打人，先等我","别交救援光束，我还想打","走走走，打不过 https://a.test",
 "不要掩护我撤","如果他们撤退就追","他们在撤退吗","一会儿咱们走走走，散步","别让他们走，能打",
 "快走去上班","我说的是“走走走，打不过”","如果打不过我们就撤","假装撤退，回头杀他","撤回消息","走位别靠太近",
 "https://a.test/走走走","这药能打吗","我去打篮球","你会弹反吗","别急着打","这波能打吗","还有多久能打守护神"})
{
    var j = await Query(line, true);
    Expect(Intent(j) == "", "unrelated/negation " + line + " " + Intent(j));
}
foreach (var (line, want) in new (string, string)[]{
 ("蓝牛等你弹反，别重拳","Abrams is waiting to parry you"),
 ("他等我先交弹反再重拳","I parry first"),("他会弹反你，别出拳","he may parry you"),
 ("他在等我弹反，别重拳","he is waiting to parry me"),("你被他弹反了","he parried you"),
 ("我先撤，你们别走","speaker pulls back"),("你先走，我来断后","I stay behind"),("你撤我来断后","I stay behind"),
 ("他撤了，别追了","enemy"),("他们打不过我们，追上去","enemy cannot"),
 ("快走他们都来了","RETREAT"),("打不过了，快走","RETREAT"),("走，走，走！人少","RETREAT"),
 ("走走走，能打，跟我冲","ENGAGE"),("别走，我们能打赢","stay"),("别上，快往后撤","retreat"),
 ("别过去，原地等我","hold"),("我追他，不是他追我","I am chasing him"),("他在追我，不是我在追他","he is chasing me"),
 ("我先手，你跟伤害","Initiator: I"),("你先手，我跟伤害","Initiator: you"),("先别拉我，拉他","pull him"),
 ("守护神无敌没了","Patron is vulnerable"),("别打守护神，先杀人","Prioritize enemy heroes"),
 ("别换家了，都回来守","Return to defend"),("别回家，直接换家","Base race"),
 ("先骗个大，别真开","Bait out"),("先退，等我大好了再反打","retreat first"),
 ("我差点送了，还好你救了我","almost died"),
 ("不要追人，直接推左路行者","specified building"),("别打人，先拆黄路行者","specified building"),
 ("别交救援光束，我能自己走","without help"),("这波打不赢就撤，别硬接","Conditional retreat"),
 ("如果我们赢不了就先跑","IF the fight")
})
{
    var j = await Query(line, true);
    Expect(Intent(j).Contains(want, StringComparison.OrdinalIgnoreCase), "cue " + line + " => " + Intent(j));
    Expect(!j.GetProperty("current").GetString()!.Contains("DLTERM"), "no placeholder");
}
// A call to save a disarm leaves open whether it comes from an item or an ability.
foreach (var line in new[] { "给蓝牛留个缴械，别交早了", "留一个缴械给他", "留缴械，等他来", "他被缴械了" })
{
    var data = await Query(line, true);
    Expect(!data.GetProperty("requiredNames").EnumerateArray().Any(n => n.GetString()=="Disarming Hex") &&
           !Gloss(data).Contains("Disarming Hex"), "do not infer an item from an effect: " + line);
    if (line.Contains("蓝牛"))
        Expect(data.GetProperty("requiredNames").EnumerateArray().Any(n => n.GetString()=="Abrams"), "keep the disarm target");
}
foreach (var line in new[] { "出个缴械", "买一个缴械", "给我留一件缴械", "给蓝牛留个缴械装" })
{
    var prepared = terms.PrepareHeroChat(line, true, false, false, true).Prepared;
    Expect(prepared.Map.Values.Contains("Disarming Hex"), "keep the explicit item: " + line);
}
// Order matters. "Wait for you to engage" can be read as an order
// addressed to the initiator. The speaker is the one waiting here.
foreach (var (line, role) in new[] {
    ("我有大，等你先手", "I am waiting for you to engage"),
    ("我等他们先手", "I am waiting for them to engage"),
    ("我的大招好了，等他先开团", "I am waiting for him to engage"),
    ("我打他跟刮痧一样", "I deal almost no damage to him"),
    ("他打我就是刮痧", "he deals almost no damage to me"),
    ("我们打她像刮痧", "we deal almost no damage to her"),
    ("我没CD，但别开", "do not engage"),
    ("我没有冷却，不过先别开团", "do not engage")
})
{
    var prompt = await Query(line, true);
    Expect(Intent(prompt).Contains(role, StringComparison.OrdinalIgnoreCase), "roles " + line + " " + Intent(prompt));
}
foreach (var line in new[] {
    "我不等你先手", "你说我等你先手？", "如果我等你先手", "我有大，等你先手吗", "他说我等你先手",
    "我打他不是刮痧", "我打他跟刮痧一样吗", "我打他跟刮痧一样痛", "我去医院刮痧", "他昨天去刮痧",
    "我没CD，但别开玩笑", "我没CD，但别开车", "我没CD，但别开大", "他说我没CD，但别开"
}) Expect(Intent(await Query(line, true)) == "", "unrelated report " + line);
foreach (var (line, mute) in new[] {
    ("我有大，等你先手", "先手"), ("我打他跟刮痧一样", "刮痧"), ("我没CD，但别开", "别开")
}) Expect(!terms.MessageHints(line, [], settings with { DisabledTermSources = [mute] }, true)
            .OfType<IntentHint>().Any(), "muted " + mute);
// Only a complete first-person report may resolve an otherwise ambiguous CD.
foreach (var (line, expected) in new[] {
    ("我没CD", "no cooldown"), ("我没有 cd！", "no cooldown"),
    ("我没CD了，可以开", "ready"), ("我的大招CD好了", "ready"),
    ("我技能转好了", "ready"), ("我还在CD", "not ready"),
    ("我没CD，还有5秒", "5 seconds"), ("我没有cd，还要等 12 秒", "12 seconds"),
    ("我没CD，但别开", "no cooldown"), ("我大招还在冷却", "not ready"), ("我CD还没好", "not ready")
})
{
    var prompt = await Query(line, true);
    Expect(Intent(prompt).Contains(expected, StringComparison.OrdinalIgnoreCase), "cooldown " + line + " " + Intent(prompt));
    Expect(!Gloss(prompt).Contains("cd=", StringComparison.OrdinalIgnoreCase), "conflicting cooldown gloss " + line);
}
foreach (var line in new[] {
    "我没CD吗？", "我没CD缩减", "我没CD装备", "他说我没CD", "我没CD机", "你没CD", "如果我没CD",
    "他没CD了", "我没CD，我队友还要等5秒", "我没CD，还有5分钟", "我没CD，还有50ms", "不是我没CD",
    "我没CD，但别开门", "我没CD，还有0秒", "我没CD，敌人大招好了", "我没CD，可我没蓝"
}) Expect(Intent(await Query(line, true)) == "", "unrelated cooldown " + line);
Expect(!terms.MessageHints("我没CD", [], settings with { DisabledTermSources = ["CD"] }, true).OfType<IntentHint>().Any(), "muted CD");
var key = "走走走，打不过";
var parry = "他在等你弹反，别重拳";
Expect(TacticalIntent.MeleeTrap(parry.PadRight(400)) && !TacticalIntent.MeleeTrap(parry.PadRight(401)),
       "bounded parry input");
Expect(terms.MessageHints(key.PadRight(400), [], settings, true).OfType<IntentHint>().Any() &&
       !terms.MessageHints(key.PadRight(401), [], settings, true).OfType<IntentHint>().Any(), "bounded intent input");
var q = await Query(key, true);
Expect(q.GetProperty("current").GetString() == key, "unchanged payload");
Expect(!Gloss(await Query(parry, true)).Contains("弹反="), "no conflicting generic gloss");
Expect(!Gloss(await Query("如果他们撤退就追", true)).Contains("Fall back"), "conditional retreat");
var source = terms.All;
terms.Save([.. source.Where(t => t.Source != "缴械"), new Term("缴械", "个人缴械", "Private Disarm", "name")]);
Expect(terms.PrepareHeroChat("给蓝牛留个缴械", true, false, false, true).Prepared.Map.Values.Contains("Private Disarm"),
       "an explicit personal term takes precedence over the default disarm shorthand");
terms.Save([.. source.Where(t => t.Source != "打不过"), new Term("打不过", "私人含义", "", "phrase")]);
Expect(!terms.MessageHints(key, [], settings, true).OfType<IntentHint>().Any(), "edited source");
terms.Save(source);
Expect(!terms.MessageHints(key, [], settings with { DisabledTermSources = ["打不过"] }, true).OfType<IntentHint>().Any(), "muted source");
Expect(!terms.MessageHints(parry, [], settings, true, selection: new(true, [])).Any(), "selection override");
Expect(!terms.MessageHints(key, [], settings, false).OfType<IntentHint>().Any(), "incoming");
Expect(!terms.MessageHints(key, [], settings, true, build: true).OfType<IntentHint>().Any(), "build");
Expect(!terms.MessageHints(key, [], settings with { OutgoingTargetLanguage = "ja" }, true).OfType<IntentHint>().Any(), "other language");
Expect(!terms.MessageHints(key.PadRight(500, '!'), [], settings, true).OfType<IntentHint>().Any(), "oversize");
Expect(!terms.MessageHints("https://example.org/走走走，打不过", [], settings, true).OfType<IntentHint>().Any(), "URL");
Expect(tr.PreciseHints(key, settings, null).OfType<IntentHint>().Count() == 1, "CLI can use the same soft sense");
var count = fake.Count;
await tr.TranslateOutgoing("我的锅，快走，打不赢", [], settings, false, default);
Expect(fake.Count == count + 1 && fake.Body.GetProperty("thinking").GetProperty("type").GetString() == "disabled", "one call thinking off");
Expect(fake.Body.GetProperty("messages")[0].GetProperty("content").GetString()!.Contains(TacticalIntent.Guidance), "system aware");
await tr.TranslateOutgoing("我的锅，快走，打不赢", [], settings, false, default);
Expect(fake.Count == count + 1, "exact cache");
var cfg = settings with { OutgoingUseContext = true, OutgoingContextCount = 3 };
await tr.TranslateOutgoing("你好队友", [key, parry], cfg, false, default);
Expect(Intent(fake.Current) == "" && fake.Current.GetProperty("context").GetArrayLength() == 2, "no cues inherited from history");
foreach (var (s, rule) in new (string, IntentRule)[]{
 ("走走走没法打",IntentRule.Disengage),("走！走！走！打不过",IntentRule.Disengage),("走走走这波打不赢",IntentRule.Disengage),
 ("走走走，跟我冲",IntentRule.General),("守护神可以攻击了",IntentRule.Vulnerable),("守护神现在不能打",IntentRule.General),
 ("他在等你弹反，别出重拳",IntentRule.Counter),("他在等你用完弹反再出拳",IntentRule.General),
 ("他在等我们弹反，别重拳",IntentRule.CounterUs),("他等我弹反，别用重拳",IntentRule.CounterMe),
 ("你们先走，我断后",IntentRule.CoverEscape),("你先撤，我来掩护",IntentRule.CoverEscape),
 ("先别拉我，拉他",IntentRule.HoldForNow),("先不要救他，救我",IntentRule.HoldForNow),
 ("别拉他，拉我",IntentRule.General),("他们打不过我们，追上去",IntentRule.Pursue),
 ("对面打不赢我们，快追他们",IntentRule.Pursue),("他们打不过我们，别追了",IntentRule.General),
 ("他们打不过我们，别让他们追我",IntentRule.General),
 ("笑死，我差点送了",IntentRule.NearMiss)})
{
    var h = terms.MessageHints(s, [], settings, true);
    Expect(h.OfType<IntentHint>().Single().Rule == rule, "constraint " + s);
    var sys = TacticalIntent.Instructions(h);
    Expect(!sys.Contains(s) && sys.StartsWith(TacticalIntent.Guidance), "no unsafe system input " + s);
}
Expect(TacticalIntent.Instructions([]) == "", "no extra system text off path");
foreach (var line in new[] { "他们打不过我们，别追", "你先走，我还要买装备", "先别拉我，等他走了再拉", "他们打不过我们，不用追上去", "对方打不过我们，追上去吗？", "别拉我，拉他" })
{
    var h = terms.MessageHints(line, [], settings, true);
    Expect(!h.OfType<IntentHint>().Any(x => x.Rule is IntentRule.Pursue or IntentRule.HoldForNow or IntentRule.CoverEscape), "wrong specific rule " + line);
}
Expect(!terms.MessageHints("先别拉我，拉他", [], settings with { DisabledTermSources = ["先别"] }, true).OfType<IntentHint>().Any(), "temporary hold mute");
Expect(!terms.MessageHints("他们打不过我们，追上去", [], settings with { DisabledTermSources = ["追上去"] }, true).OfType<IntentHint>().Any(), "pursuit mute");
Expect(!terms.MessageHints("你们先走，我断后", [], settings with { DisabledTermSources = ["断后"] }, true).OfType<IntentHint>().Any(), "rear guard mute");
var reps = new[] { key, parry, "守护神能打了，别管人", "他等你交完弹反再出拳", "快走，对面人多", "我掩护你撤", "先撤，等我复活再打", "打不赢就撤，别硬接", "没说让你撤", "我去上班", "蓝牛没大，先集火他", "别追，退退退" };
string[] readings = reps.Select(s => string.Join('|', terms.MessageHints(s, [], settings, true).Select(t => t.Target))).ToArray();
Parallel.For(0, 2000, new ParallelOptions { MaxDegreeOfParallelism = 5 }, i =>
{
    int j = i % reps.Length; var h = terms.MessageHints(reps[j], [], settings, true);
    if (h.Length > 6 || h.Sum(t => t.Source.Length + t.Target.Length) > 270 || string.Join('|', h.Select(t => t.Target)) != readings[j]) throw new InvalidOperationException("nondeterministic/over budget");
});
var timing = new double[5000];
for (int i = 0; i < timing.Length; i++)
{
    var t = System.Diagnostics.Stopwatch.GetTimestamp(); terms.MessageHints(reps[i % reps.Length], [], settings, true);
    timing[i] = System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMicroseconds;
}
Array.Sort(timing);
Console.WriteLine("PASS 17 core plus " + assertions + " contrast, context, profile and name checks, 2000 concurrent lookups");
Console.WriteLine($"PASS warm full lookup n=5000 p50={timing[2500]:F1}us p95={timing[4750]:F1}us");

return 0;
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
