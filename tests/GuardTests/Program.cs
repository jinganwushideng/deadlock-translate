using System.Net;
using System.Text;
using System.Text.Json;
using DeadlockTranslate;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var folder = Path.Combine(root, "artifacts", "guard", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var n = 0; var errors = 0;
void Check(bool ok, string name) { n++; if (!ok) errors++; Console.WriteLine((ok ? "PASS " : "FAIL ") + name); }
var store = new ConfigStore(folder, apiOnly: true);
store.Save(store.Current with
{
    Enabled = true,
    OutgoingEnabled = true,
    OutgoingHotkey = "Enter",
    IncomingTargetLanguage = "zh-Hans",
    IncomingSkipChinese = true,
    OutgoingTargetLanguage = "en",
    OutgoingEnglishCase = "normal",
    OutgoingDisplayMode = "translation",
    LlmKey = "synthetic-local-only",
    Model = "deepseek-flash",
    LlmBaseUrl = "https://api.deepseek.com",
    LlmStreaming = true,
    LlmIndependentProfiles = true,
    OutgoingThinking = false,
    OutgoingUseContext = false,
    HeroNameCorrection = true,
    BilingualNames = true
});
var settings = store.Current; var terms = new Terms(folder, Path.Combine(root, "src", "Bridge", "data", "terms.json"), store);
using var mock = new Mock(); using var http = new HttpClient(mock); using var tr = new Translators(store, terms, http);
await using var outgoing = new OutgoingService(store, tr); int seq = 0;
async Task<OutgoingView> Send(string input, string reply, string control = "stop", bool ack = true)
{
    mock.Control = control; mock.Reply = reply; var id = "send-" + (++seq); var v = new OutgoingInput(id, input, "team", "translation");
    outgoing.Exchange("match", [v], []);
    for (var i = 0; i < 600; i++)
    {
        var x = outgoing.Recent.Single(a => a.Id == id);
        if (x.State is "ready" or "failed")
        {
            if (x.State == "ready" && ack) outgoing.Exchange("match", [], [id]);
            return x;
        }
        await Task.Delay(5);
    }
    throw new TimeoutException();
}
var got = await Send("收到，打完就撤", "Got it", ack: false);
Check(got.State == "ready", "B01 fixture ready");
foreach (var ch in new[] { "team", "hud", "all", "party" })
    Check(outgoing.ReuseIncoming("match", new("one", "Got it", "peer", ch), settings) == null, "B01 peer before ack " + ch);
outgoing.Exchange("match", [], [got.Id]);
foreach (var who in new[] { "peer", "enemy", "self", "Player", "" })
    Check(outgoing.ReuseIncoming("match", new("two", "Got it", who, "team"), settings) == null, "B01 sender string cannot authorize echo " + who);
foreach (var (input, bad) in new[]{("先撤退","先撤退"),("撤","撤"),("撤！","撤！"),("我没CD","我没CD"),("打不过就先撤","打不过就先撤。"),
 ("别再追了","先往后撤，不要追了"),("往后拉，先撤","先撤退, don't chase"),("蓝牛没大","Abrams没大"),
 ("先别上","..."),("到后面去","777"),("赶紧回塔","환영합니다"),("赶紧清线","/all Go now"),("退到蓝线","!test")})
{
    var before = mock.Calls; var r = await Send(input, bad);
    Check(r.State == "failed" && r.SendText == "" && mock.Calls - before is 1 or 2, "B02 no submission " + input);
}
foreach (var (input, ok) in new[] { ("别追啦", "Back!"), ("我到了", "I'm here"), ("777", "777"), ("蓝牛", "Abrams"), ("可以", "OK"), ("你去救他", "Save him"), ("等一下 @小明", "Wait @小明"), ("干得好", "GG!") })
{
    var r = await Send(input, ok); Check(r.State == "ready" && r.SendText == ok, "B02 accepts " + input);
}
var recovery = await Send("别再追了", "Don't chase"); Check(recovery.SendText == "Don't chase", "B02 uncached bad language");
foreach (var mode in new[] { "error", "insufficient_system_resource", "other", "length", "tool_calls", "content_filter", "blank", "noend", "json-error", "json-missing", "json-null", "json-tool", "json-root-error", "two-finishes" })
{
    var input = "等我开团再上第" + seq + "次"; var count = mock.Calls; var v = await Send(input, "Go, but", mode);
    Check(v.State == "failed" && v.SendText == "" && mock.Calls == count + 1, "B03 reject " + mode);
    var r = await Send(input, "Wait until I engage!");
    Check(r.State == "ready" && r.SendText == "Wait until I engage!" && mock.Calls == count + 2, "B03 no cache " + mode);
}
Check((await Send("那我们现在守家", "Defend our base!", "json-stop")).State == "ready", "B03 valid JSON fallback");
await using var engine = new JobEngine(store, tr, reuseIncoming: outgoing.ReuseIncoming);
int receiveId = 0;
async Task<JobView> Receive(string text, string reply, string mode = "stop")
{
    mock.Reply = reply; mock.Control = mode; var id = "rec-" + (++receiveId);
    engine.Exchange("match", [new(id, text, "peer", "team")], [id]);
    for (int i = 0; i < 400; i++)
    {
        var r = engine.Exchange("match", [], [id]).Single();
        if (r.Done) return r;
        await Task.Delay(4);
    }
    throw new TimeoutException();
}
var peerText = await Receive("Got it", "收到");
Check(peerText.Stage == "quality" && peerText.Text == "收到", "B01 teammate treated as a real incoming message");
using var roster = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "src", "Bridge", "data", "hero-correction.json")));
int heroCases = 0, heroMissed = 0;
var correctionHeroes = roster.RootElement.GetProperty("heroes");
foreach (var row in correctionHeroes.EnumerateArray())
{
    var zh = row.GetProperty("chinese").GetString(); var en = row.GetProperty("english").GetString();
    foreach (var sentence in new[] { zh + "没大", en + "没大", "打" + en, "先不要冲" + en + "，等我们所有人都活了再上", en + " has no ult" })
    {
        var expectedChinese = !sentence.EndsWith(" has no ult", StringComparison.Ordinal);
        bool actual = TranslationLanguages.SkipChineseIncoming(sentence, settings);
        heroCases++; if (actual != expectedChinese) heroMissed++;
    }
}
Check(correctionHeroes.GetArrayLength() >= 44 && heroCases == correctionHeroes.GetArrayLength() * 5 && heroMissed == 0,
    "B04 heroes " + (heroCases - heroMissed) + "/" + heroCases);
foreach (var phrase in new[] { "先撤退", "快逃🚀", "打Mid Boss", "等我CD", "大招CD", "他们在打boss", "来gank", "来拿buff", "別來，Abrams沒大", "我去中路@SuperPlayer", "快撤 https://example.com", "他们来了ㅋㅋ", "别急 ｗｗｗ", "打Ｍｏ ＆ Ｋｒｉｌｌ", "先不要冲Deadman Danny，等我们所有人都活了再上" })
{
    var count = mock.Calls; var r = await Receive(phrase, "这是中文");
    Check(mock.Calls == count && r is { Stage: "skipped", Text: "", Done: true }, "B04 local skip " + phrase);
}
foreach (var phrase in new[] { "go 中", "别打，wait", "他们要跑，chase", "快走，push", "撤，push now", "heal我", "先撤，enemy here", "Hold 玩家", "go 中 Abrams", "boss has 5%", "助けてください", "快撤 봐", "快走 help me", "请 @Someone push", "I need 救援" })
{
    Check(!TranslationLanguages.SkipChineseIncoming(phrase, settings), "B04 keep foreign content " + phrase);
}
Check(TranslationLanguages.SkipChineseIncoming("先撤", settings with { IncomingSkipChinese = false }), "B04 pure Chinese remains skipped when mixed-language opt-in is off");
Check(!TranslationLanguages.SkipChineseIncoming("先撤", settings with { IncomingTargetLanguage = "en" }), "B04 target English retained");
foreach (var sentence in new[] { "Enemy is on the roof", "hold position", "hello fine" })
{
    var r = await Receive(sentence, sentence == "hold position" ? "  HOLD   POSITION  " : sentence);
    Check(r is { Done: true, Stage: "skipped", Text: "", Error: null }, "B05 unchanged text does not render " + sentence);
}
Check((await Receive("go mid right now", "马上去中路")).Text == "马上去中路", "B05 changed translation remains visible");

string Hints(string text) => string.Join(" ", terms.MessageHints(text, [], settings, true).OfType<IntentHint>().Select(t => t.Target));
bool Cue(string text, string contains) => Hints(text).Contains(contains, StringComparison.OrdinalIgnoreCase);
foreach (var s in new[] { "先撤，别再打了", "快撤，别再上了", "先退，千万别再进场", "后退，不要再开团", "先撤，别再开团送了", "后撤，不准备反打", "快退，他们又要再上了", "先退，不是说再上", "先退，别再回去打", "先撤，队友说别再上了" })
    Check(!Cue(s, "then re-engage") && !Cue(s, "two stages"), "B06 no spurious re-engage " + s);
foreach (var s in new[] { "别撤，往前压会死", "别撤，往前压必死", "别撤，别往前压", "别撤，千万不要追上去", "别回家，换家肯定输", "别回防，换家会输", "先撤，别追上去送" })
    Check(!Cue(s, "press forward") && !Cue(s, "focus their base") && !Cue(s, "should chase"), "B06 no hazard becomes an order " + s);
Check(Cue("先退，等我大好了再反打", "then re-engage") && Cue("先撤，等我复活再打", "then re-engage") && Cue("别撤，往前压", "press forward") && Cue("别回家，直接换家", "focus their base"), "B06 positive directions unchanged");
foreach (var s in new[] { "守护神无敌结束了，快打", "守护神无敌解除了，集火", "守护神无敌破了，赶紧拆", "守护神无敌已经没了，快拆", "守护神无敌掉了，打它", "守护神无敌刚破，快回防", "守护神的无敌没了，快打", "守护神无敌没了", "守护神没无敌了", "Patron无敌过了", "守护神不再无敌了" })
    Check(Cue(s, "Patron is vulnerable") && !Cue(s, "cannot be attacked"), "B07 vulnerable " + s);
foreach (var s in new[] { "守护神能打了再上", "守护神能打了叫我", "守护神无敌结束以后再打", "守护神无敌结束了没", "守护神能打了才去", "如果守护神无敌没了就开", "守护神能打的时候再去", "等到守护神能打了才开", "守护神不能打我们了" })
    Check(!Cue(s, "vulnerable now") && !Cue(s, "cannot be attacked"), "B07 conditional status " + s);
Check(Cue("守护神还不能打", "cannot be attacked") && Cue("守护神无敌还没掉", "cannot be attacked"), "B07 protected state");
foreach (var s in new[] { "他追我队友，不追我", "他在追我方英雄", "他们在追我哥", "她追我方奶妈", "我追他的队友", "他在追你的辅助" })
    Check(!Cue(s, "chasing me") && !Cue(s, "chasing him") && !Cue(s, "chasing you"), "B08 extended object " + s);
Check(Cue("他在追我，不是我在追他", "he is chasing me") && Cue("我追他", "I am chasing him"), "B08 real pronoun");
foreach (var s in new[] { "我掩护你跑过去开团", "我保护你走中路", "你掩护我走上路", "你们先走，我掩护你们上去", "我掩护你走过去切后排", "我保护你走位" })
    Check(!Cue(s, "retreats") && !Cue(s, "fall back first"), "B09 no invented escape " + s);
Check(Cue("我掩护你撤", "I cover you") && Cue("你先走，我来断后", "stay behind"), "B09 actual retreat");
foreach (var s in new[] { "如果我被他弹反了再上", "你要是被他弹反了就撤", "你被他弹反了就退", "他被我弹反了就上", "等他被我弹反了再上", "如果他弹反了我就撤" })
    Check(!Cue(s, "completed parry") && Cue(s, "conditional"), "B10 conditional parry " + s);
foreach (var s in new[] { "他在等你弹反冷却，别重拳", "他等我弹反CD，别近战", "他在等你弹反的冷却，别重拳" })
    Check(!Cue(s, "waiting to parry") && !TacticalIntent.MeleeTrap(s), "B10 cooldown " + s);
Check(Cue("我被他弹反了", "he parried me") && Cue("他在等你弹反，别重拳", "he is waiting to parry you"), "B10 ordinary parry unchanged");

// Adjacent instructions should not reverse the preceding clause.
foreach (var s in new[] { "先退，等我大好了再反打，别一个人上", "先撤，先别送，等我复活再打", "先撤，别急，等我大好了再反打" })
    Check(Cue(s, "then re-engage") && !Cue(s, "do not add a return"), "B06 scope later action " + s);
foreach (var s in new[] { "先撤，再打就团灭了", "先撤，等他们再打我们", "先撤，别等我再打", "先撤，不要回头反打", "假设先撤，再打会怎样", "先撤，别再打了，等我", "先撤，再上只会死", "先撤，再打必输", "先撤，再打死定了", "先撤，再打就是送" })
    Check(!Cue(s, "then re-engage"), "B06 avoid reengagement " + s);
foreach (var s in new[] { "守护神能打了，叫我", "守护神无敌结束了，喊我", "守护神无敌还剩两秒", "守护神无敌还有三秒", "守护神无敌快结束了", "守护神无敌快没了", "守护神能打了，告诉我一声", "守护神能打了没，兄弟", "守护神无敌状态解除后再冲", "守护神能打的话，喊我" })
    Check(!Cue(s, "vulnerable now") && !Cue(s, "cannot be attacked"), "B07 temporal boundary " + s);
foreach (var s in new[] { "守护神无敌状态结束了，快打", "守护神的无敌状态已经解除了", "守护神无敌已消失", "守护神无敌刚刚被打破了", "守护神无敌时间过了", "守护神无敌没了，别打人", "守护神无敌不在了", "Patron的无敌已经结束了" })
    Check(Cue(s, "Patron is vulnerable") && !Cue(s, "not vulnerable yet"), "B07 new vulnerable variant " + s);
foreach (var s in new[] { "守护神无敌还没结束", "守护神的无敌状态没有解除", "守护神无敌没掉", "守护神无敌还没破", "守护神无敌", "守护神不能打" })
    Check(Cue(s, "cannot be attacked"), "B07 closed variant " + s);
foreach (var s in new[] { "先别救我，救他队友", "先别打我，打他的队友", "别追我，追他们", "先别追我，追她的辅助", "他弹反了我队友", "他弹反了我方英雄", "他弹反了我的队友", "他们要弹反我队友，别重拳" })
    Check(!Cue(s, "attack him") && !Cue(s, "save him") && !Cue(s, "chase him") && !Cue(s, "chase her") && !Cue(s, "parried me") && !Cue(s, "may parry me"), "B08 noun boundary " + s);
foreach (var s in new[] { "你被他弹反了，赶紧跑", "我刚被他弹反了，现在上", "我刚刚被他弹反了，就差一点" })
    Check(!Cue(s, "conditional"), "B10 completed action not conditional " + s);
foreach (var s in new[] { "如果我被他弹反了，再上", "万一你被他弹反了，先撤", "如果他弹反了我们，撤退" })
    Check(!Cue(s, "Completed parry") && Cue(s, "conditional"), "B10 conditional close " + s);
foreach (var lang in new[] { "英语", "英文", "English", "English (US)", "EN", "en-GB" })
    Check(ChatOutput.EnglishTarget(TranslationLanguages.Resolve("custom", lang)), "B02 custom en " + lang);
Check(!ChatOutput.EnglishTarget(TranslationLanguages.Resolve("custom", "英语", "ja")), "B02 explicit service code takes precedence");

foreach (var s in new[] { "如果我被他弹反了再上", "我被他弹反了再上", "如果他弹反了我，再进场", "等他被我弹反了再上" })
    Check(Cue(s, "conditional") && Cue(s, "imperative"), "B10 no invented subject for implicit team order " + s);
foreach (var s in new[] { "如果我被他弹反了，我再上", "如果我被他弹反了你先撤", "如果他被我弹反了，我们再上", "你要是被他弹反了就别上" })
    Check(!Cue(s, "imperative"), "B10 keep explicit followup " + s);
foreach (var s in new[] { "我刚被他弹反了就死了", "我被他弹反了，就剩一滴血", "昨天他被我弹反了就跑了" })
    Check(!Cue(s, "conditional"), "B10 past event result " + s);
foreach (var s in new[] { "你掩护我走上路", "我掩护你跑过去开团", "你保护我走中路" })
    Check(Cue(s, "movement") && !Cue(s, "retreats"), "B09 direction and destination " + s);
foreach (var s in new[] { "守护神能打了，叫我", "守护神能打了喊我", "守护神能打了叫我" })
    Check(Cue(s, "notify") && !Cue(s, "vulnerable now"), "B07 request notification " + s);
foreach (var (sentence, answer) in new[] { ("Hold mid", "Hold mid."), ("FIGHT NOW!", "fight now！"), ("Get off the roof", "Get off the roof。") })
{
    var r = await Receive(sentence, answer);
    Check(r is { Done: true, Stage: "skipped", Text: "", Error: null }, "B05 punctuation-only duplicate " + sentence);
}
var cases = new[] { ("卖我", "卖我，快走"), ("等你弹反", "他在等你弹反，别用重拳"), ("打大怪", "快来打大怪"), ("bodyblock", "please bodyblock for me"), ("别打", "别打") };
var table = terms.All.ToList();
foreach (var (name, _) in cases)
{
    table.RemoveAll(t => t.Source == name); table.Add(new(name, "custom value", "custom value", "phrase"));
}
terms.Save(table.ToArray());
foreach (bool off in new[] { false, true, false })
{
    store.Save(store.Current with { DisabledTermSources = off ? cases.Select(x => x.Item1).ToArray() : [] });
    foreach (var (name, sentence) in cases)
    {
        var count = mock.Calls;
        if (name == "bodyblock") await Receive(sentence, "请帮我卡位");
        else await Send(sentence, "Move now");
        var hints = mock.Last.GetProperty("glossary").EnumerateArray().Where(t => t.GetProperty("source").GetString() == name).ToArray();
        Check(mock.Calls > count && (off ? hints.Length == 0 : hints.Length == 1 && hints[0].GetProperty("meaning").GetString() == "custom value"), "B11 " + (off ? "muted " : "active ") + name);
    }
}
foreach (var lang in new[] { "中文", "繁體中文", "简体中文", "普通话", "Chinese", "Chinese (Simplified)", "zh-Hans", "中文（繁体）" })
{
    var cfg = settings with { IncomingTargetLanguage = "custom", IncomingCustomLanguage = lang, IncomingCustomLanguageCode = "" };
    Check(TranslationLanguages.SkipChineseIncoming("快去中路", cfg), "B12 name " + lang);
    Check(!TranslationLanguages.SkipChineseIncoming("快去中路", cfg with { IncomingCustomLanguageCode = "en" }), "B12 explicit service code takes priority " + lang);
}
Check(!TranslationLanguages.SkipChineseIncoming("快撤", settings with { IncomingTargetLanguage = "custom", IncomingCustomLanguage = "日语" }), "B12 other custom language");
Check(new ConfigStore(Path.Combine(folder, "new-profile"), apiOnly: true).Current.OutgoingHotkey == "Enter", "B13 local edition default");
store.Save(store.Current with { OutgoingHotkey = "LAlt+Space" });
Check(new ConfigStore(folder, apiOnly: true).Current.OutgoingHotkey == "LAlt+Space", "B13 saved custom hotkey retained");
store.Save(store.Current with { OutgoingHotkey = "Enter" });
var failed = await Receive("hold blue right now", "", "503");
Check(failed is { Done: true, Stage: "failed", Text: "", Error: not null }, "B14 correct terminal failure state");
Check(failed.ForGame() is { Stage: "failed", Text: "〔同频 · 翻译失败〕", Done: true, Revision: > 0 } && failed.Text.Length == 0, "B14 fixed client label, diagnostics kept separate");
var next = await Receive("let's go blue now", "去蓝线");
Check(next.Stage == "quality" && next.Error == null, "B14 next line recovers");
var telemetry = new LlmTelemetry(); var ids = new List<string>();
var pending = telemetry.Begin(settings, false, 0);
for (int i = 0; i < 160; i++)
{
    var trace = telemetry.Begin(settings, i % 2 == 1, 0); ids.Add(trace.Id); trace.Finish("done");
}
Check(telemetry.Recent.Select(t => t.Id).SequenceEqual(ids.TakeLast(12).Reverse()), "B15 recent still ordered after 160 calls");
Check(JsonSerializer.SerializeToElement(telemetry.Summary).GetProperty("waiting").GetInt32() == 1, "B15 oldest active is not displaced by done");
pending.Finish("done");
Parallel.For(0, 200, i => { var t = telemetry.Begin(settings, false, 0); t.Finish("done"); _ = telemetry.Recent; });
var last = telemetry.Begin(settings, true, 1); last.Finish("done");
Check(telemetry.Recent[0].Id == last.Id && telemetry.Recent.Select(t => t.Id).Distinct().Count() == 12, "B15 concurrent tail bounded and current");
Console.WriteLine($"TOTAL {n - errors}/{n}, failed {errors}"); return errors == 0 ? 0 : 1;
sealed class Mock : HttpMessageHandler
{
    public string Control = "stop", Reply = "OK"; public int Calls;
    public JsonElement Last; public string Instruction = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        using var j = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var msgs = j.RootElement.GetProperty("messages"); Instruction = msgs[0].GetProperty("content").GetString()!;
        using var last = JsonDocument.Parse(msgs[msgs.GetArrayLength() - 1].GetProperty("content").GetString()!);
        Last = last.RootElement.Clone();
        var json = Control.StartsWith("json-"); string body;
        if (Control == "503") return new(HttpStatusCode.ServiceUnavailable);
        if (json)
        {
            var choice = new Dictionary<string, object?> { { "message", new { content = Reply } } };
            if (Control != "json-missing") choice["finish_reason"] = Control switch { "json-null" => null, "json-error" => "error", "json-tool" => "tool_calls", _ => "stop" };
            var response = new Dictionary<string, object> { { "choices", new[] { choice } } };
            if (Control == "json-root-error") response["error"] = new { message = "not valid" };
            body = JsonSerializer.Serialize(response);
        }
        else
        {
            string Chunk(object delta, string? finish) => "data: " + JsonSerializer.Serialize(new { choices = new[] { new { index = 0, delta, finish_reason = finish } } }) + "\n\n";
            body = Chunk(new { content = Reply }, null) + Chunk(new { }, Control switch { "noend" => "stop", "blank" => "", "two-finishes" => "error", _ => Control });
            if (Control == "two-finishes") body += Chunk(new { }, "stop");
            if (Control != "noend") body += "data: [DONE]\n\n";
        }
        return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, json ? "application/json" : "text/event-stream") };
    }
}
