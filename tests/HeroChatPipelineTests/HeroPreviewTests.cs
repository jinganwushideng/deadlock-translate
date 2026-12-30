using System.Text.Json;
using DeadlockTranslate;

internal static class HeroPreviewTests
{
    internal static async Task Run(string path, string root, Terms terms, TermIcons icons,
        Translators translators, Settings settings)
    {
        using var catalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "hero-correction.json")));
        var heroes = catalog.RootElement.GetProperty("heroes").EnumerateArray()
            .ToDictionary(h => h.GetProperty("english").GetString()!, h => h.GetProperty("chinese").GetString()!);
        int rosterCount = heroes.Count;
        foreach (var extra in catalog.RootElement.GetProperty("localizedOnly").EnumerateObject())
        {
            Check(!Terms.IsCanonicalHeroName(extra.Name), "localized-only name entered roster: " + extra.Name);
            heroes.Add(extra.Name, extra.Value.GetString()!);
        }
        Check(heroes.Count >= 44 && heroes["Paige"] == "佩吉", "hero catalog is incomplete");
        int checkedCases = 0, aliases = 0, standalone = 0, sends = 0, receives = 0;
        // The very first incoming packet belongs to another player. There has
        // been no send, no translation memo and no self-echo to reuse.
        var coldDir = Directory.CreateDirectory(Path.Combine(root, "cold-hero-receive")).FullName;
        var store = new ConfigStore(coldDir);
        store.Save(store.Current with { HeroNameCorrection=false, Mode="quality", BilingualNames=true });
        var coldTerms = new Terms(coldDir, path, store);
        using var handler = new ChatFixture();
        using var http = new HttpClient(handler);
        using var cold = new Translators(store, coldTerms, http);
        await using var inbox = new JobEngine(store, cold);
        async Task VerifyIncoming(string input, string en)
        {
            var id = "other-" + ++receives;
            var expected = heroes[en] + "（" + en + "）";
            var view = inbox.Exchange("cold", [new(id, input, "peer", "team", IsSelf:false)], [id]).Single();
            Check(view.Done && view.Stage == "local" && view.Text == expected, "cold incoming " + input + " -> " + view.Stage + " " + view.Text);
            Check(await cold.Fast(input, store.Current with { BilingualNames=false }, default) == heroes[en] &&
                await cold.Quality(input, [], store.Current, default) == expected, "local receive routes " + input);
            Check(handler.Count == 0, "unexpected network attempt for " + input);
        }
        foreach (var name in new[] { "Paige", "paige", "PAIGE!", "peggy", "PEGGY", "PeGgY！" })
            await VerifyIncoming(name, "Paige");
        foreach (var en in heroes.Keys)
            foreach (var name in new[] { en, en.ToLowerInvariant() })
                await VerifyIncoming(name, en);
        foreach (var text in new[] { "7", "gt", "wolf", "lady", "Paige is my friend", "peggy123", "@Paige",
            "https://example.invalid/Paige", "silver medal", "wait seven seconds", "my pocket is empty" })
            Check(cold.LocalIncoming(text, store.Current) == null, "unexpected exact receive " + text);
        Check(cold.LocalIncoming("Paige", store.Current with { ModelOnly=true }) == null, "model-only route must remain opt-in");
        Check(cold.LocalIncoming("peggy", store.Current with { IncomingTargetLanguage="ja" }) == "Paige", "canonical international name");
        store.Save(store.Current with { DisabledTermSources=["Paige","peggy"] });
        Check(cold.LocalIncoming("Paige", store.Current) == null && cold.LocalIncoming("peggy", store.Current) == null,
            "incoming must respect muted hero terms");
        store.Save(store.Current with { DisabledTermSources=[] });
        coldTerms.Save(coldTerms.All.Select(t => t.Source == "Paige" ? t with { Target="个性佩吉" } : t).ToArray());
        Check(cold.LocalIncoming("paige", store.Current) == "个性佩吉（Paige）", "personal translation after a cold lookup");
        Check(handler.Count==0, "no network for direct name checks");
        void Verify(string input, string en, bool exact = false)
        {
            var cards = terms.DetectOutgoingHints(input, settings, icons);
            var hit = cards.FirstOrDefault(c => c.En == en);
            var icon = icons.Lookup(en);
            Check(hit != null && hit.Zh == heroes[en] && hit.Icon == icon.Icon && hit.Kind == icon.Kind &&
                (!exact || cards.Length == 1 && hit.Matched == input), $"incorrect card for {input} -> {en}");
            foreach (bool correct in new[] { true, false })
            {
                var chat = terms.PrepareHeroChat(input, correct, false, false, true);
                Check(chat.Prepared.Map.Values.Contains(en), $"missing protected name {input} -> {en}, correction={correct}");
            }
            checkedCases++;
        }
        async Task VerifyLocal(string input, string en)
        {
            Verify(input, en, true);
            Check(terms.DetectOutgoingHints(input, settings with {HeroNameCorrection=false}, icons).Single().En == en,
                "exact name depends on typo correction: " + input);
            foreach (bool fast in new[] {true, false})
            {
                var actual = await translators.TranslateOutgoing(input, settings with {OutgoingMode="quality"},
                    fast, CancellationToken.None);
                Check(actual == en, $"local send {input} expected {en}, got {actual}");
                sends++;
            }
        }
        foreach (var (en, zh) in heroes)
        {
            foreach (var input in new[] { zh, en, en.ToLowerInvariant(), en.ToUpperInvariant() })
                await VerifyLocal(input, en);
            foreach (var input in new[] { $"  {zh}！ ", $"{zh}来了", $"{zh}在右边", $"{zh}没大",
                $"{zh} 出一个天谴圣物", $"{en} no ult", $"focus {en}", $"{en} is coming", $"{en}在左边" })
                Verify(input, en);
            Check(terms.PrepareOutgoing(zh, terms.MatchOutgoing(zh)) == en, "normalization mismatch " + zh);
        }
        foreach (var term in terms.All.Where(t => t.Kind=="name" && heroes.ContainsKey(t.English) &&
            t.Source != t.English && t.Source != t.Target))
        {
            Verify(term.Source + "没大", term.English);
            aliases++;
            if (term.Ambiguous && !term.OutgoingStandalone) continue;
            await VerifyLocal(term.Source, term.English);
            standalone++;
        }
        foreach (var (input, en) in new[] {
            ("佩吉","Paige"), ("peggy","Paige"), ("PEGGY","Paige"), ("书虫","Paige"), ("奶妈","Paige"),
            ("阿紫","Violet"), ("啊紫","Violet"), ("婆婆","Baba"), ("骇瑞护士","Nurse Harrow"),
            ("护士","Nurse Harrow"), ("鼠王","Rat King"), ("棋手","Solomon"), ("下棋哥","Solomon"),
            ("丹尼","Deadman Danny"), ("Danny","Deadman Danny"), ("石像鬼妹","Ivy"), ("绿泥","Viscous") })
            Verify(input, en, true);
        foreach (var text in new[] { "我婆婆今天来家里", "我婆婆来了", "护士今天上夜班", "阿紫今天在看书",
            "我是一个书虫", "棋手的职业", "这个飞行员今天休息", "她是一名护士", "我的口袋空了", "佩吉今天去学校",
            "wait seven seconds", "my pocket is empty", "peggy is my friend", "silver medal", "7", "gt", "lady",
            "I use m&k instead of a controller", "护士有大事要忙", "婆婆在家里", "佩吉在学校", "my keyboard supports mnk",
            "https://example.invalid/佩吉", "www.example.invalid/Paige", "@佩吉", "#Paige", "@peggy", "support_peggy_77" })
        {
            var hints = terms.DetectOutgoingHints(text, settings, icons);
            var map = terms.PrepareHeroChat(text, true, false, false, true).Prepared.Map;
            Check(!hints.Any(h => heroes.ContainsKey(h.En)) && !map.Values.Any(heroes.ContainsKey), "ordinary or private input " + text);
        }
        foreach (var input in new[] { "对面的佩吉来了", "打佩吉", "选佩吉", "佩吉在哪", "佩吉呢？" })
            Verify(input, "Paige");
        foreach (var partial in new[] { "佩吉没", "佩吉在", "佩吉在右", "佩吉 出一", "Paige is", "Paige no u" })
            Check(terms.DetectOutgoingHints(partial, settings, icons).FirstOrDefault()?.En=="Paige" &&
                !terms.PrepareOutgoingNames(partial).Map.Values.Contains("Paige"), "draft-only cue " + partial);
        foreach (var input in new[] { "佩吉、婆婆", "佩吉和婆婆", "Paige Baba", "佩吉，婆婆在右边", "佩吉和婆婆来了", "peggy、佩吉、Baba" })
        {
            string[] expected = ["Paige","Baba"];
            Check(terms.DetectOutgoingHints(input, settings, icons).Select(h=>h.En).SequenceEqual(expected)
                && terms.PrepareOutgoingNames(input).Map.Values.Distinct().SequenceEqual(expected), "two heroes " + input);
        }
        const string many = "佩吉、婆婆、护士、阿紫、鼠王、蓝牛、薇妲";
        Check(terms.DetectOutgoingHints(many, settings, icons).Select(h=>h.En)
            .SequenceEqual(["Paige","Baba","Nurse Harrow","Violet","Rat King","Abrams"])
            && terms.PrepareOutgoingNames(many).Map.Count == 7, "six visible cards must not truncate a send");
        Check(terms.PrepareSelected("佩吉、婆婆", true, null, new(false, ["paige"]))
            .Prepared.Map.Values.SequenceEqual(["Baba"]), "cancel one of two heroes");
        var dir = Path.Combine(root,"hero-card-prefs");
        Directory.CreateDirectory(dir);
        var prefs = new ConfigStore(dir);
        var personal = new Terms(dir, path, prefs);
        prefs.Save(prefs.Current with { DisabledTermSources=["佩吉","peggy","婆婆"] });
        foreach (var input in new[] {"佩吉","peggy","婆婆没大"})
            Check(personal.DetectOutgoingHints(input, prefs.Current, icons).Length==0 &&
                personal.PrepareOutgoingNames(input).Map.Count==0, "disabled alias returned: " + input);
        Check(personal.DetectOutgoingHints("Paige", prefs.Current, icons).Single().En=="Paige",
            "disabled source must not disable siblings");
        prefs.Save(prefs.Current with {DisabledTermSources=[]});
        personal.Save([new("佩吉","本地叫法","MyPaige"),..personal.All.Where(t => t.Source!="佩吉")]);
        Check(personal.DetectOutgoingHints("佩吉", prefs.Current, icons).Single().En=="MyPaige" &&
            personal.PrepareOutgoingNames("佩吉").Map.Values.Single()=="MyPaige", "personal override lost");
        personal.Save(personal.All.Select(t=>t.Source=="护士" ? new Term("护士","自定义","PersonalNurse") : t).ToArray());
        Check(personal.DetectOutgoingHints("骇瑞护士", prefs.Current, icons).Single().En=="PersonalNurse" &&
            personal.PrepareOutgoingNames("骇瑞护士").Map.Values.Single()=="PersonalNurse", "personal alias overlaps a longer name");
        Console.WriteLine("HERO_PREVIEW " + JsonSerializer.Serialize(new {
            rosterCount, localized=heroes.Count, aliases, standalone, checkedCases, sends, receives, receiveRequests=handler.Count }));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
