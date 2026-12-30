using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeadlockTranslate;

if (args.Length != 1 || !File.Exists(args[0]))
    throw new ArgumentException("Pass the built-in terms.json file as the only argument.");

var root = Directory.CreateTempSubdirectory("hero-chat-pipeline-").FullName;
ReceiveHistoryTests.Run();
GameConfigurationTests.Run(Path.Combine(root, "config-snapshot"));
var profile = Path.Combine(root, "profile");
Directory.CreateDirectory(profile);
var settingsFile = Path.Combine(profile, "settings.json");
var ct = CancellationToken.None;
const string sender = "PrivateFixtureAccount";
const string callout = "蓝梦没大";
// Pure Han messages with a Chinese target bypass providers. Exercise receive
// correction, dispatch and caching with a mixed-language callout instead.
const string incomingCallout = "蓝梦没大 guys";

File.WriteAllText(settingsFile, """{"incomingScope":"all_players"}""");
var store = new ConfigStore(profile);
Check(new Settings().HeroNameCorrection && store.Current.HeroNameCorrection,
    "new and pre-feature profiles default to enabled");
var lite = LiteProfile.Open(profile);
Check(new ConfigStore(lite).Current.HeroNameCorrection, "new Lite profile inherits the enabled default");
var migration = Path.Combine(root, "migration");
Directory.CreateDirectory(migration);
File.WriteAllText(Path.Combine(migration, "settings.json"), """{"heroNameCorrection":false}""");
Check(!new ConfigStore(migration).Current.HeroNameCorrection, "unrelated profile migration preserves explicit false");
Check(!new ConfigStore(LiteProfile.Open(migration)).Current.HeroNameCorrection, "Full to Lite import preserves explicit false");
Check(!LiteProfile.Constrain(new Settings { HeroNameCorrection = false }).HeroNameCorrection, "Lite settings save preserves explicit false");

var terms = new Terms(profile, args[0]);
using var fixture = new ChatFixture();
using var http = new HttpClient(fixture);
using var translators = new Translators(store, terms, http);
var originalTerms = terms.ReadVersioned();
using (var optOut = new Translators(new ConfigStore(migration), terms, http))
    Check(optOut.WarmHeroCorrectionAsync().IsCompletedSuccessfully, "disabled profiles skip the background warmup");
var warming = translators.WarmHeroCorrectionAsync();
var concurrent = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() =>
    translators.LocalIncoming("微妲", store.Current))));
await warming;
Check(concurrent.All(value => value == "薇妲（Vindicta）"), "simultaneous first messages see complete glossary state");
Check(ReferenceEquals(warming, translators.WarmHeroCorrectionAsync()), "repeated startup requests reuse the same warmup");
store.Save(store.Current with {HeroNameCorrection=false});
Check(translators.LocalIncoming("微妲", store.Current) == null, "warm results cannot override opt-out");
store.Save(store.Current with {HeroNameCorrection=true});
Check(ReferenceEquals(warming, translators.WarmHeroCorrectionAsync()) &&
    terms.ReadVersioned().Tag == originalTerms.Tag && fixture.Count == 0,
    "re-enabling reuses warmup without network or glossary writes");
var live = terms.DraftHints("女巫", true);
Check(live.Items.Single() == new DraftTerm("薇妲","Vindicta"), "standalone hero nickname yields a bilingual card");
Check(terms.DraftHints("蓝牛和铜皮铁骨 蓝牛",true).Items.Select(t => t.En).SequenceEqual(["Abrams","Metal Skin"]),
    "distinct cards follow the text instead of dictionary order");
Check(terms.DraftHints("蓝梦没大",true).Items.Single() == new DraftTerm("岚梦","Haze") &&
      terms.DraftHints("蓝梦没大",false).Items.Length==0,"draft spelling respects the correction setting");
Check(terms.DraftHints("鸽子飞过窗前",true).Items.Length==0 && terms.DraftHints("这个故事里有个女巫",true).Items.Length==0 &&
      terms.DraftHints("focus Abarms",true).Items.Length==0, "no speculative enemy names or ordinary prose");
Check(terms.DraftHints("gg",true).Items.Single() == new DraftTerm("打得好","gg"), "clear bilingual phrase");
Check(terms.DraftHints("",true).Items.Length==0 && terms.DraftHints(new string('a',1025),true).Items.Length==0, "empty/oversize drafts are ignored");
var iconFile = Path.Combine(root, "live-icons.json");
File.WriteAllText(iconFile, """
{"entries":{"Vindicta":{"icon":"file://{images}/heroes/vindicta.psd","kind":"hero"},
"Armor Piercer":{"icon":"s2r://panorama/images/items/piercer.vtex","kind":"item"},
"Infernus":{"icon":"file://{images}/heroes/infernus.svg","kind":"hero"},
"Remote":{"icon":"https://example.invalid/image.png","kind":"hero"},
"Traversal":{"icon":"file://{images}/../image.png","kind":"item"},
"Backslash":{"icon":"file://{images}/items\\image.png","kind":"ability"},
"Encoded":{"icon":"s2r://panorama/images/%2e%2e/image.png","kind":"ability"}}}
""");
var icons = new TermIcons(iconFile);
{
    var dir=Path.Combine(root,"source-preferences");
    var prefs=new ConfigStore(dir);
    var filtered=new Terms(dir,args[0],prefs);
    var originalTag=filtered.ReadVersioned().Tag;
    var beforeRevision=filtered.Revision;
    var previous=filtered.MatchOutgoing("买闪现");
    Check(previous.Any(t=>t.English=="Warp Stone"),"stock alias exists before muting");
    prefs.Save(prefs.Current with {DisabledTermSources=[" 闪现 ","闪现"," gG ","GG"," ","运灵瓮","女巫"]});
    var restored=new ConfigStore(dir);
    Check(restored.Current.DisabledTermSources.SequenceEqual(["闪现","gG","运灵瓮","女巫"]) &&
        new ConfigStore(LiteProfile.Open(dir)).Current.DisabledTermSources.Length==4,"normalized preferences persist and migrate");
    Check(filtered.Revision>beforeRevision && filtered.ReadVersioned().Tag==originalTag &&
        filtered.All.Any(t=>t.Source=="闪现"),"preferences invalidate matching without editing the dictionary");
    foreach(var sample in new[]{"闪现","买闪现","我闪现过去","女巫没大","GG"}) {
        Check(filtered.DetectOutgoingHints(sample,prefs.Current,icons).Length==0 &&
            filtered.PrepareHeroChat(sample,true,false,false,true).Prepared.Map.Count==0 &&
            filtered.Match(sample).Length==0 && filtered.MatchOutgoing(sample).Length==0 &&
            filtered.Exact(sample,false)==null,"disabled source absent "+sample);
    }
    Check(filtered.Match("运灵瓮").All(t=>t.Source!="运灵瓮") &&
        filtered.DetectOutgoingHints("运灵瓮",prefs.Current,icons).All(t=>t.Matched!="运灵瓮") &&
        filtered.ExactChatPhrase("运灵瓮",TranslationLanguages.Presets[0])==null,"muting a phrase preserves independent shorter terms");
    Check(filtered.ExactChatPhrase("gg",TranslationLanguages.Presets[0])==null &&
        filtered.PrepareOutgoing("买闪现",previous)=="买闪现","no exact shortcut or stale outgoing glossary");
    foreach(var value in new[]{"买跳刀","传送石好了","Warp Stone"}) {
        Check(filtered.DetectOutgoingHints(value,prefs.Current,icons).Any(t=>t.En=="Warp Stone") &&
            filtered.PrepareHeroChat(value,true,false,false,true).Prepared.Map.Values.Contains("Warp Stone"),
            "sibling alias still works "+value);
    }
    Check(!JsonSerializer.Serialize(filtered.Preview(new("买闪现","outgoing"),prefs.Current)).Contains("Warp Stone"),
        "preview respects source preferences");
    var all=filtered.All;
    filtered.Save(all.Where(t=>t.Source!="闪现").ToArray());
    filtered.Save(all);
    var reopened=new Terms(dir,args[0],restored);
    Check(reopened.Match("闪现").Length==0 && reopened.All.Length==all.Length,"reset and restart preserve preference");
    restored.Save(restored.Current with {DisabledTermSources=["传送石"]});
    Check(reopened.MatchOutgoing("传送石").Length==0 && reopened.MatchOutgoing("闪现").Length>0,
        "derived target cannot restore muted source");
    restored.Save(restored.Current with {DisabledTermSources=[]});
    Check(reopened.MatchOutgoing("传送石").Any(t=>t.English=="Warp Stone"),"restore all");
    try { restored.Save(restored.Current with {DisabledTermSources=Enumerable.Range(0,501).Select(i=>i.ToString()).ToArray()});
          throw new Exception("too many muted sources accepted"); }
    catch(ArgumentException){Check(restored.Current.DisabledTermSources.Length==0,"reject oversize without changing preferences");}
}
var hintsSettings = new Settings { OutgoingTargetLanguage = "ru" };
Check(terms.DetectOutgoingHints("运灵瓮 女巫没大 反补 小火人 infernus 中路大怪 推线 gg",hintsSettings,icons)
        .Select(h=>h.En).SequenceEqual(["run urn","Vindicta","deny","Infernus","mid boss","push the wave"]),
    "real-time terms follow source order, share one six-card cap and deduplicate hero aliases");
Check(terms.DetectOutgoingHints("女巫!",hintsSettings,icons).Single() ==
        new OutgoingTermHint("女巫","薇妲","Vindicta","hero","file://{images}/heroes/vindicta.psd") &&
    terms.DetectOutgoingHints("女巫!",hintsSettings with {ChineseNameStyle="legacy"},icons).Single().Zh=="复仇女巫",
    "real-time terms retain matched input and honour either Chinese name style");
Check(terms.DetectOutgoingHints("运灵瓮",hintsSettings,icons).Single() ==
        new OutgoingTermHint("运灵瓮","运灵瓮","run urn","term",""),
    "bilingual phrases fall back to the term badge");
foreach (var ordinary in new[]{"decay","leech","apr","那个女巫没大变化","黑子","https://example.invalid/infernus","@infernus"})
    Check(terms.DetectOutgoingHints(ordinary,hintsSettings,icons).Length==0,$"no false live hint for {ordinary}");
Check(terms.DetectOutgoingHints("buy decay, build leech, rush apr",hintsSettings,icons)
        .Select(h=>h.En).SequenceEqual(["Decay","Leech","Armor Piercer"]) &&
    terms.DetectOutgoingHints("buy apr",hintsSettings,icons).Single().Kind=="item",
    "an explicit build command resolves ambiguous items and their native icons");
Check(new[]{"Remote","Traversal","Backslash","Encoded","Unknown"}.All(name=>icons.Lookup(name)==new TermIcons.Entry("","term")),
    "only valid game image paths are accepted");
foreach(var off in new[]{hintsSettings with {Enabled=false},hintsSettings with {OutgoingEnabled=false},hintsSettings with {OutgoingTermHints=false}})
    Check(terms.DetectOutgoingHints("女巫",off,icons).Length==0,"real-time detection follows all three switches");
Check(terms.DetectOutgoingHints("女巫",hintsSettings,icons,limit:0).Length==0 &&
    terms.DetectOutgoingHints("蓝梦没大",hintsSettings,icons).Single().Matched=="蓝梦" &&
    terms.DetectOutgoingHints("蓝梦没大",hintsSettings with {HeroNameCorrection=false},icons).Length==0,
    "real-time correction follows the existing correction setting and cap");
const string loadout = "微妲 出一个天谴圣物";
var stockIcons = new TermIcons(Path.Combine(Path.GetDirectoryName(args[0])!, "term-icons.json"));
await HeroPreviewTests.Run(args[0], root, terms, stockIcons, translators, store.Current);
Check(fixture.Count == 0, "all exact hero names and eligible aliases resolve without a request");
foreach (var (line, expected) in new (string, string[])[] {
    ("给蓝牛留个缴械，别交早了", ["Abrams"]),
    ("给蓝牛留个缴械装", ["Abrams", "Disarming Hex"]),
    ("买个缴械", ["Disarming Hex"]),
    ("留一件缴械", ["Disarming Hex"])
}) {
    var cards = terms.DetectOutgoingHints(line, hintsSettings, stockIcons).Select(card => card.En);
    var disarmNames = terms.PrepareHeroChat(line, true, false, false, true).Prepared.Map.Values;
    Check(cards.SequenceEqual(expected) && disarmNames.ToHashSet().SetEquals(expected), "disarm target and item context " + line);
}
var itemCalls=terms.All.Where(t=>t.OutgoingStandalone && HeroNameCorrection.LocalizedName(t.English)==null).ToArray();
Check(itemCalls.Length>=92, "item callout glossary present");
foreach(var alias in itemCalls) {
    foreach(var sample in new[]{alias.Source,"出"+alias.Source,"买个"+alias.Source,"来一个"+alias.Source+"行不行","微妲出一个"+alias.Source}) {
        var itemCards=terms.DetectOutgoingHints(sample,hintsSettings,stockIcons);
        var mapped=terms.PrepareHeroChat(sample,true,false,false,true).Prepared;
        Check(itemCards.LastOrDefault() is {Kind:"item",Icon.Length:>0} currentItem &&
            currentItem.En==alias.English && mapped.Map.Values.Contains(alias.English) &&
            (!sample.StartsWith("微妲") || itemCards[0].En=="Vindicta" && mapped.Map.Values.Contains("Vindicta")),
            "equipment card and send "+sample+" -> "+alias.English);
    }
}
foreach(var sentence in new[]{"来一个天谴行不行","来个天谴可以吗","天谴行不行","天谴能不能出","天谴怎么样","天谴这波还要不要先补啊","天谴现在可不可以直接出呀"}) {
    for(int i=sentence.IndexOf("天谴", StringComparison.Ordinal)+2;i<=sentence.Length;i++)
        Check(terms.DetectOutgoingHints(sentence[..i],hintsSettings,stockIcons).SingleOrDefault()?.En=="Cursed Relic",
            "keep request card "+sentence[..i]);
    Check(terms.PrepareHeroChat(sentence,true,false,false,true).Prepared.Map.Values.Contains("Cursed Relic"),"protect request "+sentence);
}
foreach(var request in new[]{"微妲来一个天谴行不行","微妲能不能整件驱散","微妲先来个法反"}) {
    for(int i=2;i<=request.Length;i++)
        Check(terms.DetectOutgoingHints(request[..i],hintsSettings,stockIcons).FirstOrDefault()?.En=="Vindicta","hero through request "+request[..i]);
}
EquipmentRelationStress.Run(itemCalls, VerifyRelation);

// Cross both screenshots with punctuation, word order and every guarded alias.
void VerifyRelation(string sample,params string[] expected) {
    var cards=terms.DetectOutgoingHints(sample,hintsSettings,stockIcons).Select(h=>h.En).ToArray();
    var sent=terms.PrepareHeroChat(sample,true,false,false,true).Prepared.Map.Values.Distinct().ToArray();
    if(!cards.SequenceEqual(expected) || !sent.SequenceEqual(expected))
        throw new Exception($"{sample} expected {string.Join("/",expected)} got {string.Join("/",cards)} send {string.Join("/",sent)}");
}
foreach(var alias in itemCalls) {
    var first=alias.English=="Counterspell"?("驱散","Dispel Magic"):("法反","Counterspell");
    VerifyRelation($"飞天狙出个{first.Item1}防止{alias.Source}","Vindicta",first.Item2,alias.English);
}
foreach(var sep in new[]{"","、","，",", "," ","："," / ","　","…"}) {
    foreach(var verb in new[]{"防","防止","挡住","克制","应对","能不能解掉","用来反制","防止被对面的","先手躲开"}) {
        VerifyRelation($"飞天狙出个法反{sep}{verb}天谴","Vindicta","Counterspell","Cursed Relic");
        VerifyRelation($"飞天狙出驱散{sep}{verb}天锤","Vindicta","Dispel Magic","Knockdown");
        VerifyRelation($"驱散{sep}{verb}天谴","Dispel Magic","Cursed Relic");
    }
}
foreach(var sentence in new[]{"法反防止天谴","法反能不能挡住对面的天谴","法反用来反制天谴","法反防止被对面一个天谴秒了"}) {
    for(int i=2;i<=sentence.Length;i++)
        Check(terms.DetectOutgoingHints(sentence[..i],hintsSettings,stockIcons).FirstOrDefault()?.En=="Counterspell","keep relation "+sentence[..i]);
    VerifyRelation(sentence,"Counterspell","Cursed Relic");
}
VerifyRelation("天谴被法反挡了","Cursed Relic","Counterspell");
VerifyRelation("天谴用驱散解","Cursed Relic","Dispel Magic");
VerifyRelation("法术反制防天谴","Counterspell","Cursed Relic");
VerifyRelation("天锤被法反挡了","Knockdown","Counterspell");
VerifyRelation("出法反防天谴再补驱散","Counterspell","Cursed Relic","Dispel Magic");
VerifyRelation("出法反防天谴、法反挡羊刀","Counterspell","Cursed Relic");
VerifyRelation("拿什么解天谴","Cursed Relic");
VerifyRelation("法反能挡得住天谴吗","Counterspell","Cursed Relic");
VerifyRelation("法反能不能挡天谴和驱散啊？","Counterspell","Cursed Relic","Dispel Magic");
VerifyRelation("法反防止对面飞天狙的天谴","Counterspell","Vindicta","Cursed Relic");
VerifyRelation("出法反免得吃到天谴","Counterspell","Cursed Relic");
VerifyRelation("刷新一下");
VerifyRelation("回音太大了");
VerifyRelation("天谴怎么克制","Cursed Relic");
VerifyRelation("防对面的天谴","Cursed Relic");
VerifyRelation("出法反。防止遭天谴","Counterspell");
VerifyRelation("出法反防止刷新页面","Counterspell");
VerifyRelation("出法反防止驱散负面效果","Counterspell");
VerifyRelation("出法反防止@天谴","Counterspell");
VerifyRelation("去买铁板烧防止天谴");
VerifyRelation("无法反防止天谴");
VerifyRelation("要遭天谴怎么处理");
VerifyRelation("如何防止净化空气");
VerifyRelation("怎么处理回音太大");
VerifyRelation("出法反"+new string('啊',900)+"防止天谴","Counterspell");
var cancelSecond=terms.PrepareSelected("飞天狙出个法反防止天谴",true,null,new TermSelection(false,["Counterspell"]));
Check(cancelSecond.Prepared.Map.Values.SequenceEqual(["Vindicta","Cursed Relic"]),"independent relation cancellation");
const string shortList="法反和驱散";
for(int i=2;i<=shortList.Length;i++)
    Check(terms.DetectOutgoingHints(shortList[..i],hintsSettings,stockIcons).FirstOrDefault()?.En=="Counterspell","keep first abbreviation while typing "+shortList[..i]);
foreach(var (sample,expected) in new (string,string[])[]{
    ("微妲来一个天谴行不行",["Vindicta","Cursed Relic"]),
    ("能不能来个法反",["Counterspell"]),("麻烦整件驱散吧",["Dispel Magic"]),
    ("来个天谴、驱散、法反行不行？",["Cursed Relic","Dispel Magic","Counterspell"]),
    ("麻烦来法反",["Counterspell"]),("能不能安排一下驱散",["Dispel Magic"]),
    ("搞个跳刀好不好",["Warp Stone"]),("法反可以吗",["Counterspell"]),("驱散要不要出",["Dispel Magic"]),
    ("来 1 个 天谴 行不行",["Cursed Relic"]),("给我来把羊刀",["Cursed Relic"]),
    ("法反，驱散",["Counterspell","Dispel Magic"]),("法反和驱散",["Counterspell","Dispel Magic"]),
    ("法反驱散",["Counterspell","Dispel Magic"]),("法反/驱散",["Counterspell","Dispel Magic"]),
    ("微妲 出个法反再补个驱散",["Vindicta","Counterspell","Dispel Magic"]),
    ("女巫先出铜皮再出金身",["Vindicta","Metal Skin","Ethereal Shift"]),
    ("驱散魔法 法术反制 法反",["Dispel Magic","Counterspell"]),
    ("大电锤 电锤",["Capacitor","Tesla Bullets"]),("他法反交了",["Counterspell"]),
    ("买个天谴，出跳刀、缴械、黑皇、战鼓、紫怨",["Cursed Relic","Warp Stone","Disarming Hex","Unstoppable","Heroic Aura","Focus Lens"])}) {
    var found=terms.DetectOutgoingHints(sample,hintsSettings,stockIcons).Select(c=>c.En);
    var protectedItems=terms.PrepareHeroChat(sample,true,false,false,true).Prepared.Map.Values.Distinct();
    Check(found.SequenceEqual(expected)&&protectedItems.SequenceEqual(expected),"combined "+sample+" got "+string.Join("/",found)+" send "+string.Join("/",protectedItems));
}
foreach(var sample in new[]{"遭天谴了","真是天谴","要遭天谴行不行","来一个铁板烧","来个刷新页面","来个净化空气的办法","来个驱散负面效果的方法","来个吹风机","听见回音了吗","天谴行不行得通","无法反击","没办法反打","我没办法反","驱散负面效果","要驱散负面效果","我要刷新页面","去买铁板烧","净化空气","他被缴械了","金身雕像很好看","铁板烧","刷新页面","@法反","https://example.org/驱散"}) {
    var noMatch=terms.PrepareHeroChat(sample,true,false,false,true).Prepared;
    Check(terms.DetectOutgoingHints(sample,hintsSettings,stockIcons).Length==0 &&
        noMatch.Map.Count==0 && !noMatch.Hints.Any(h=>h.OutgoingStandalone),"avoid false item "+sample);
}
for (var i = 2; i <= loadout.Length; ++i)
    Check(terms.DetectOutgoingHints(loadout[..i], hintsSettings, stockIcons).FirstOrDefault()?.En=="Vindicta",
        "typing keeps the first card " + loadout[..i]);
foreach (var draft in new[] {loadout, "微妲出一个天谴圣物", "微妲，买件天谴圣物", "微妲 先买 天谴圣物", "女巫 出一个天谴圣物",
    "微妲 天谴圣物", "微妲 buy Cursed Relic", "微妲 出一个天谴圣物 薇妲"})
{
    var cards = terms.DetectOutgoingHints(draft,hintsSettings,stockIcons);
    Check(cards.Select(x=>x.En).SequenceEqual(["Vindicta","Cursed Relic"]) &&
        cards[0].Kind=="hero" && cards[1].Kind=="item" && cards.All(x=>x.Icon.Length>0), "hero and item icons " + draft);
}
Check(terms.DetectOutgoingHints(loadout,hintsSettings with {HeroNameCorrection=false},stockIcons)
    .Select(x=>x.En).SequenceEqual(["Cursed Relic"]), "disabling correction keeps only the item");
Check(terms.DetectOutgoingHints("微妲 蓝梦没大",hintsSettings,stockIcons)
    .Select(x=>x.En).SequenceEqual(["Vindicta","Haze"]), "two addressed heroes");
Check(terms.DetectOutgoingHints("微妲，蓝梦 买铜皮铁骨",hintsSettings,stockIcons)
    .Select(x=>x.En).SequenceEqual(["Vindicta","Haze","Metal Skin"]), "two addressed heroes and purchase");
Check(terms.DetectOutgoingHints("蓝梦 买个苹果",hintsSettings,stockIcons).All(x=>x.En!="Haze"),
    "shopping outside a game is not an equipment callout");
var originalEntries=terms.All;
terms.Save([new("微妲","私人称呼","MyNickname"),..originalEntries]);
Check(terms.DetectOutgoingHints(loadout,hintsSettings,stockIcons).Select(x=>x.En).SequenceEqual(["MyNickname","Cursed Relic"]),
    "personal name wins in a purchase request");
terms.Save(originalEntries);
terms.Save([new("尖尖头","大和","Yamato"),new("专属叫法","私人术语","CustomTerm"),..originalEntries]);
Check(terms.DraftHints("尖尖头 Yamato 专属叫法",true).Items.Select(t=>t.En).SequenceEqual(["Yamato","CustomTerm"]),
    "personal aliases follow saves and deduplicate with official names");
Check(terms.DetectOutgoingHints("专属叫法",hintsSettings,icons).Single() ==
    new OutgoingTermHint("专属叫法","私人术语","CustomTerm","term",""),"live hints use the current personal glossary");
var many = terms.DraftHints("蓝牛 铜皮铁骨，微妲没大，尖尖头 专属叫法",true);
Check(many.More==1 && many.Items.Length==4 && many.Items.Last().En=="CustomTerm","bounded suggestions keep the newest match");
terms.Save(originalEntries);
Check(terms.DraftHints("专属叫法",true).Items.Length==0 && fixture.Count==0,"removed entries vanish, no requests");
await using var engine = new JobEngine(store, translators);
await using var outgoing = new OutgoingService(store, translators, context:engine.OutgoingContext);

foreach (var (source, chinese, english) in new[]
{
    ("蓝梦", "岚梦", "Haze"),
    ("微妲", "薇妲", "Vindicta"),
    ("亚马拖", "大和", "Yamato"),
    ("Yamto", "大和", "Yamato"),
    ("Yamtao", "大和", "Yamato"),
    ("Infernusss", "炽焱", "Infernus")
})
{
    var settings = store.Current with { OutgoingMode = "quality" };
    Check(await translators.TranslateOutgoing(source, settings, false, ct) == english, $"local quality send for {source}");
    Check(await translators.TranslateOutgoing(source, settings, true, ct) == english, $"local free send for {source}");
    bool skip = source.Any(c=>c is >= '\u3400' and <= '\u9fff');
    Check(translators.LocalIncoming(source, settings) == $"{chinese}（{english}）", $"local bilingual correction for {source}");
    Check(await translators.Quality(source, [], settings, ct) == (skip ? source : $"{chinese}（{english}）"), $"local bilingual quality receive for {source}");
    Check(await translators.Fast(source, settings with { BilingualNames = false }, ct) == (skip ? source : chinese), $"local free receive for {source}");
}
Check(fixture.Count == 0, "high-confidence name-only corrections use no request without provider keys");

var pureReceive = engine.Exchange("match", [new("pure", "蓝梦", sender, "team")], []).Single();
Check(pureReceive.Done && pureReceive.Stage=="skipped" && fixture.Count==0, "pure Chinese skips correction and requests");
var localReceive = engine.Exchange("match", [new("single", "Yamto", sender, "team")], []).Single();
Check(localReceive.Done && localReceive.Stage == "local" && localReceive.Text == "大和（Yamato）",
    "game receive engine completes a name-only correction without enqueueing either provider");
outgoing.Exchange("match", [new("bilingual", "微妲", "team", "bilingual")], []);
var bilingual = await SendDone("bilingual");
Check(bilingual.Original == "微妲" && bilingual.SendText == "微妲 | Vindicta" && fixture.Count == 0,
    "game send engine preserves the original half of a bilingual message");
outgoing.Exchange("match", [], ["bilingual"]);

var legacy = store.Current with { ChineseNameStyle = "legacy" };
Check(translators.LocalIncoming("蓝梦", legacy) == "暗影（Haze）", "legacy hero display survives correction");
Check(await translators.Quality("蓝梦", [], legacy with { IncomingTargetLanguage = "ja" }, ct) == "Haze",
    "international receive uses the established canonical English name");

store.Save(store.Current with { IncomingSkipChinese = true });
var skipped = engine.Exchange("match", [new("skipped", callout, sender, "team"), new("own", "Yamto", sender, "team", true)], []);
Check(skipped.All(job => job.Stage == "skipped" && job.Done) && fixture.Count == 0,
    "existing skip-Chinese and context-only filters run before correction");
Check(engine.OutgoingContext("match", "team", store.Current with { OutgoingUseContext = true }).Contains(callout),
    "channel history retains the original string");

store.Save(store.Current with
{
    IncomingSkipChinese = false,
    Mode = "fast",
    FastProvider = "azure",
    AzureKey = "fixture-key",
    LlmBaseUrl = "https://fixture.invalid/v1",
    LlmKey = "fixture-key",
    LlmStreaming = false,
    OutgoingMode = "quality",
    VoiceInputEnabled = true,
    OutgoingFallbackFast = true
});
var enabled = store.Current;
var disabled = enabled with { HeroNameCorrection = false };

var count = fixture.Count;
var received = await Receive("free1");
Check(received.Text == "岚梦（Haze）没大 guys" && fixture.Last.Current == "DLTERM0X没大 guys" && fixture.Count == count + 1,
    "free receive protects the corrected name with the existing placeholder path in one request");
await Receive("free2");
Check(fixture.Count == count + 1, "free receive reuses its result within the same correction setting and glossary");

store.Save(disabled);
received = await Receive("free3");
Check(received.Stage=="skipped" && received.Text.Length==0 && fixture.Last.Current == incomingCallout && fixture.Count == count + 2,
    "fast receive cache separates explicit off from on");
store.Save(enabled);
received = await Receive("free4");
Check(received.Text.StartsWith("岚梦", StringComparison.Ordinal) && fixture.Count == count + 2,
    "restoring on accesses only earlier matching fast entries");

count = fixture.Count;
var quality = await translators.Quality(incomingCallout, [], enabled, ct);
Check(quality == "岚梦（Haze）没大 guys" && fixture.Last.Current == "岚梦没大 guys"
    && fixture.Last.Names.SequenceEqual(["岚梦"]) && fixture.Count == count + 1,
    "quality receive places the corrected Chinese name in current and requiredNames once");
await translators.Quality(incomingCallout, [], enabled, ct);
Check(fixture.Count == count + 1, "quality receive caches the matching result");
Check(await translators.Quality(incomingCallout, [], disabled, ct) == incomingCallout
    && fixture.Last.Current == incomingCallout && fixture.Count == count + 2,
    "quality receive separates on and off settings even on the same settings-store revision");

count = fixture.Count;
fixture.NextOutput="Haze has no ult";
outgoing.Exchange("match", [new("callout", callout, "team", "bilingual")], []);
var sent = await SendDone("callout");
Check(sent.Original == callout && sent.SendText == "蓝梦没大 | Haze has no ult" && fixture.Last.Current == "Haze没大"
    && fixture.Last.Names.SequenceEqual(["Haze"]) && fixture.Count == count + 1,
    "typed quality send passes the corrected English name once and preserves the original");
outgoing.Exchange("match", [], ["callout"]);
await translators.TranslateOutgoing(callout, enabled, false, ct);
Check(fixture.Count == count + 1, "typed quality send uses its memoized result");
fixture.NextOutput="no ult";
Check(await translators.TranslateOutgoing(callout, disabled, false, ct) == "no ult"
    && fixture.Last.Current == callout && fixture.Count == count + 2,
    "quality send has separate enabled and disabled cache entries");
Check(await translators.TranslateOutgoing(callout, enabled, true, ct) == "Haze没大"
    && fixture.Last.Current == "DLTERM0X没大" && fixture.Count == count + 3,
    "free send protects the corrected name before the existing request");

count = fixture.Count;
fixture.NextOutput="Vindicta, buy Cursed Relic";
Check(await translators.TranslateOutgoing(loadout, enabled, false, ct) == "Vindicta, buy Cursed Relic" && fixture.Last.Current=="Vindicta 出一个Cursed Relic" &&
    fixture.Last.Names.ToHashSet().SetEquals(["Vindicta","Cursed Relic"]), "quality request protects both terms");
Check(await translators.TranslateOutgoing(loadout, enabled, true, ct) == "Vindicta 出一个Cursed Relic" &&
    fixture.Last.Current=="DLTERM0X 出一个DLTERM1X", "free request protects both terms");
count = fixture.Count;
var hintKeys = new DraftHintHotkeys();
hintKeys.Configure(hintsSettings);
hintKeys.Show(42,2);
bool Key(int number,KeyModifiers held,bool active=true,int flags=0) =>
    hintKeys.Process(48+number,flags,true,false,held,active,out var ticket) && ticket==42;
Check(!Key(1,KeyModifiers.RightAlt)&&!Key(3,KeyModifiers.LeftAlt)&&!Key(1,KeyModifiers.LeftAlt,false)&&
    !Key(1,KeyModifiers.LeftAlt,true,16)&&Key(1,KeyModifiers.LeftAlt)&&!Key(1,KeyModifiers.LeftAlt)&&
    hintKeys.Process(49,0,false,true,0,false,out _)&&Key(0,KeyModifiers.LeftAlt),"visible digits only, no repeat, key up paired");
hintKeys.RecoverRelease(_=>false);
hintKeys.Configure(hintsSettings with {OutgoingHotkey="Alt+1"});
Check(!Key(1,KeyModifiers.LeftAlt)&&Key(2,KeyModifiers.LeftAlt),"existing send binding wins");
hintKeys.RecoverRelease(_=>false);
hintKeys.Configure(hintsSettings with {OutgoingTermHintModifier="off"});
Check(!Key(1,KeyModifiers.LeftAlt),"disabled modifier");
hintKeys.Configure(hintsSettings with {OutgoingTermHintModifier="RCtrl"});
Check(Key(1,KeyModifiers.RightControl),"alternate modifier");
hintKeys.Show(0,0);
Check(!Key(2,KeyModifiers.RightControl),"closed hints");
var actions=new OutgoingLanguageHotkeys();
actions.Session("draft");
actions.Capture(1,100,0,42);actions.Capture(2,101);
Check(actions.Pending("draft",0,105) is [{HintSlot:0,HintTicket:42},{HintSlot:null}] &&
    actions.Pending("draft",1,105) is [{HintSlot:null}],"toggle and send ordered and acknowledged once");
const string comboItems="微妲出法反和驱散";
fixture.NextOutput="Vindicta, buy Counterspell and Dispel Magic";
Check(await translators.TranslateOutgoing(comboItems,enabled,false,ct)=="Vindicta, buy Counterspell and Dispel Magic" && fixture.Last.Current=="Vindicta出Counterspell和Dispel Magic" &&
    fixture.Last.Names.ToHashSet().SetEquals(["Vindicta","Counterspell","Dispel Magic"]), "combined equipment in quality request");
Check(await translators.TranslateOutgoing(comboItems,[],enabled,true,ct,null,new(false,["counterspell"]))=="Vindicta出法反和Dispel Magic" &&
    fixture.Last.Current=="DLTERM0X出法反和DLTERM1X","cancel a short item without dropping the other two");
var cancelHero = new TermSelection(false,["vindicta"]);
fixture.NextOutput="Please buy Cursed Relic";
outgoing.Exchange("match", [new("cancelhero",loadout,"team",TermSelection:cancelHero)], []);
var plainHero=await SendDone("cancelhero");
Check(plainHero.Original==loadout && plainHero.SendText=="Please buy Cursed Relic" && fixture.Last.Current=="微妲 出一个Cursed Relic" &&
    fixture.Last.Names.SequenceEqual(["Cursed Relic"]), "cancel hero in actual queued quality send");
outgoing.Exchange("match",[],["cancelhero"]);
Check(await translators.TranslateOutgoing(loadout,[],enabled,true,ct,null,cancelHero)=="微妲 出一个Cursed Relic" &&
    fixture.Last.Current=="微妲 出一个DLTERM0X", "fast provider also skips canceled hero");
fixture.NextOutput="Vindicta, buy the relic";
Check(await translators.TranslateOutgoing(loadout,[],enabled,false,ct,null,new(false,["Cursed Relic"]))=="Vindicta, buy the relic" && fixture.Last.Current=="Vindicta 出一个天谴圣物" &&
    fixture.Last.Names.SequenceEqual(["Vindicta"]), "cancel item independently");
fixture.NextOutput="get the item";
Check(await translators.TranslateOutgoing(loadout,[],enabled,false,ct,null,new(true,[]))=="get the item" &&
    fixture.Last.Current==loadout && fixture.Last.Names.Length==0,"disable all keeps original input and no required names");
Check(await translators.TranslateOutgoing(loadout,[],enabled,true,ct,null,new(true,["Vindicta"]))=="Vindicta 出一个天谴圣物",
    "restore only hero");
Check(await translators.TranslateOutgoing(loadout,enabled,false,ct)=="Vindicta, buy Cursed Relic","normal memo intact after cancellation");
fixture.FailNextQuality=true;
outgoing.Exchange("match",[new("hintfallback",loadout+"啊","team",TermSelection:cancelHero)],[]);
var fallbackResult=await SendDone("hintfallback");
Check(!fixture.FailNextQuality && fallbackResult.SendText=="微妲 出一个Cursed Relic啊" &&
    fixture.Last.Current=="微妲 出一个DLTERM0X啊","fallback keeps the original cancellation");
outgoing.Exchange("match",[],["hintfallback"]);
count=fixture.Count;
var bing = enabled with { FastProvider = "bing" };
Check(await translators.TranslateOutgoing("微妲没大", bing, true, ct) == "Vindicta没大"
    && fixture.Last.Host == "www.bing.com" && fixture.Last.Current == "DLTERM0X没大",
    "Bing free send uses the same protected input");
Check(await translators.Fast("亚马拖没大 guys", bing, ct) == "大和（Yamato）没大 guys"
    && fixture.Last.Host == "www.bing.com" && fixture.Count == count + 3,
    "Bing free receive shares the credential fetch and sends one translation request");

count = fixture.Count;
Check((await translators.TranslateBuildFast([callout], enabled, ct)).Single() == callout
    && fixture.Last.Current == callout && fixture.Count == count + 1,
    "build translation shares the free provider without chat correction");
await translators.Quality(incomingCallout, [], enabled, ct, "voice");
Check(fixture.Last.Current == callout && fixture.Count == count + 1,
    "voice recognition uses the unchanged translation and can reuse an equivalent uncorrected memo entry");
outgoing.Exchange("match", [], [], dictation:new(new("voice", "Yamto", "team"), enabled, true), voiceScope:true);
var voice = await SendDone("voice");
Check(voice.IsVoice && voice.Original == "Yamto" && fixture.Last.Current == "Yamto" && fixture.Count == count + 2,
    "dictated send goes through the existing provider even when the same typed message is handled locally");

count = fixture.Count;
foreach (var ordinary in new[] { "have", "hate", "hazel", "黑子", "网页", "这个故事里有个女巫" })
{
    var result = await translators.TranslateOutgoing(ordinary, enabled, true, ct);
    Check(result == ordinary && fixture.Last.Current == ordinary, $"ordinary text passes through unchanged for {ordinary}");
}
Check(fixture.Count == count + 6, "ordinary text follows the selected provider");

count = fixture.Count;
terms.Save([new("蓝梦", "自定义岚梦", "PersonalHaze"), ..terms.All]);
received = await Receive("free5");
Check(received.Text == "自定义岚梦（PersonalHaze）没大 guys" && fixture.Count == count + 1,
    "glossary edits change fast receive cache identity and override the prior correction");
Check(await translators.Quality(incomingCallout, [], enabled, ct) == "自定义岚梦（PersonalHaze）没大 guys"
    && fixture.Last.Names.SequenceEqual(["自定义岚梦"]) && fixture.Count == count + 2,
    "updated personal term bypasses the old quality receive result");
fixture.NextOutput="PersonalHaze has no ult";
Check(await translators.TranslateOutgoing(callout, enabled, false, ct) == "PersonalHaze has no ult" && fixture.Last.Current=="PersonalHaze没大"
    && fixture.Last.Names.SequenceEqual(["PersonalHaze"]) && fixture.Count == count + 3,
    "updated personal term bypasses the old quality send result");
Check(await translators.TranslateOutgoing("蓝梦", enabled, false, ct) == "PersonalHaze" && fixture.Count == count + 3,
    "personal exact names use the established local path");

// Only the test exchange receives a positive HUD verification. No live HUD is trusted yet.
string[] lineup = ["Abrams", "Bebop", "Calico", "Dynamo", "Grey Talon", "Haze", "Infernus", "Ivy", "Kelvin", "Lash", "McGinnis", "Vindicta"];
const string tactical = "focus Abarms";
var batch = new GameRequest("fixture-owner", 1, [new("line", tactical, sender, "team")], [],
    ClientVersion:BuildInfo.Version, ClientBuildId:BuildInfo.Id, ServerId:"fixture-server",
    HeroCorrectionRoster:JsonSerializer.SerializeToElement(lineup));
var production = new HeroRosterExchange("fixture-server", BuildInfo.Version, BuildInfo.Id,
    HeroRosterExchange.VerifyInstalledHud(Environment.ProcessPath!));
production.Observe(batch, "rev", false);
batch = batch with {Seq=2};
Check(production.Inspect(batch, enabled, "rev", true) == (false, null),
    "production never accepts a supplied roster or advertises the unverified HUD capability");
var handshake = new HeroRosterExchange("fixture-server", BuildInfo.Version, BuildInfo.Id, () => true);
Check(handshake.Inspect(batch, enabled, "rev", false) == (true,null), "new session must first negotiate");
handshake.Observe(batch, "rev", true);
Check(handshake.Inspect(batch, enabled, "rev", true).Roster == null, "replayed sequence has no roster");
batch = batch with {Seq=3};
var names = handshake.Inspect(batch, enabled, "rev", true).Roster;
Check(names != null && names.SequenceEqual(lineup), "trusted fixture accepts the matching packet only");
Check(handshake.Inspect(batch, disabled, "rev", true) == (false,null) &&
    handshake.Inspect(batch, enabled, "changed", true).Roster == null &&
    handshake.Inspect(batch, enabled, "rev", false).Roster == null, "opt-out, changed settings, expired owner block roster");
foreach (var rejected in new[] {
    batch with {Session="retired"}, batch with {ServerId="earlier"}, batch with {ClientBuildId="other"},
    batch with {ClientVersion=null}, batch with {Messages=[]}, batch with {Messages=[new("line",tactical,sender,"team",true)]},
    batch with {Messages=[new("line",tactical,sender,"lobby")]}, batch with {Outgoing=[new("send",tactical,"party")]},
    batch with {HeroCorrectionRoster=null}, batch with {HeroCorrectionRoster=JsonSerializer.SerializeToElement(lineup[..11])},
    batch with {HeroCorrectionRoster=JsonSerializer.SerializeToElement(lineup.Select(_=>"Abrams"))},
    batch with {HeroCorrectionRoster=JsonSerializer.SerializeToElement(lineup.Select(x=>x=="Ivy"?sender:x))},
    batch with {HeroCorrectionRoster=JsonSerializer.SerializeToElement(new {names=lineup})}
}) Check(handshake.Inspect(rejected, enabled, "rev", true).Roster == null, "reject unsafe or unrelated packet");
handshake.Observe(batch, "rev", true);
handshake.Observe(batch with {Seq=1}, "earlier", false);
Check(handshake.Inspect(batch with {Seq=4, HeroCorrectionRoster=null}, enabled, "rev", true).Roster == null &&
    handshake.Inspect(batch with {Seq=4, Messages=[], Outgoing=[new("send",tactical,"team")]}, enabled, "rev", true).Roster != null,
    "late observation cannot overwrite negotiation and no list carries to a missing packet");

count = fixture.Count;
var withNames = await Receive("roster1", tactical, names);
Check(withNames.Text == "focus 亚伯兰（Abrams）" && fixture.Last.Current == "focus DLTERM0X", "free receive uses packet correction");
Check((await Receive("roster1", tactical)).Text == withNames.Text && fixture.Count == count+1,
    "duplicate packet does not re-translate the original job");
Check((await Receive("roster2", tactical)) is {Stage:"skipped",Text:""} && fixture.Last.Current==tactical && fixture.Count == count+2, "no stale free result after loss of roster");
var qualityInput=translators.PrepareIncomingRosterChat(tactical,enabled,true,names);
Check(await translators.Quality(tactical, [], enabled, ct, qualityInput) == "focus 亚伯兰（Abrams）" &&
    fixture.Last.Names.SequenceEqual(["亚伯兰"]), "quality receive includes only the matched name");
Check(await translators.Quality(tactical, [], enabled, ct) == tactical, "quality receive memo does not revive a prior candidate");
outgoing.Exchange("match", [new("roster-send", tactical, "all", "bilingual")], [], roster:names);
var rosterSend = await SendDone("roster-send");
Check(rosterSend.Original == tactical && rosterSend.SendText == "focus Abarms | focus Abrams" &&
    rosterSend.Channel == "all" && fixture.Last.Names.SequenceEqual(["Abrams"]), "typed quality send keeps channel and original, sends just the matching name");
outgoing.Exchange("match", [], ["roster-send"]);
Check(await translators.TranslateOutgoing(tactical,enabled,false,ct) == tactical,
    "quality send memo excludes correction from a different packet");
terms.Save([new("Abarms","个人称呼","OwnName"),..terms.All]);
Check(await translators.Quality(tactical, [], enabled, ct, qualityInput) == "focus 个人称呼（OwnName）",
    "a newer personal glossary invalidates previously prepared corrections");
Check(engine.Exchange("next", [new("new","Yamto",sender,"team")], []).Single().Stage=="local" &&
      engine.Exchange("match", [new("late",tactical,sender,"team")], [], names).Length == 0 &&
      engine.IsCurrentSession("next"), "retired owner cannot enqueue an old roster or resurrect pending chat");
Check(fixture.Requests.All(r => !r.Body.Contains("McGinnis") && !r.Body.Contains("fixture-owner") &&
    !r.Body.Contains("heroCorrectionRoster")), "no roster, absent hero, or session metadata in any provider request");
Check(fixture.Requests.All(request => !request.Body.Contains(sender, StringComparison.Ordinal)),
    "game sender metadata never appears in provider bodies");
Console.WriteLine("Hero chat pipeline checks passed.");

async Task<JobView> Receive(string id, string message = incomingCallout, string[]? roster = null)
{
    var views = engine.Exchange("match", [new(id, message, sender, "team")], [], roster);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (!views.Single().Done)
    {
        await Task.Delay(10, timeout.Token);
        views = engine.Exchange("match", [], [id]);
    }
    var job = views.Single();
    if (job.Error != null) throw new InvalidOperationException(job.Error);
    return job;
}

async Task<OutgoingView> SendDone(string id)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (true)
    {
        var view = outgoing.Recent.Single(value => value.Id == id);
        if (view.State == "failed") throw new InvalidOperationException(view.Error);
        if (view.State == "ready") return view;
        await Task.Delay(10, timeout.Token);
    }
}

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}

sealed record CapturedRequest(string Host, string Body, string Current, string[] Names);

sealed class ChatFixture : HttpMessageHandler
{
    public ConcurrentQueue<CapturedRequest> Requests { get; } = new();
    public CapturedRequest Last => Requests.Last();
    public int Count => Requests.Count;
    public bool FailNextQuality;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var host = request.RequestUri?.Host ?? "";
        var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        if (host == "www.bing.com")
        {
            if (request.Method == HttpMethod.Get)
            {
                Requests.Enqueue(new(host, body, "", []));
                return new(HttpStatusCode.OK) { Content = new StringContent("params_AbusePreventionHelper = [123,\"fixture\"]; IG:\"fixture\"") };
            }
            var field = body.Split('&').Single(pair => pair.StartsWith("text=", StringComparison.Ordinal));
            var source = WebUtility.UrlDecode(field["text=".Length..]);
            Requests.Enqueue(new(host, body, source, []));
            return FastReply(source);
        }
        using var json = JsonDocument.Parse(body);
        if (host == "api.cognitive.microsofttranslator.com")
        {
            var source = json.RootElement[0].GetProperty("text").GetString()!;
            Requests.Enqueue(new(host, body, source, []));
            return FastReply(source);
        }
        if (host != "fixture.invalid") throw new InvalidOperationException($"Unexpected provider {host}");
        if(FailNextQuality){FailNextQuality=false;return new(HttpStatusCode.BadRequest);}
        using var prompt = JsonDocument.Parse(json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        var current = prompt.RootElement.GetProperty("current").GetString()!;
        var names = prompt.RootElement.GetProperty("requiredNames").EnumerateArray().Select(name => name.GetString()!).ToArray();
        Requests.Enqueue(new(host, body, current, names));
        var reply=NextOutput??current;NextOutput=null;
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { choices = new[] { new { message = new { content = reply }, finish_reason = "stop" } } })
        };
    }

    public string? NextOutput;
    private static HttpResponseMessage FastReply(string text) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new[] { new { translations = new[] { new { text } } } })
    };
}
