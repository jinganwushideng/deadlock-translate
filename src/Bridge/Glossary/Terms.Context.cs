using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    // This file is also linked by the standalone hero-name matcher.
    internal const int MaxChatInput = 4096;
    private static readonly Regex DeviceCue = new(@"\b(?:controller|gamepad|keyboard|mouse|joypad|keybinds?|sensitivity|trackpad|console|dpi)\b|手柄|按键|键鼠|鼠标|灵敏度",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
    // An explicit combat call wins even if someone also mentions their controller.
    private static readonly Regex DeviceCombat = new(
        @"(?:m\s*&\s*k|m\+k|mnk|mkb)(?:\s+(?:(?:has|used|is|no)\s+)?(?:no\s+)?(?:ult(?:imate)?|low|dead|missing|ganking|combo|burrow|scorn|pushing)\b|\s*(?:没大|有大|开大|大招|残血|消失))|(?:\b(?:kill|silence|gank|save|focus|stun)\s+|集火|控住|抓)(?:m\s*&\s*k|m\+k|mnk|mkb)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
    internal static bool IsInputDeviceChat(string text) =>
        text.Length <= MaxChatInput && DeviceCue.IsMatch(text) && !DeviceCombat.IsMatch(text);
    public static bool HasGameContext(string text, Term term)
    {
        if (!term.Ambiguous) return true;
        if (term.Kind != "name") return false;
        return Regex.Matches(text, Pattern(term.Source), RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)).Any(m => HasGameContextAt(text, m.Index, m.Length));
    }
    private static bool HasGameContextAt(string text, int index, int length)
    {
        var after = text[(index + length)..];
        var before = text[..index];
        return Regex.IsMatch(
            after,
            @"^\s+(?:(?:has|have|got)\s+(?:no\s+)?(?:ult|ultimate|cd|cooldown|stamina|hp|ammo)|used\s+(?:ult|ultimate|hook|bomb)|hooked|ult|ultimate|hook|bomb|clone|кд|(?:нет|без)\s+(?:ульты|ульта)|на\s+кд|сзади|лоу|пропал|low|dead|missing|fed|feeding|pushing|splitting|roaming|no\s+(?:ult|ultimate)|is\s+(?:missing|behind|low|dead|one|vulnerable|fed|feeding|pushing|splitting|roaming))\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(50))
            || Regex.IsMatch(
            before,
            @"\b(?:focus|kill|against|stun|silence|save|protect|gank|buy|build|rush|sell|pop|фокус|бей|бейте|убей|убейте|спаси|прикрой)\s+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(50))
            || Regex.IsMatch(after, @"^\s*(?:[没沒有]大招|[没沒有]大(?![小事碍礙问問变化變化用关系關係])|大招|残血|丝血|消失|在后|换血|没技能|技能|开了|带线|偷家|单杀|打不过|在(?:中路|左路|右路|蓝路|黄路|紫路|绿路))", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))
            || Regex.IsMatch(before, @"(?:集火|攻击|小心|救(?:一下)?|抓(?:死)?|控住|沉默|针对|击杀|买|购买|买个|买一个|买一件|出个|出一个|出一件|出了|补个|补一个|装备|拆|守|推|护送|拿|运)\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }
    private static readonly Regex ItemPrefix = new(
        @"(?:出|买|買|补|補|做|换|換|卖|賣|带|帶|开|開|交|用|缺|有|没|沒|要|留|上|优先|推荐|需要|装备|buy|build|rush|sell)(?:了|过|下|一下|好|完)?\s*(?:一|1)?\s*(?:个|個|件|把|套)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    private static readonly Regex ItemRequestPrefix = new(
        HeroNameCorrection.ItemRequest + @"\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    // Compose a short request from optional timing, a question and a purchase action.
    // Only the draft can end partway through a token. A send needs a complete cue.
    private enum Cue { Timing, Question, Action }
    private static readonly (Cue Kind, string[] Words)[] ItemCues = [
    (Cue.Question,["行不行","可不可以","能不能","要不要","需不需要","用不用","该不该","值不值得","好不好","好不好用","怎么样","咋样","如何","有没有用","有没有必要","有必要","可以","能","行","好用","有用","值得"]),
    (Cue.Timing,["现在","这波","这局","目前","到底","还","再","先","直接","优先","赶紧","赶快","马上","也","就","该"]),
    (Cue.Action,["出","买","做","补","带","换","来","拿","用","开","交","合","选","整","搞","安排"])
    ];
    private static bool IsItemQuestion(ReadOnlySpan<char> tail, bool draft)
    {
        var rest = tail.Trim().TrimEnd("，,。.!！?？~～").TrimEnd();
        if (rest.IsEmpty || rest.Length > 32) return false;
        bool question = false;
        for (int i = 0; i < 7 && !rest.IsEmpty; i++)
        {
            if (question && rest.Length <= 3 && rest.Trim("吗嗎呢啊呀吧嘛哦呗不么哈啦哇").IsEmpty) return true;
            int take = 0;
            var token = Cue.Timing;
            foreach (var (kind, words) in ItemCues)
            {
                if (kind == Cue.Action && !question) continue;
                foreach (var word in words)
                {
                    if (draft && word.AsSpan().StartsWith(rest, StringComparison.Ordinal)) return true;
                    if (word.Length <= take || !rest.StartsWith(word, StringComparison.Ordinal)) continue;
                    take = word.Length;
                    token = kind;
                }
            }
            if (take == 0) return false;
            rest = rest[take..].TrimStart();
            question |= token == Cue.Question;
        }
        return rest.IsEmpty && question;
    }
    private static readonly Regex ItemStatus = new(
        @"^(?:可以挡|能反|可以反|怎么用|有用|没用|交了|用掉|没了|没好|好了|转好|冷却|CD|还差|还有|已出|出了|先出|必出|怎么出|多少钱|能救|能挡)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    // Only parse the short gap between two equipment mentions. A soft separator
    // is optional, a sentence boundary or an unknown word ends the relation.
    private const int MaxRelationGap = 28;
    private static readonly string[] CounterActions = [
    "防止","防着","防住","防一手","提防","预防","防","抵挡","挡住","挡掉","挡","反制","克制","针对","应对",
    "对付","对抗","解除","解掉","解","规避","躲开","躲","反掉","反弹","顶住","扛住","吃掉","免疫","处理","打断","被","用","避免","免得","吃到","吃","防备","扛","顶","反制掉","躲掉"
    ];
    private static readonly string[] RelationLeads = [
    "能不能","可不可以","要不要","是不是","可以","能否","不能","用来","拿来","为了","就是","记得","不然","然后",
    "顺便","专门","直接","提前","先手","反手","怎么","能","不","会","可","要","就","也","再","先","来","好"
    ];
    private static readonly string[] RelationModifiers = [
    "一下","一个","一手","那个","对面的","对面","对方","敌方","他们","他的","得住","不住","得了","不到",
    "了","的","他","她","你","我","给","个","一","1","住","掉","出","买","交","开","放","秒","控","到"
    ];
    private static int RelationToken(ReadOnlySpan<char> gap, IEnumerable<string> words, bool partial)
    {
        int take = 0;
        foreach (var word in words)
        {
            if (partial && word.AsSpan().StartsWith(gap, StringComparison.Ordinal)) return gap.Length;
            if (word.Length > take && gap.StartsWith(word, StringComparison.Ordinal)) take = word.Length;
        }
        return take;
    }
    private static bool RelationGap(Snapshot snapshot, ReadOnlySpan<char> gap, bool partial)
    {
        const string soft = " \t　,，、:：/+-…~～";
        bool action = false, hero = false;
        gap = gap.TrimStart(soft);
        while (!gap.IsEmpty)
        {
            int verb = RelationToken(gap, CounterActions, partial);
            int take = Math.Max(verb, RelationToken(gap, RelationLeads, partial));
            if (action)
            {
                take = Math.Max(take, RelationToken(gap, RelationModifiers, partial));
                var initial = DraftInitial(gap[0]);
                if (partial && RelationToken(gap, snapshot.ItemStarts[initial], true) == gap.Length) return true;
                if (!hero)
                {
                    int owner = RelationToken(gap, snapshot.HeroStarts[initial], partial);
                    if (owner > take)
                    {
                        take = owner;
                        hero = true;
                    }
                }
            }
            if (take == 0) return false;
            action |= verb == take;
            gap = gap[take..].TrimStart(soft);
        }
        return action || partial;
    }
    private static bool RelatedItem(Snapshot snapshot, string text, int edge, bool forward, bool partial)
    {
        var available = forward ? text.Length - edge : edge;
        for (int i = 1; i < available && i <= MaxRelationGap; i++)
        {
            int at = forward ? edge + i : edge - i - 1;
            if ("。.!！?？;；\r\n".Contains(text[at])) break;
            var index = forward ? snapshot.ItemStarts : snapshot.ItemEnds;
            foreach (var other in index[DraftInitial(text[at])])
            {
                int pos = forward ? at : at + 1 - other.Length;
                if (pos < 0 || pos + other.Length > text.Length ||
                    !text.AsSpan(pos, other.Length).Equals(other, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!RelationGap(snapshot, text.AsSpan(forward ? edge : edge - i, i), false)) continue;
                if (!IsHan(other[0]))
                {
                    var found = snapshot.Matcher(other).Match(text, pos);
                    if (!found.Success || found.Index != pos) continue;
                }
                if (!ExcludedItem(text, pos, other.Length)) return true;
            }
        }
        return forward && partial && available is > 0 and <= MaxRelationGap && RelationGap(snapshot, text.AsSpan(edge), true);
    }
    private static readonly Regex CounterQuestion = new(
        @"^(?:(?:怎么|咋|如何|拿什么|用什么)(?:防|解|反制|克制|挡|应对|处理|躲|打断)|有什么克星|怕什么装备)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    private static readonly Regex CounterTarget = new(
        @"(?:(?:怎么|咋|如何|拿什么|用什么)(?:防|解|反制|克制|挡|应对|处理|躲|打断)|(?:防止|防|挡住|挡|解|反制|克制|针对|应对|躲)(?:对面|敌方|对方)的?)\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    // Reserve a disarm for a target without assuming its source. An explicit
    // item name, a purchase or the item classifier 件 still selects the item.
    private static readonly Regex ReserveDisarm = new(
        @"留(?:着)?\s*(?:一|1)?\s*(?:个|個)?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));
    private static bool ExcludedItem(string text, int start, int length)
    {
        var before = text.AsSpan(0, start);
        var after = text.AsSpan(start + length);
        var name = text.AsSpan(start, length);
        // In 没办法反打 and 无法反击 the two characters belong to different words.
        if (name.StartsWith("法反") && !before.IsEmpty && "办辦无無方想看说說玩魔语".Contains(before[^1])) return true;
        if (DraftIdentifiers.Matches(text).Any(m => start < m.Index + m.Length && m.Index < start + length)) return true;
        if (name.SequenceEqual("驱散") && (after.StartsWith("负面") || after.StartsWith("效果") ||
            after.StartsWith("减速") || after.StartsWith("控制") || after.StartsWith("状态")))
            return true;
        if (name.SequenceEqual("刷新") && (after.StartsWith("页面") || after.StartsWith("网页") || after.StartsWith("时间"))) return true;
        if (name.SequenceEqual("铁板") && after.StartsWith("烧")) return true;
        if (name.SequenceEqual("净化") && after.StartsWith("空气") ||
            name.SequenceEqual("吹风") && after.StartsWith("机")) return true;
        if (name.SequenceEqual("缴械") && (after.StartsWith("投降") || ReserveDisarm.IsMatch(before)) ||
            name.SequenceEqual("诅咒") && after.StartsWith("别人") ||
            name.SequenceEqual("回音") && after.StartsWith("太大"))
            return true;
        return false;
    }
    private static bool ItemCallout(Snapshot snapshot, string text, int start, int length, bool draft = false)
    {
        if (ExcludedItem(text, start, length)) return false;
        var before = text.AsSpan(0, start);
        var after = text.AsSpan(start + length);
        if (ItemPrefix.IsMatch(before) || ItemRequestPrefix.IsMatch(before) || ItemStatus.IsMatch(after.TrimStart())) return true;
        const string delimiters = " \t\r\n，,、/＋+。.!！?？；;:：|";
        const string joins = "和或跟加再及与配";
        var left = before.IsEmpty || delimiters.Contains(before[^1]);
        var right = after.IsEmpty || delimiters.Contains(after[0]);
        if (left && right) return true;
        if (RelatedItem(snapshot, text, start, false, false) || RelatedItem(snapshot, text, start + length, true, draft && left) ||
            left && CounterQuestion.IsMatch(after.TrimStart()) || CounterTarget.IsMatch(before))
            return true;
        // A question can close a list or follow a bare item, but is not enough
        // to split a phrase such as 要遭天谴行不行 into an equipment callout.
        var question = !right && IsItemQuestion(after, draft);
        var particle = !right && after.TrimEnd("！!？?。~～ ").Trim("吗呢啊呀吧嘛").IsEmpty;
        if (left && question) return true;
        var next = after.TrimStart(joins).TrimStart();
        if (!right && (snapshot.Protection.Value.StartsName(next, draft) || draft && next.IsEmpty)) return true;
        var prev = before.TrimEnd(joins).TrimEnd();
        if ((right || question || particle) && !prev.IsEmpty)
        {
            for (int n = 2; n <= Math.Min(10, prev.Length); n++)
                if (snapshot.ItemAliases.Contains(prev[^n..].ToString())) return true;
        }
        return false;
    }
    private const string CalloutBreaks = "，,、/＋+。.!！?？；;:：|&…~～()（）[]【】";
    private static readonly Regex HeroStatus = new(
        @"^(?:(?:[来來]了|在哪[里裡]?|呢|[没沒]了)(?:$|[\s，,。.!！?？、；;]|快|小心|撤|跑)|[来來]支援|在(?:左[边邊]|右[边邊]|前面|后面|後面|野区|河道)|没闪|交大|开大招|[来來]中路|快撤|别上|回防|(?:is\s+)?(?:coming|here|left|right|mid|flanking|rotating)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));
    private static readonly Regex HeroLead = new(
        @"(?:对面|敌方|我方|对方|队友|盯住|保一下|抓一下|选了?|换成|保护|先秒|先打|打)(?:的)?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));
    private static readonly Regex PendingHeroStatus = new(
        @"^(?:[来來]|[没沒有]|[残殘丝絲]血?|在[左右中前后後野河哪]?|[交开]大?|回|快|别|no(?: u(?:lt?)?)?|is(?: c(?:o(?:m(?:in?)?)?)?)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));

    // Spaces alone do not turn "my pocket is empty" into a list. Require an
    // adjacent, complete addressable name, including for lists joined with 和.
    private static bool AdjacentHero(Snapshot snapshot, ReadOnlySpan<char> side, bool forward)
    {
        if (side.IsEmpty) return false;
        const string joins = "和跟与及、,， \t　";
        var part = forward ? side.TrimStart(joins) : side.TrimEnd(joins);
        if (part.IsEmpty || part.Length == side.Length) return false;
        var bucket = forward ? snapshot.CalloutStarts[DraftInitial(part[0])] : snapshot.CalloutEnds[DraftInitial(part[^1])];
        foreach (var name in bucket)
        {
            if (forward ? !part.StartsWith(name, StringComparison.OrdinalIgnoreCase) :
                          !part.EndsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (part.Length == name.Length) return true;
            var edge = forward ? part[name.Length] : part[part.Length - name.Length - 1];
            if (joins.Contains(edge) || CalloutBreaks.Contains(edge)) return true;
            if (forward && (HeroStatus.IsMatch(part[name.Length..]) || HasGameContextAt(part.ToString(), 0, name.Length))) return true;
        }
        return false;
    }

    // Preview and send must agree about a complete occurrence. Only drafts may
    // keep the card during an unfinished callout or purchase request.
    private static bool ResolvesAmbiguity(Snapshot snapshot, Term term, string text, int start, int length,
        bool outgoing, bool draft = false)
    {
        if (!term.Ambiguous) return true;
        if (term.Kind != "name") return false;
        if (HasGameContextAt(text, start, length)) return true;
        if (!snapshot.HeroCallouts.Contains(term.Source)) return false;
        var before = text.AsSpan(0, start);
        var after = text.AsSpan(start + length);
        var left = before.TrimEnd();
        var right = after.TrimStart();
        var command = HeroLead.IsMatch(left);
        var addressed = left.IsEmpty || CalloutBreaks.Contains(left[^1]) || command;
        var ends = right.IsEmpty || CalloutBreaks.Contains(right[0]);
        var status = HeroStatus.IsMatch(right);
        if (command && ends || addressed && status) return true;
        if (!outgoing) return left.IsEmpty && ends && right.TrimEnd().TrimEnd("!?！？.。…").IsEmpty;
        if (!addressed && !AdjacentHero(snapshot, before, false)) return false;
        return ends || status || draft && PendingHeroStatus.IsMatch(right.TrimEnd()) ||
            AdjacentHero(snapshot, after, true) ||
            HeroNameCorrection.HasLoadoutContext(after, snapshot.Protection, draft);
    }
}
