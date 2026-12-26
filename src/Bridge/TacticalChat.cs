using System.Text;

namespace DeadlockTranslate;

// Only complete, anchored calls are eligible. Partial, negated and compound calls
// pass to the configured translator rather than losing qualifiers or a second half.
internal static class TacticalChat
{
    private static readonly Dictionary<string, string> Incoming = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Outgoing = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Heroes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Items = new(StringComparer.OrdinalIgnoreCase) {
        "Counterspell","Healbane","Knockdown","Echo Shard","Slowing Hex","Cursed Relic","Rescue Beam","Warp Stone",
        "Divine Barrier","Ethereal Shift","Unstoppable","Return Fire","Metal Skin","Phantom Strike","Shadow Weave",
        "Dispel Magic","Spirit Burn","Soul Rebirth","Toxic Bullets","Decay","Silencer","Inhibitor","Refresher","Leech"
    };
    private static readonly (string Zh, string En)[] Lanes = [("左", "left"), ("中", "mid"), ("右", "right"), ("黄", "yellow"), ("蓝", "blue"), ("绿", "green"), ("紫", "purple")];
    private static readonly (string Zh, string En, string[] MoreZh, string[] MoreEn)[] HeroActions = [
        ("没大招","has no ult",["没大","大交了","交大了","大招交了"],["no ult","ult down","used ult","no ulti"]),
        ("有大招","has ult",["有大","大好了"],["has ultimate","ult ready","ult up"]),
        ("残血了","is low",["残了","残血","丝血"],["low","one hp","is one shot"]),
        ("消失了","is missing",["不见了","消失"],["missing","mia"]),
        ("阵亡了","is dead",["死了","没了"],["dead","down"]),
        ("在绕后","is flanking",["绕后了"],["flanking"])
    ];
    static TacticalChat()
    {
        using var reader = new StreamReader(typeof(TacticalChat).Assembly.GetManifestResourceStream("Local.Tactics.tsv")!, Encoding.UTF8);
        while (reader.ReadLine() is string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var fields = line.Split('\t');
            if (fields.Length != 2) throw new InvalidDataException("Invalid tactics table");
            Add(fields[0], fields[1]);
        }
        foreach (var pair in HeroTable.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Heroes.Add(pair.Trim());
        }
        foreach (var (cn, en) in Lanes)
        {
            Add($"推{cn}路|推{cn}线", $"Push {en} lane.|push {en}|push the {en} lane");
            Add($"守{cn}路|守{cn}线|回防{cn}路", $"Defend {en} lane.|def {en}|defend {en}|defend the {en} lane");
            Add($"{cn}路需要支援|来{cn}路帮忙|帮{cn}路", $"Need help {en} lane!|help {en}|help {en} lane|help on {en}");
            Add($"{cn}路小心|小心{cn}路", $"Careful {en}!|watch {en} lane|careful {en} lane");
            Add($"我去{cn}路|我去{cn}线", $"I'm going {en} lane.|going {en} lane");
            Add($"{cn}路敌人消失了|{cn}路消失了", $"{char.ToUpperInvariant(en[0]) + en[1..]} missing!|{en} mia|mia {en}");
            Add($"拆{cn}路机甲|推{cn}路机甲", $"Take {en} walker.|push {en} walker|take the {en} walker");
            for (int n = 1; n <= 6; n++)
            {
                var digit = "零一二三四五六"[n];
                var word = new[] { "zero", "one", "two", "three", "four", "five", "six" }[n];
                Add($"{cn}路有{n}个敌人|{cn}路{n}个|{cn}路{digit}个|{cn}路有{n}个人|{cn}路有{digit}个人|{cn}路有{n}人", $"{n} on {en} lane.|{n} {en} lane|{word} on {en} lane|{n} on {en}");
                Add($"{n}个敌人在推{cn}路|他们{digit}个人在推{cn}路|对面{n}个推{cn}路", $"{n} pushing {en} lane.|{n} pushing {en}|{word} pushing {en}|{word} enemies are pushing the {en} lane|{n} enemies pushing {en}");
            }
        }
        for (int n = 1; n <= 180; n++)
        {
            var sec = n == 1 ? "second" : "seconds";
            Add($"我的大招还有{n}秒|我大还有{n}秒|我大{n}秒|我大招还有{n}秒|我还有{n}秒大招", $"My ult is up in {n}s.|my ult in {n}|my ult in {n}s|my ult in {n} {sec}|my ult is up in {n} {sec}");
            Add($"大招还有{n}秒|大招{n}秒|大还有{n}秒", $"Ult in {n}s.|ult in {n}|ult in {n} {sec}");
            Add($"我还要{n}秒复活|我{n}秒复活|我还要{n}秒才能复活|我还有{n}秒复活", $"I respawn in {n}s.|i respawn in {n} {sec}|respawning in {n}|respawning in {n}s");
            Add($"等我{n}秒|再等我{n}秒", $"Give me {n}s.|give me {n} {sec}|wait for me {n}s");
            Add($"等{n}秒|等一下{n}秒", $"Wait {n}s.|wait {n} {sec}");
        }
        Add("我还要10秒复活|我还要十秒才能复活|我十秒复活", "I respawn in 10s.");
        Add("他们三个人在左路，快来帮忙|左路三个快来帮忙", "Three left lane, need help!");
        Add("别开，还有十秒大招|先别打，我的大招还要十秒", "Don't fight yet, my ult is up in 10s.");
    }
    internal static int Count => Incoming.Count + Outgoing.Count;
    internal const string HeroTable = """
Abrams
Apollo
Bebop
Billy
Calico
Celeste
Deadman Danny
Drifter
Dynamo
Graves
Grey Talon
Haze
Holliday
Infernus
Ivy
Kelvin
Lady Geist
Lash
McGinnis
Mina
Mirage
Mo & Krill
Nurse Harrow
Paige
Paradox
Pocket
Rat King
Rem
Seven
Shiv
Silver
Sinclair
Solomon
The Doorman
Venator
Victor
Vindicta
Viscous
Vyper
Warden
Wraith
Yamato
""";
    private static string Normalize(string v)
    {
        var s = v.Normalize(NormalizationForm.FormKC).Replace('’', '\'').Trim().TrimEnd('.', '!', '。').Trim();
        return string.Join(" ", s.Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
    private static string Key(string s, bool outgoing)
    {
        s = Normalize(s);
        // Spaces between Han characters are optional. Never merge digit groups.
        if (!outgoing) return s;
        if (s.Contains(' ') && s.Any(char.IsDigit))
        {
            for (int i = 1; i < s.Length - 1; i++) if (s[i] == ' ' && char.IsDigit(s[i - 1]) && char.IsDigit(s[i + 1])) return s;
        }
        return s.Replace(" ", "");
    }
    private static void Add(string zh, string en)
    {
        var a = zh.Split('|'); var b = en.Split('|');
        foreach (var v in a) Insert(Outgoing, Key(v, true), b[0]);
        foreach (var v in b) Insert(Incoming, Key(v, false), a[0]);
        static void Insert(Dictionary<string, string> map, string key, string value)
        {
            if (key.Length == 0 || value.Length == 0) throw new InvalidDataException("Empty tactical phrase");
            if (!map.TryAdd(key, value) && map[key] != value) throw new InvalidDataException("Conflicting tactical phrase: " + key);
        }
    }
    internal static bool Simple(string s)
    {
        if (s.Length > 48 || s.Length == 0 || s.IndexOfAny(['?', '？', ':', ';', ',', '，', '/', '\n']) >= 0) return false;
        var tokens = Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is 0 or > 7) return false;
        foreach (var t in tokens)
        {
            if (t.ToLowerInvariant() is "if" or "unless" or "but" or "because" or "instead" or "after" or "before"
                or "until" or "while" or "when" or "he" or "she" or "him" or "her" or "it" or "there" or "that"
                or "why" or "not" or "don't" or "dont" or "can't" or "cant" or "never" or "without" or "except"
                or "urn" or "rejuv" or "boss" or "midboss" or "patron" or "int" or "diff" or "ff" or "fed") return false;
            if (t.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '\'' && c != '-')) return false;
        }
        return true;
    }
    internal static string? TryCall(string text, bool outgoing, Settings settings, Func<string, Term?> resolve)
    {
        if (text is not { Length: > 0 and <= 150 } || text.Any(char.IsControl)) return null;
        var key = Key(text, outgoing);
        if (key.Length == 0 || settings.DisabledTermSources.Any(x => x.Length != 0 &&
            (key.Contains(x, StringComparison.OrdinalIgnoreCase) || text.Contains(x, StringComparison.OrdinalIgnoreCase)))) return null;
        var calls = outgoing ? Outgoing : Incoming;
        if (calls.TryGetValue(key, out var fixedCall)) return fixedCall;
        if (key.EndsWith('?')) return null;
        // Resolve game names only in bounded, unambiguous command templates.
        string? Name(string v, bool hero)
        {
            var term = resolve(v);
            if (term is not { Kind: "name", English.Length: > 0 }) return null;
            if (!(hero ? Heroes.Contains(term.English) : Items.Contains(term.English))) return null;
            if (settings.DisabledTermSources.Contains(term.English, StringComparer.OrdinalIgnoreCase)) return null;
            if (outgoing) return term.English;
            var cn = settings.ChineseNameStyle == "legacy" && !string.IsNullOrEmpty(term.LegacyTarget) ? term.LegacyTarget : term.Target;
            return settings.BilingualNames ? cn + " (" + term.English + ")" : cn;
        }
        if (outgoing)
        {
            foreach (var (cn, en, more, _) in HeroActions)
            {
                foreach (var v in more.Prepend(cn)) if (key.EndsWith(v, StringComparison.Ordinal) && Name(key[..^v.Length], true) is { } name) return name + " " + en + ".";
            }
            foreach (var prefix in new[] { "集火", "先杀", "优先打" }) if (key.StartsWith(prefix, StringComparison.Ordinal) && Name(key[prefix.Length..], true) is { } name) return "Focus " + name + "!";
            foreach (var prefix in new[] { "买", "出", "快出", "需要出" }) if (key.StartsWith(prefix, StringComparison.Ordinal) && Name(key[prefix.Length..], false) is { } item) return "Buy " + item + ".";
        }
        else
        {
            foreach (var (cn, en, _, more) in HeroActions)
            {
                foreach (var v in more.Prepend(en)) if (key.EndsWith(" " + v, StringComparison.OrdinalIgnoreCase) && Name(key[..^(v.Length + 1)], true) is { } name) return name + cn;
            }
            if (key.StartsWith("focus ", StringComparison.OrdinalIgnoreCase) && Name(key[6..], true) is { } target) return "集火" + target;
            if (key.StartsWith("buy ", StringComparison.OrdinalIgnoreCase) && Name(key[4..], false) is { } item) return "出" + item;
        }
        return null;
    }
}

public sealed partial class Terms
{
    internal string? Tactical(string text, bool outgoing, Settings settings, bool hintOnly = false)
    {
        if ((!hintOnly && settings.Mode != "smart") || (outgoing ? settings.OutgoingTargetLanguage != "en" : settings.IncomingTargetLanguage != "zh-Hans")) return null;
        var snapshot = Volatile.Read(ref current);
        Term? Resolve(string input)
        {
            if (input.Length == 0) return null;
            if (snapshot.Exact.TryGetValue(input, out var exact)) return exact;
            if (outgoing)
            {
                var alias = snapshot.Outgoing.FirstOrDefault(t => t.Chinese == input && !t.Ambiguous);
                if (alias != null && snapshot.Exact.TryGetValue(alias.English, out var normalized)) return normalized;
            }
            return null;
        }
        return TacticalChat.TryCall(text, outgoing, settings, Resolve);
    }
}