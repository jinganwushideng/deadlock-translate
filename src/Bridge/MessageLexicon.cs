using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

// The build combines authored chat terms with optional local game labels. Entries only
// contribute soft hints for the current message. Never feed them to name protection.
internal static partial class MessageLexicon
{
    internal const string Edition = "lexicon-v1";
    internal static string Hash => Catalog.Value.Digest;
    internal const int MaxHints = 6, MaxChars = 270;
    internal const int BuildMaxHints = 3, BuildMaxChars = 135;
    internal sealed record Sense(string Group, string Category, string Flag, string Word,
        string Zh, string En, string Hero, string Slot)
    {
        internal bool Risk => Flag is "粗口" or "攻击性" or "慎用" or "嘲讽";
        internal bool Historical => Flag is "旧称" || Category is "旧版装备" or "旧版名称";
        internal bool Name => Category is "英雄" or "装备" or "英雄技能" or "附加技能" or "节庆物品" or "旧版装备" or "旧版名称";
        internal string English => En.Length == 0 ? Word : En;
    }

    private sealed record Index(Dictionary<string, Sense[]> Entries, Dictionary<int, int[]> Lengths,
        int Count, int Shared, string Digest = "unavailable");
    private static readonly Lazy<Index> Catalog = new(Read);
    internal static int Count => Catalog.Value.Count;
    internal static int Keys => Catalog.Value.Entries.Count;
    internal static int Shared => Catalog.Value.Shared;
    internal static string State => Count == 0 ? "unavailable" : "loaded";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private static Index Read()
    {
        try
        {
            using var stream = typeof(MessageLexicon).Assembly.GetManifestResourceStream("Local.MessageTerms.tsv");
            if (stream == null || stream.Length is < 100 or > 4800000) return new([], [], 0, 0);
            var digest = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            var rows = new HashSet<string>(StringComparer.Ordinal);
            var index = new Dictionary<string, List<Sense>>(StringComparer.Ordinal);
            var prefix = new Dictionary<int, HashSet<int>>();
            while (reader.ReadLine() is string line)
            {
                string[] f = line.Split('\t');
                if (f.Length < 10 || !rows.Add(f[0]) || f[4].Length == 0 || f[5].Length == 0)
                    throw new InvalidDataException();
                var entry = new Sense(f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8]);
                foreach (var x in f.AsSpan(9))
                {
                    if (x.Length is 0 or > 155) throw new InvalidDataException();
                    if (!index.TryGetValue(x, out var senses)) index.Add(x, senses = []);
                    senses.Add(entry);
                    var id = (x[0] << 16) | (x.Length > 1 ? x[1] : 0);
                    if (!prefix.TryGetValue(id, out var lengths)) prefix.Add(id, lengths = []);
                    lengths.Add(x.Length);
                }
            }
            if (rows.Count == 0 || index.Count == 0) throw new InvalidDataException();
            return new(index.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal),
                prefix.ToDictionary(p => p.Key, p => p.Value.OrderDescending().ToArray()), rows.Count,
                index.Count(p => p.Value.Count > 1), digest);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            // Missing or damaged data must never disable the established translation route.
            return new([], [], 0, 0);
        }
    }

    // These patterns are fixed and non-backtracking. Bound work by input length
    // before matching so a CPU scheduling pause cannot discard the entire glossary.
    private static Regex Rx(string pattern) => new(pattern, RegexOptions.CultureInvariant |
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
    private static readonly Regex Identifiers = Rx(
        @"(?:https?://|www\.)[^\s，。！？、；]+|[\p{L}\d._%+-]+@[\w.-]+\.[a-z]{2,}|[@#][\p{L}\d_]+|\b(?:[a-z0-9-]+\.)+[a-z]{2,24}(?:/\S*)?|DLTERM\d+X");
    private static readonly Regex Whitespace = Rx(@"\s+");
    private static bool Han(char c) => c is >= '\u3400' and <= '\u9fff';
    private static bool Spaced(char c) => c == '_' || (!Han(c) && char.IsLetterOrDigit(c) &&
        c is not (>= '\u3040' and <= '\u30ff') and not (>= '\uac00' and <= '\ud7af'));
    private static bool Join(char c) => c is '\'' or '-' or '_' or '’';
    private static bool Boundary(string text, int i, int n)
    {
        int end = i + n;
        if (Spaced(text[i]) && i > 0 && (Spaced(text[i - 1]) ||
            (i >= 2 && Join(text[i - 1]) && Spaced(text[i - 2])))) return false;
        if (Spaced(text[end - 1]) && end < text.Length && (Spaced(text[end]) ||
            (end + 1 < text.Length && Join(text[end]) && Spaced(text[end + 1])))) return false;
        return true;
    }
    internal static bool ContainsWord(string text, string key)
    {
        if (key.Length == 0) return false;
        for (int pos = 0; pos < text.Length;)
        {
            int i = text.IndexOf(key, pos, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;
            if (Boundary(text, i, key.Length)) return true;
            pos = i + 1;
        }
        return false;
    }
    private static string Normalize(string original)
    {
        var normalized = original.Normalize(NormalizationForm.FormKC);
        if (normalized.Length > Terms.MaxChatInput) return "";
        var t = Whitespace.Replace(normalized.Replace('’', '\'')
            .Replace('‘', '\'').ToLowerInvariant(), " ").Trim();
        return Identifiers.Replace(t, "\u0001");
    }
    internal static string Repeat(string k)
    {
        if (k.Length < 3) return k;
        if (k[0] == '2' && k.AsSpan(1).IndexOfAnyExcept('3') < 0) return "233";
        if (k.StartsWith("lmao", StringComparison.Ordinal) && k.AsSpan(3).IndexOfAnyExcept('o') < 0) return "lmao";
        if (k.AsSpan().IndexOfAnyExcept(k[0]) >= 0) return k;
        return k[0] switch
        {
            '6' => "666",
            '5' => "555",
            'w' => "www",
            'z' => "zzz",
            '?' => "???",
            '哈' => "哈哈哈",
            'h' => "hhh",
            '啊' => "啊啊啊",
            'ᄏ' => "ᄏᄏ",
            'ᄒ' => "ᄒᄒ",
            _ => k
        };
    }
    internal static bool Indexed(string k) => Catalog.Value.Entries.ContainsKey(k);
    internal readonly record struct Word(int Offset, int Length, string Key, Sense[] Meanings);
    private static IEnumerable<Word> Scan(string s)
    {
        var catalog = Catalog.Value;
        var repeated = Repeat(s);
        if (repeated != s && catalog.Entries.TryGetValue(repeated, out var special))
        {
            yield return new(0, s.Length, repeated, special);
            yield break;
        }
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == ' ' || c == '\u0001' || char.IsLowSurrogate(c)) continue;
            if (i + 1 < s.Length && catalog.Lengths.TryGetValue((c << 16) | s[i + 1], out var sizes))
            {
                foreach (var len in sizes)
                {
                    if (i + len > s.Length || !Boundary(s, i, len)) continue;
                    if (!catalog.Entries.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(
                        s.AsSpan(i, len), out string? key, out Sense[]? senses)) continue;
                    yield return new(i, len, key, senses);
                }
            }
            if (catalog.Lengths.ContainsKey(c << 16) && Boundary(s, i, 1) && catalog.Entries.TryGetValue(c.ToString(), out var single))
                yield return new(i, 1, c.ToString(), single);
        }
    }

    // Context cues only rank a possible meaning. They never rewrite the player's text.
    private static readonly Regex Purchase = Rx(@"\b(?:buy|buying|bought|rush|sell|sold|items?|gear|slot|tier|build|builds|upgrade|equip|purchase|stacked)\b|买|出装|装备|补个|出个|先出|先做|卖掉|合成");
    private static readonly Regex Objective = Rx(@"\b(?:boss|pit|steal|contest|rejuv|rejuvenator|midboss|punch|objective|secure|finish|drop)\b|抢|开(?:打)?\s*mb|头目|复生石|抢石|下坑");
    private static readonly Regex Combat = Rx(@"\b(?:ult(?:i|s|imate)?|fight|engage|dive|lane|gank|team|bot|push|shield|souls?|damage|dash|knockdown|parry|trooper|cooldown|wave|defend|stack|dps|kill|feed|respawn|enemy|enemies|cd|dead|heal|hp|crit|melee|low|nerf|buff|farm|combo|focus|hook|zip|jungle)\b|团战|开团|打团|接团|没大|有大|大招|冷却|守塔|兵线|技能|对面|格挡|弹反|出装|残血|丝血|带线|支援|运瓮|复活|减疗|队友|掉线|血量");
    private static readonly Regex FileSize = Rx(@"\b\d+(?:[.]\d+)?\s*mb\b|\b(?:file|download|disk|storage|upload|gb|kb|megabytes?)\b|大小|下载|上传|文件|网速|硬盘");
    private static readonly Regex BossAction = Rx(@"\b(?:(?:take|do|on|started?|start|doing|starting|rush|go|hit|take|at|get|force|fight|check|sneak|contest|finish|push|fake|kill|killed|steal)\s+(?:the\s+)?mb|mb\s+(?:now|pit|up|alive|spawn|dead|down|time|fight|stolen|in \d+))\b");
    private static readonly Regex Apology = Rx(@"\b(?:sorry|my bad|oops|my fault|missed|misread|mistake|forgot|misclick|i (?:didn'?t|was|should|thought|had|got))\b|抱歉|我的锅");
    private static readonly Regex ImageCue = Rx(@"\b(?:send|sent|dm|post|screenshot|shot|pic|picture|upload|share|save|link|show)\b|截[图屏]|发图");
    private static readonly Regex Missing = Rx(@"\b(?:mid|blue|green|yellow|purple|lane|top|bot|care|careful|watch|behind|missing|mia|back|roam|danger|gank)\b|消失|没视野|注意|小心|[黄绿蓝紫中]路");
    private static readonly Regex Duration = Rx(@"\b(?:ult(?:imate)?|cooldown|cd|respawn|back|up|ready)\s+(?:is\s+)?(?:back\s+)?in\s+(\d{1,3})(?:\s*(s(?:ec(?:ond)?s?)?))?\b");
    private static readonly Regex OtherUnit = Rx(@"^\s*(?:[%:/]|[.,]\d|[–-]\s*\d|(?:ms|milliseconds?|min(?:ute)?s?|m|hrs?|hours?|days?|weeks?|months?|years?|games?|matches?|waves?|rounds?|turns?|levels?|km|feet|hp|souls?)\b|分|小时|天|年|周|局|轮)");
    private static bool ValidTimer(string s, Match timer)
    {
        if (!timer.Success) return false;
        if (timer.Groups[2].Success) return true;
        if (timer.Value.StartsWith("back ", StringComparison.Ordinal) || timer.Value.StartsWith("up ", StringComparison.Ordinal)) return false;
        return !OtherUnit.IsMatch(s.AsSpan(timer.Index + timer.Length));
    }
    private static readonly Regex SevenHero = Rx(@"\b(?:focus|kill|gank|silence|protect|save|stun)\s+(?:7|seven)\b|\b(?:7|seven)\s+(?:(?:has|used|no|is)\s+)?(?:no\s+)?(?:ult(?:i|imate)?|low|dead|fed|missing|behind|pushing|down|storm cloud|stun)\b|(?:7|seven)(?:没大|有大|大招|残血|消失|在后面)|(?:小心|集火|抓)(?:7|seven)");
    private static readonly Regex ClockOrMoney = Rx(@"\b(?:in|at|for|under|after|before|every|only|have|got|takes?)\s+(?:7|seven)\b|\b(?:7|seven)\s+(?:seconds?|secs?|s|minutes?|mins?|players?|souls?|hp|ms|pm|am|left|kills?)\b|(?:剩|还有|等|差)\s*7|7\s*[秒分点个人天块级]");
    private static readonly Regex Ready = Rx(@"\b(?:are\s+(?:we|you|u)|we|all|ready|queue|start|launch|team|everyone|both)\s+(?:all\s+)?(?:g2g|gtg)\b|(?:g2g|gtg)\s*\?|准备|可以开始");
    private static readonly Regex Leave = Rx(@"\b(?:school|class|sleep|bye|leave|bed|sorry|work|later|now|dinner|cya|gn)\b|下了|有事|得走");
    private static readonly Regex Hype = Rx(@"\b(?:won|win|yes+|yess+|clutch|did it|finally|woo+|we did|beat them|insane)\b|赢了|牛逼|漂亮");
    private static readonly Regex Searching = Rx(@"\b(?:eu|na|sea|ranked|duo|team|party|players?|queue|rank|stack|invite|casual|mmr|lfm)\b|找人|组队|双排");
    private static readonly Regex Ordinary = Rx(@"超市|促销|打折|商场|奶茶|判刑|监狱|按摩|中医|过年回家|上班|加班|打工|坐牢[了过]?\d+年|口袋里|口袋中|\b(?:my|the|your|a|his|her)\s+pocket\b|\b(?:silver ring|ivy league|poison ivy|seven years|silver medal|chess board|apple juice|the door|my wallet|grocery store|homework|supermarket|shopping mall)\b");
    private static readonly HashSet<string> Noise = new("a an and the or at to from about for on is in as by of there it are was be will can do this that we your you they he i me have no now if but is go my with after up down her his us its then new time first last some all not so very too much also just im ill hes shes ive id well were youre would any still them out why may than need one only our gets number how where this what which get has am off good one own yes here right way live start end buy want free back player play game old dont can't cant your theyre lets bad had been would what how like he's you're he's she's we're i'm they'll i'll".Split(' '), StringComparer.Ordinal);
    private readonly record struct Scene(string Text, bool Outgoing, bool Build, bool Gear, bool Boss, bool Game, bool Device, bool Everyday)
    {
        internal static Scene From(string s, bool outgoing, bool build)
        {
            bool gear = build || Purchase.IsMatch(s), boss = Objective.IsMatch(s) || BossAction.IsMatch(s);
            return new(s, outgoing, build, gear, boss, gear || boss || Combat.IsMatch(s), Terms.IsInputDeviceChat(s), Ordinary.IsMatch(s));
        }
    }

    private static string? ContextMeaning(string key, Scene c)
    {
        var s = c.Text;
        bool zh = !c.Outgoing;
        switch (key)
        {
            case "mb":
                if (FileSize.IsMatch(s)) return zh ? "文件大小，兆字节" : "megabytes (file size)";
                if (c.Gear && (c.Build || !Apology.IsMatch(s)) && !(s.Contains("rush mb") && Objective.IsMatch(s))) return zh ? "装备秘术爆发（Mystic Burst）" : "Mystic Burst (item)";
                if (!Apology.IsMatch(s) && c.Boss) return zh ? "中区头目（Mid-Boss）" : "Mid-Boss (objective)";
                return zh ? "我的锅，我的错（my bad）" : "my bad";
            case "ss":
                if (!c.Build && ImageCue.IsMatch(s) && !Missing.IsMatch(s)) return zh ? "截图（screenshot）" : "screenshot";
                if (!c.Gear && (Missing.IsMatch(s) || !c.Build)) return zh ? "线上敌人消失，提醒小心（missing）" : "enemy missing";
                return zh ? "可能是多件装备的简称，没给全名时保留 SS" : "ambiguous item initials, keep SS if unclear";
            case "nt":
            case "nt bro":
            case "nt team":
            case "nt guys":
                if (c.Outgoing && s.Any(Han) && !s.Contains("尽力") && !s.Contains("可惜"))
                    return "可能是 nice try 或中文贬义，按原句语气，不添辱骂";
                return zh ? "尽力了，差一点（nice try），常是鼓励" : "nice try";
            case "mnk":
            case "m&k":
            case "m+k":
            case "mkb":
            case "m & k":
                if (c.Device) return zh ? "键鼠（mouse and keyboard）" : "mouse and keyboard";
                if (key == "mkb") return c.Gear ? (zh ? "穿甲弹（Armor Piercer）" : "Armor Piercer") : null;
                return zh ? "莫克双雄（Mo & Krill）" : "Mo & Krill";
            case "7":
            case "seven":
                return !ClockOrMoney.IsMatch(s) && SevenHero.IsMatch(s) ? (zh ? "英雄柒（Seven）" : "Seven (hero)") : null;
            case "gtg":
            case "g2g":
                if (Ready.IsMatch(s) && !Leave.IsMatch(s)) return zh ? "准备好了（good to go）" : "good to go";
                if (Leave.IsMatch(s) || key == "gtg") return zh ? "我得走了（got to go）" : "got to go";
                return zh ? "可能是得走了，问准备情况时指准备好了" : "got to go / good to go, depending on context";
            case "lfg":
                if (Hype.IsMatch(s) && !Searching.IsMatch(s)) return zh ? "兴奋地庆祝或喊冲啊" : "let's go!";
                return zh ? "找队伍，找人组队（looking for group）" : "looking for group";
            case "555":
            case "5555":
            case "55555":
                if (s.Any(t => t is >= '\u0e00' and <= '\u0e7f')) return zh ? "泰语聊天中表示大笑" : "haha";
                return zh ? "中文模仿哭声，泰语表示大笑，数字按原值" : "crying in Chinese / laughter in Thai / number";
            case "666":
            case "66":
            case "6666":
            case "66666":
            case "666666":
                return zh ? "厉害，操作很溜，也可能反讽" : "nice play / impressive, possibly sarcastic";
            case "ms":
                if (s.Any(char.IsDigit) || s.Contains("ping") || s.Contains("lag") || s.Contains("延迟")) return zh ? "毫秒（延迟）" : "milliseconds";
                if (!c.Gear) return zh ? "移动速度，延迟场景指毫秒" : "movement speed / milliseconds";
                break;
            case "cc":
                if (c.Gear) break;
                return zh ? "对局指控制技能，邮件中为抄送" : "crowd control in game";
            case "ap":
                if (!c.Gear) return zh ? "技能点（Ability Points），按游戏语境判断" : "ability points";
                break;
            case "rmb":
                if (c.Device || s.Contains("click") || s.Contains("hold") || s.Contains("右键")) return zh ? "鼠标右键" : "right mouse button";
                return zh ? "可能指鼠标右键或人民币，结合按键和金额" : "right mouse button or RMB currency";
            case "mid":
                if (s.Contains("mid af") || s.Contains("so mid") || s.Contains("is mid") || s.Contains("was mid"))
                    return zh ? "评价一般，平平无奇" : "mediocre";
                break;
            case "we cooked": return zh ? "我们这波打得好" : "we played really well";
            case "we're cooked": case "were cooked": return zh ? "咱们要没了，形势糟糕" : "we're in trouble";
            case "卖我": return c.Everyday ? null : "leave me behind / use me as bait, depending on context";
            case "别管我": return "leave me behind";
            case "7 no ult": return zh ? "柒没大" : "Seven has no ult";
            case "ff":
                if (c.Gear) break;
                if (s.Contains("friendly fire")) return zh ? "友军伤害" : "friendly fire";
                return zh ? "认输、放弃或要求集火，结合是否有目标" : "forfeit / focus fire";
        }
        return null;
    }
    private static int Rank(Sense v, string key, Scene c, bool whole)
    {
        bool direct = Same.Equals(key, v.Word) || Same.Equals(key, v.Zh);
        if (c.Build && v.Group != "Deadlock" && v.Category is not ("装备简写" or "游戏通用" or "装备与战斗" or "身法与操作" or "兵线与战术" or "中文游戏黑话")) return -1;
        if (!whole && !c.Game && c.Everyday && (v.Group is "Deadlock" or "玩家沟通" || v.Category == "游戏通用")) return -1;
        if (v.Historical && !whole && !c.Build && !c.Gear) return -1;
        if (v.Category is "装备简写" && !(c.Gear || whole)) return -1;
        if (v.Category is "旧版装备" or "装备" or "节庆物品" && key.Length < 4 && !c.Gear && !direct) return -1;
        if (v.Category is "属性" or "技能机制" or "战斗统计" or "状态" or "装备标签" or "段位" or "模式与组队" or "轮盘与信号")
            if (!whole && !c.Build && (!c.Game || key.Length < 4)) return -1;
        if (v.Category is "工作与日程" or "技术与内容" or "设备与输入" && !whole && !c.Device && (!direct || key.Length < 3)) return -1;
        if (v.Category == "口语缩写" && !whole && (key.Length < 3 || Noise.Contains(key))) return -1;
        if (v.Category is "跨语种队聊" or "俄语队聊" && !direct && key.All(char.IsAscii)) return -1;
        if (v.Risk && !direct && !whole && v.Flag is "攻击性" or "慎用") return -1;
        if (v.Risk && key.Length == 1) return -1;
        if (v.Category == "英雄" && v.Flag is "多义" or "需语境" && !c.Game && !whole && !v.Zh.Equals(key, StringComparison.Ordinal)) return -1;
        if (v.Category == "英雄" && key is "seven" or "7" && !SevenHero.IsMatch(c.Text)) return -1;
        if (v.Category == "英雄" && key == "pocket" && !c.Game) return -1;
        if (v.Category == "英雄" && v.Word == "Mo & Krill" && c.Device) return -1;
        if (v.Category == "英雄" && v.Word == "Abrams" && key is "abs" or "abe" or "rams" or "bull" or "cow" && !c.Game) return -1;
        if (!whole && !c.Game && !direct && key.Length <= 2 && !key.Any(Han)) return -1;
        int score = v.Category switch
        {
            "战术口令" or "短句实译" => 87,
            "英雄技能" => v.Hero.Length != 0 && (!direct || key.Contains(' ')) ? 90 : 66,
            "英雄" => 68,
            "玩家叫法" => 76,
            "装备简写" => c.Gear ? 95 : 35,
            "装备" or "节庆物品" => c.Gear ? 79 : 42,
            "游戏通用" or "即时聊天" => 74,
            "兵线与战术" or "中文游戏黑话" or "魂魄与资源" or "地图与目标" or "装备与战斗" or "身法与操作" => 70,
            "设备与输入" => c.Device ? 90 : 46,
            "技术与内容" or "工作与日程" => 32,
            "对局短语" => 61,
            "口语缩写" => 37,
            "俄语队聊" or "跨语种队聊" => 64,
            _ => v.Group == "Deadlock" ? 31 : 60
        };
        return score + (direct ? 12 : 0) - (v.Historical ? 22 : 0) - (v.Risk ? 9 : 0);
    }

    private static string? Suggest(Sense v, Scene c, string key)
    {
        string result;
        if (v.Category == "装备简写" && v.Zh.Contains(" / ", StringComparison.Ordinal))
        {
            // Don't guess a particular item when the initialism alone has multiple expansions.
            result = (c.Outgoing ? "item candidates: " : "可能的装备：") +
                string.Join(" / ", (c.Outgoing ? v.En : v.Zh).Split(" / ").Take(3));
        }
        else if (v.Risk)
        {
            result = (c.Outgoing ? "tone only, keep original intensity: " : "仅提示语气，不加重：") + v.Zh;
        }
        else if (v.Category == "英雄技能" && v.Hero.Length > 0)
        {
            result = c.Outgoing ? v.Word + " (" + v.Hero + " " + v.Slot + ")" : v.Zh + "（" + v.Hero + " " + v.Slot + " 技能）";
        }
        else if (c.Outgoing)
        {
            if (v.Category is "俄语队聊" or "跨语种队聊" && v.En.Length == 0) result = v.Zh;
            else if (v.English.Any(char.IsAsciiLetter) && !Same.Equals(v.English, key)) result = v.English;
            else result = v.Zh;
        }
        else result = v.Zh;
        if (Same.Equals(result, key) || result.Length > 98) return null;
        if (v.Historical) result = "旧称：" + result;
        else if (v.Flag == "版本限定") result = "版本相关：" + result;
        return result;
    }

    private static readonly Regex RushLane = Rx(@"\brush\s+(?:mid|lane|base|in|them|left|right|down|it|top|bot|walker|guardian)\b");
    private static bool SpecificToken(string k, Scene c, bool whole)
    {
        if (k.Length == 0 || k is "i'm" or "i" or "we're" or "you're" || (!whole && ((k.Length == 1 && k != "7") || Noise.Contains(k) || k.All(char.IsPunctuation)))) return false;
        if (k.All(char.IsAsciiDigit))
        {
            if (k == "7") return !ClockOrMoney.IsMatch(c.Text) && SevenHero.IsMatch(c.Text);
            if (!whole && (c.Game || k.Length < 3 || !c.Text.Any(Han))) return false;
            if (k is "1" or "2" or "8") return false;
        }
        if (!whole && k is "seven" or "pocket" && (c.Everyday || !c.Game)) return false;
        if (k == "seven" && (!SevenHero.IsMatch(c.Text) || ClockOrMoney.IsMatch(c.Text))) return false;
        if (k == "pocket" && c.Everyday) return false;
        if (k.StartsWith("back in ", StringComparison.Ordinal) || k == "back" && c.Text.Contains("back in ")) return false;
        if (k == "rush" && (c.Boss || RushLane.IsMatch(c.Text))) return false;
        if (k == "sinners" && !c.Game) return false;
        if (k is "卖了吧" or "卖我" or "卖了他" or "刮痧" or "坐牢" or "买一送一" && c.Everyday) return false;
        if (k is "7" or "seven" or "pocket" && c.Build) return false;
        if (!whole && k == "www" && c.Text.Contains("www.")) return false;
        return true;
    }

    internal static Term[] Enrich(string raw, Term[] existing, bool outgoing, bool build,
        Func<string, bool> blocked, Func<Term, bool> personal)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > Terms.MaxChatInput || Catalog.Value.Count == 0) return existing;
        try
        {
            string s = Normalize(raw);
            if (s.Length == 0 || s.Length > Terms.MaxChatInput) return existing;
            var c = Scene.From(s, outgoing, build);
            var found = new List<(int At, int End, int Score, Term Value)>();
            int consumed = 0;
            var timer = Duration.Match(s);
            if (!build && ValidTimer(s, timer) && !blocked(timer.Value) && !blocked(timer.Value.Split(' ')[0]))
            {
                string label = timer.Value.Split(' ')[0], num = timer.Groups[1].Value;
                var meaning = label switch
                {
                    "ult" or "ultimate" => outgoing ? $"ult ready in {num}s" : $"大招还有{num}秒",
                    "respawn" => outgoing ? $"respawn in {num}s" : $"还有{num}秒复活",
                    _ => outgoing ? $"ready in {num}s" : $"还有{num}秒就绪"
                };
                found.Add((timer.Index, timer.Index + timer.Length, 220, new Term(timer.Value, meaning, "", "phrase", true)));
            }
            foreach (var w in Scan(s))
            {
                if (w.Offset < consumed) continue;
                var key = w.Key;
                bool whole = w.Length == s.Length;
                if (!SpecificToken(key, c, whole) || blocked(key)) continue;
                var score = -1; Sense? winner = null;
                foreach (var v in w.Meanings)
                {
                    int n = Rank(v, key, c, whole);
                    if (n <= score || blocked(v.Word) || v.Name && blocked(v.Zh) || v.Hero.Length != 0 && blocked(v.Hero)) continue;
                    winner = v; score = n;
                }
                if (winner == null) continue;
                var forced = ContextMeaning(key, c);
                var chosen = forced ?? Suggest(winner, c, key);
                if (string.IsNullOrWhiteSpace(chosen)) continue;
                if ((key == "mb" || key == "ss") && c.Gear &&
                    w.Meanings.Any(x => x.Category == "装备简写" && blocked(x.English))) continue;
                int end = w.Offset + w.Length;
                var low = !whole && w.Length <= 2 && score < 60;
                if (low) continue;
                var weight = (whole ? 130 : 0) + (forced != null ? 85 : 0) + score + Math.Min(24, w.Length * 2);
                var hint = new Term(key, chosen, "", "phrase", true);
                found.Add((w.Offset, end, weight, hint));
                consumed = end;
                if (found.Count >= 64) break;
            }
            var selected = new List<Term>();
            int length = 0, limit = build ? BuildMaxHints : MaxHints, chars = build ? BuildMaxChars : MaxChars;
            var picked = new List<(int Start, int End)>();
            foreach (var (at, end, _, term) in found.OrderByDescending(t => t.Score).ThenBy(t => t.At))
            {
                int cost = term.Source.Length + term.Target.Length;
                if (length + cost > chars || picked.Any(t => at < t.End && end > t.Start)) continue;
                if (selected.Any(t => Same.Equals(term.Source, t.Source) || Same.Equals(term.Target, t.Target))) continue;
                var old = existing.FirstOrDefault(t => Same.Equals(t.Source, term.Source));
                if (old != null && (personal(old) || old.Kind == "name" && old.Ambiguous == false)) continue;
                length += cost;
                selected.Add(term);
                picked.Add((at, end));
                if (selected.Count == limit) break;
            }
            // The original terms editor remains authoritative. Replace stock hints only
            // when a better-scoped hint was selected, leaving protected names alone.
            bool Keep(Term old)
            {
                if (personal(old)) return true;
                var k = old.Source.ToLowerInvariant();
                if (k is "7" or "seven" && (!SevenHero.IsMatch(s) || ClockOrMoney.IsMatch(s))) return false;
                if (k == "pocket" && (c.Everyday || !c.Game)) return false;
                if (k == "back" && s.Contains("back in ")) return false;
                if (k.Length <= 4 && k.All(char.IsAsciiLetterOrDigit) && !ContainsWord(s, k)) return false;
                if (c.Everyday && k is "卖我" or "坐牢" or "刮痧" or "买一送一" or "卖了吧" or "卖了他") return false;
                if (selected.Any(next => Same.Equals(next.Source, k))) return false;
                if (old.Kind == "phrase" && k.Length > 0 && selected.Any(next =>
                    next.Source.Length > k.Length && ContainsWord(next.Source, k) &&
                    (s.IndexOf(k, StringComparison.Ordinal) == s.LastIndexOf(k, StringComparison.Ordinal)))) return false;
                return true;
            }
            return existing.Where(Keep).Concat(selected).Take(40).ToArray();
        }
        catch (ArgumentException)
        {
            // Preserve the original glossary on malformed Unicode.
            return existing;
        }
    }
}

public sealed partial class Terms
{
    // Read one immutable snapshot, honor edits, deletions and mutes including
    // canonical names. Cancelled draft suggestions must not come back as aliases.
    internal Term[] MessageHints(string text, Term[] prior, Settings settings, bool outgoing,
        bool build = false, TermSelection? selection = null, string? resolved = null)
    {
        if (selection is { All: true } || selection?.Names is { Length: > 0 }) return prior;
        var snapshot = Volatile.Read(ref current);
        bool Personal(string k) => snapshot.Exact.TryGetValue(k, out var t) &&
            (!defaultTerms.TryGetValue(k, out var d) || d != t);
        bool Blocked(string k) => snapshot.Disabled.Contains(k) ||
            (settings.DisabledTermSources.Length != 0 && settings.DisabledTermSources.Contains(k, StringComparer.OrdinalIgnoreCase)) ||
            (defaultTerms.ContainsKey(k) && !snapshot.Exact.ContainsKey(k)) || Personal(k);
        if (snapshot.Disabled.Count > 0 && snapshot.Disabled.Any(t => t.Length > 0 && MessageLexicon.ContainsWord(text, t))) return prior;
        var enriched = MessageLexicon.Enrich(text, prior, outgoing, build, Blocked, t => Personal(t.Source));
        if (!outgoing || build || settings.OutgoingTargetLanguage != "en") return enriched;
        return TacticalIntent.Apply(resolved ?? text, prior, enriched, Blocked, t => Personal(t.Source));
    }
}

public sealed partial class Translators
{
    private PreparedHeroChat WithMessageHints(PreparedHeroChat chat, Settings settings, bool outgoing,
        TermSelection? selection = null)
    {
        var p = chat.Prepared;
        var hints = terms.MessageHints(p.Text, p.Hints, settings, outgoing, selection: selection,
            resolved: outgoing && p.Map.Count > 0 ? Terms.Restore(p.Text, p.Map) : null);
        return chat with { Prepared = p with { Hints = hints } };
    }
    internal Term[] PreciseHints(string text, Settings settings, TermSelection? selection)
        => store.UseModelOnly(settings) ? terms.MessageHints(text, [], settings, true, selection: selection) : [];
}
