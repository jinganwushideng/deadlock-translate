using System.Text.Json;
using DeadlockTranslate;

string[] roster = ["Abrams", "Bebop", "Calico", "Dynamo", "Grey Talon", "Haze", "Infernus", "Ivy", "Kelvin", "Lash", "McGinnis", "Vindicta"];
string[] official = [..roster, "Seven", "Calica"];
int passed = 0;

void Check(string description, bool condition)
{
    if (!condition) throw new InvalidOperationException(description);
    passed++;
}

void Verify(string input, string expected, string[]? names, bool enabled = true, Func<int,int,bool>? protectedSpan = null)
{
    var matches = HeroNameCorrection.TacticalEnglishMatches(input, names, official, protectedSpan ?? ((_, _) => false), enabled);
    var actual = input;
    foreach (var match in matches.Reverse())
        actual = actual[..match.Start] + match.English + actual[(match.Start + match.Length)..];
    Check($"'{input}': expected '{expected}', got '{actual}'", actual == expected);
}

// Tactical cases from the handoff, including the glossary callback and tied candidates.
Verify("focus Abarms!", "focus Abrams!", roster);
Verify("Bebopp has no ult", "Bebop has no ult", roster);
Verify("Calio used ultimate.", "Calico used ultimate.", roster);
Verify("focus Bebap", "focus Bebop", roster);
Verify("Focus Bebop", "Focus Bebop", roster);
Verify("focus Calica", "focus Calica", roster);
Verify("focus Calix", "focus Calix", [..roster.Take(11), "Calica"]);
Verify("focus Calic", "focus Calic", [..roster.Take(11), "Calica"]);
Verify("this sounds like Abarms", "this sounds like Abarms", roster);
Verify("focus flash", "focus flash", roster);
Verify("focus harder on the objective", "focus harder on the objective", roster);
Verify("@Ab arms", "@Ab arms", roster);
Verify("focus @Abarms", "focus @Abarms", roster);
Verify("focus Ab arms", "focus Ab arms", roster);
Verify("focus heAb arms", "focus heAb arms", roster);
Verify("focus Abarmss", "focus Abarmss", roster);
Verify("focus Abarmss.com", "focus Abarmss.com", roster);
Verify("focus Abarmss; focus Abarmss", "focus Abarmss; focus Abarmss", roster);
Verify("focus Abarmss; focus Abarm s", "focus Abarmss; focus Abarm s", roster);
Verify("focus Abarmss; focus Abarms", "focus Abarmss; focus Abrams", roster);
Verify("focus Abarmss", "focus Abarmss", roster, false);
Verify("focus Abarms", "focus Abarms", roster, false);
Verify("focus Abarms", "focus Abarms", null);
Verify("focus Abarms", "focus Abarms", roster[..11]);
Verify("focus Abarms", "focus Abarms", [..roster.Take(11), "Lash"]);
Verify("focus Abarms", "focus Abarms", [..roster.Take(11), "Unknown"]);
Verify("focus Abarms", "focus Abarms", roster, protectedSpan: (start,length) => start == 6 && length == 6);

if (args.Length == 0)
{
    Console.WriteLine($"PASS: {passed} synthetic tactical matcher cases.");
    return;
}
if (args.Length != 2 || !File.Exists(args[0]) || !Directory.Exists(args[1]))
    throw new ArgumentException("Supply the built-in terms.json path and the parent directory for the isolated profile.");
var profile = Path.Combine(args[1], "terms-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(profile);
var terms = new Terms(profile, args[0]);
var stock = terms.All;

void VerifyCorrection(string input, string expected, IReadOnlyCollection<string>? names = null, bool enabled = true)
{
    var actual = terms.CorrectHeroNames(input, enabled, names);
    Check($"'{input}': expected '{expected}', got '{actual.Text}'", actual.Text == expected);
    Check($"'{input}': unexpected correction revision", actual.Revision == terms.Revision);
}

Check("Catalog validates the official English roster", Terms.IsCanonicalHeroRoster(roster));
Check("Catalog accepts official multiword names but no glossary aliases",
    Terms.IsCanonicalHeroName("Grey Talon") && !Terms.IsCanonicalHeroName("gray talon") &&
    !Terms.IsCanonicalHeroName("薇妲") && !Terms.IsCanonicalHeroName(null));
Check("Catalog rejects missing and repeated names",
    !Terms.IsCanonicalHeroRoster(roster[..11]) &&
    !Terms.IsCanonicalHeroRoster([..roster.Take(11), "vindicta"]) &&
    !Terms.IsCanonicalHeroRoster([..roster.Take(11), "abrams"]) &&
    !Terms.IsCanonicalHeroRoster([..roster.Take(11), "Unknown"]));
Check("Shipped glossary has no disputed alias", stock.All(t => t.Source != "黑子"));
VerifyCorrection("蓝梦没大", "岚梦没大");
VerifyCorrection("微妲", "薇妲");
var heroCatalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(args[0])!, "hero-correction.json"))).RootElement;
bool HasHeroForm(string english, string source, bool contextOnly) => heroCatalog.GetProperty("heroes").EnumerateArray()
    .First(hero => hero.GetProperty("english").GetString() == english)
    .GetProperty("forms").EnumerateArray()
    .Any(form => form.GetProperty("source").GetString() == source && form.GetProperty("contextOnly").GetBoolean() == contextOnly);
Check("experimental hero correction catalog includes 阿紫", HasHeroForm("Violet", "阿紫", true));
Check("experimental hero correction catalog includes 婆婆", HasHeroForm("Baba", "婆婆", true));
Check("experimental hero correction catalog includes 护士", HasHeroForm("Nurse Harrow", "护士", true));
Check("experimental hero correction catalog includes 鼠王", HasHeroForm("Rat King", "鼠王", true));
VerifyCorrection("微妲 出一个天谴圣物","薇妲 出一个天谴圣物");
VerifyCorrection("微妲出个天谴圣物","薇妲出个天谴圣物");
VerifyCorrection("蓝梦 请先买一件铜皮铁骨","岚梦 请先买一件铜皮铁骨");
VerifyCorrection("亚马拖，补个天谴圣物","大和，补个天谴圣物");
VerifyCorrection("Yamto buy Cursed Relic","大和 buy Cursed Relic");
VerifyCorrection("微妲 蓝梦","薇妲 岚梦");
VerifyCorrection("微妲 买一件衣服","微妲 买一件衣服");
VerifyCorrection("微妲 出一个天谴圣物","微妲 出一个天谴圣物",enabled:false);
VerifyCorrection("蓝梦 出门了","蓝梦 出门了");
VerifyCorrection("@微妲 出一个天谴圣物","@微妲 出一个天谴圣物");
VerifyCorrection("https://test.invalid/微妲 出一个天谴圣物","https://test.invalid/微妲 出一个天谴圣物");
VerifyCorrection("蓝梦 出一个天","蓝梦 出一个天");
VerifyCorrection("亚马拖", "大和");
VerifyCorrection("Yamto", "大和");
VerifyCorrection("Yamtao", "大和");
VerifyCorrection("Infernusss", "炽焱");
VerifyCorrection("focus Yamto", "focus Yamto", roster);
VerifyCorrection("focus Yamto", "focus 大和", [..roster.Take(11), "Yamato"]);
VerifyCorrection("Yamto has no ult", "大和 has no ult", [..roster.Take(11), "Yamato"]);
VerifyCorrection("Yamto没大", "大和没大", [..roster.Take(11), "Yamato"]);
VerifyCorrection("focus Abarms", "focus Abarms");
VerifyCorrection("focus Abarms", "focus 亚伯兰", roster);
VerifyCorrection("focus Infernusss", "focus Infernusss", roster);
VerifyCorrection("focus Abarms", "focus Abarms", roster, false);
VerifyCorrection("蓝梦没大", "蓝梦没大", enabled: false);
foreach (var ordinary in new[]
{
    "比例", "比例没大变化", "门市", "门市在后面", "口袋", "黑子", "have", "hate", "hazel", "focus victory",
    "这个故事里有个女巫", "我梦见了蓝梦", "蓝梦没大变化", "this sounds like Yamto", "恭喜Yamto生日快乐",
    "focus @Abarms", "focus Abarms.net", "https://fixture.invalid/Abarms", "focus Abarms_123", "focus Abarms-123",
    "focus https://fixture.invalid/Abarms", "contact Abarms@example.invalid", "focus Abarms’99"
})
    VerifyCorrection(ordinary, ordinary, roster);

var chat = terms.PrepareHeroChat("微妲没大，蓝梦残血", true, true, true, true);
Check("Recognizes two corrected terms in the original text and keeps offsets",
    chat.Input.Corrections.Select(c => (c.Start,c.Length)).SequenceEqual([(0,2),(5,2)]) &&
    Terms.Restore(chat.Prepared.Text,chat.Prepared.Map) == "薇妲（Vindicta）没大，岚梦（Haze）残血");
Check("Correction and preparation share a revision", chat.Input.Revision == chat.Prepared.Revision);
Check("Existing outgoing standalone nickname remains explicit",
    Terms.Restore(terms.PrepareOutgoingNames("女巫！").Text,terms.PrepareOutgoingNames("女巫！").Map) == "Vindicta！");
Check("Standalone outgoing nickname is only applied in that context",
    terms.PrepareOutgoingNames("她写了个女巫故事").Map.Count == 0);

using (var preview = Preview(new("蓝梦没大", NameStyle: "legacy"), new()))
{
    var root = preview.RootElement;
    Check("Preview shows corrected text, source offsets and legacy display",
        root.GetProperty("correctedText").GetString() == "岚梦没大" &&
        root.GetProperty("corrections")[0].GetProperty("start").GetInt32() == 0 &&
        root.GetProperty("prepared").GetString() == "暗影（Haze）没大");
}
using (var preview = Preview(new("Yamto", Direction: "outgoing"), new() { HeroNameCorrection = false }))
    Check("Preview honors opt-out", preview.RootElement.GetProperty("corrections").GetArrayLength() == 0);

terms.Save([new("蓝梦", "私人叫法", "PersonalHero"), ..stock]);
VerifyCorrection("蓝梦没大", "蓝梦没大");
var aliasChat = terms.PrepareHeroChat("蓝梦没大", true, false, false, true);
Check("Personal name is used by glossary preparation",
    Terms.Restore(aliasChat.Prepared.Text,aliasChat.Prepared.Map) == "PersonalHero没大");
terms.Save([new("蓝梦没大", "私有暗号", "", "phrase"), new("岚梦残血", "只在纠错后才会出现", "FakeHero"), ..stock]);
VerifyCorrection("蓝梦没大", "蓝梦没大");
VerifyCorrection("蓝梦没大，撤退", "蓝梦没大，撤退");
chat = terms.PrepareHeroChat("蓝梦残血", true, false, false, true);
Check("Glossary candidates are selected from the original text",
    Terms.Restore(chat.Prepared.Text,chat.Prepared.Map) == "Haze残血");

terms.Save(stock.Select(t => t.Source == "岚梦" ? t with { Target = "自定岚梦" } : t).ToArray());
VerifyCorrection("蓝梦没大", "自定岚梦没大");
terms.Save(stock.Where(t => t.Source != "岚梦").ToArray());
VerifyCorrection("蓝梦没大", "蓝梦没大");
terms.Save(stock.Where(t => t.Source != "Yamato").ToArray());
VerifyCorrection("Yamto", "Yamto");
terms.Save([new("focus Abarms", "确切短语", "", "phrase"), ..stock]);
VerifyCorrection("focus Abarms; focus Calio", "focus Abarms; focus 卡厉可", roster);
terms.Save(stock);
VerifyCorrection("蓝梦没大", "岚梦没大");

// Both the new and the old display names are protected, even on subsequent occurrences.
terms.WarmHeroIndex();
var (_, previousTag) = terms.ReadVersioned();
terms.Save([new("Synthetic alias", "微妲", "CustomAlias", LegacyTarget:"蓝梦"), ..stock]);
VerifyCorrection("蓝梦没大，微妲残血，蓝梦残血", "蓝梦没大，微妲残血，蓝梦残血");
Check("A stale edit cannot replace the warmed index", !terms.TrySave(stock, previousTag, out _));
VerifyCorrection("微妲没大", "微妲没大");
terms.Save([new("yAMTO", "私人外号", "PrivateAlias"), ..stock]);
VerifyCorrection("focus Yamto", "focus Yamto", [..roster.Take(11), "Yamato"]);
VerifyCorrection("蓝梦没大，微妲残血，蓝梦残血", "岚梦没大，薇妲残血，岚梦残血");
terms.Save(stock);
VerifyCorrection("focus Yamto", "focus 大和", [..roster.Take(11), "Yamato"]);

// Keep per-message protection work bounded independently of dictionary size.
var large = stock.Concat(Enumerable.Range(0,5000-stock.Length)
    .Select(i => new Term($"extra{i}", $"条目{i}", $"extra{i}"))).ToArray();
terms.Save(large);
terms.WarmHeroIndex();
VerifyCorrection("蓝梦没大", "岚梦没大");
long allocated = GC.GetAllocatedBytesForCurrentThread();
for (var i=0;i<50;i++) terms.CorrectHeroNames("蓝梦没大");
Check("No per-message rebuild of the 5000-term protection set",
    GC.GetAllocatedBytesForCurrentThread() - allocated < 50 * 32768L);
terms.Save(stock);

Console.WriteLine($"PASS: {passed} matcher, shipped glossary and preview checks; no providers called.");

JsonDocument Preview(TermPreviewInput input, Settings settings) =>
    JsonDocument.Parse(JsonSerializer.Serialize(terms.Preview(input, settings), ConfigStore.Json));
