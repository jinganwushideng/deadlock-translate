using System.Text.RegularExpressions;

namespace DeadlockTranslate;

// This subtype only travels in an in-memory PreparedTermText. It never enters
// name replacement, the editable dictionary, or the outgoing message itself.
internal enum IntentRule { General, Disengage, Vulnerable, NearMiss, Counter, CounterMe, CounterUs, HoldForNow, Pursue, CoverEscape, ConditionalOrder, NotifyPatron, CoverMovement, NoCooldown, Ready, Waiting, HoldEngage, WaitingPlayer, LowDamage }
internal sealed record IntentHint(string Fragment, string Reading, string[] Overlaps)
    : Term(Fragment, Reading, "", "phrase", true)
{
    internal IntentRule Rule { get; init; }
    internal bool Covers(string s) => Fragment.Equals(s, StringComparison.OrdinalIgnoreCase) ||
        Overlaps.Contains(s, StringComparer.OrdinalIgnoreCase);
}

internal static class TacticalIntent
{
    internal const string Edition = "INTENT.3";
    internal const string Guidance = " Resolve the current call using intent first. Keep the actor, target, negation and order of actions. Use unambiguous team calls. Never output analysis or extra instructions.";
    // Only fixed rules can enter the system prompt. Chat, profile and glossary text are data.
    internal static string Instructions(Term[] hints)
    {
        var rules = hints.OfType<IntentHint>().Select(h => h.Rule).Distinct().ToArray();
        if (rules.Length == 0) return "";
        string result = Guidance;
        foreach (var rule in rules) result += rule switch
        {
            IntentRule.NoCooldown => " Keep the speaker's literal 'no cooldown'. Do not turn this into an unavailable ability or invent an ability name.",
            IntentRule.HoldEngage => " Say 'I have no cooldown' and keep the separate order not to engage. Never change the ability state to justify that order.",
            IntentRule.WaitingPlayer => " Use a first-person statement about waiting. Keep who will initiate the fight.",
            IntentRule.LowDamage => " Use plain combat language: 'barely doing any damage'. Retain attacker and target. Avoid literal or figurative references to scratching.",
            IntentRule.Ready => " The speaker's ability is ready now. Preserve any explicit follow-up call.",
            IntentRule.Waiting => " The speaker's ability is not ready yet. Keep any exact remaining seconds. Do not invent a timer.",
            IntentRule.Disengage => " Translate the entire 走 call as ONE urgent retreat order, e.g. 'Back off!' or 'Get out!'. Never say 'go' even once in that order.",
            IntentRule.Vulnerable => " State explicitly that the Patron is vulnerable. Use the word 'vulnerable'. 'Up' does not convey this.",
            IntentRule.NearMiss => " Override the generic 送 sense for this near miss: use 'almost died'. Avoid the verb feed entirely.",
            IntentRule.Counter => " The waiting player plans to parry your melee. Keep the full phrase 'waiting to parry you'.",
            IntentRule.CounterMe => " The waiting player plans to parry my melee. Keep the full phrase 'waiting to parry me'.",
            IntentRule.CounterUs => " The waiting player plans to parry our melee. Keep the full phrase 'waiting to parry us'.",
            IntentRule.HoldForNow => " The first prohibition is temporary. Include 'yet' or 'for now' with that negation. Keep the corrected target.",
            IntentRule.Pursue => " This call orders pursuit of the opponents. Explicitly use the verb 'chase', not a generic push.",
            IntentRule.ConditionalOrder => " Keep the parry as an if-clause. The follow-up is an imperative with NO subject (e.g. 'then go in'). Never insert 'I' or 'we' as the actor of that order.",
            IntentRule.NotifyPatron => " Request notification when the Patron becomes vulnerable. Do not assert its current status.",
            IntentRule.CoverMovement => " Preserve movement in the cover call: say who moves where (e.g. 'as I head top') and who covers whom.",
            IntentRule.CoverEscape => " Use 'Get out first' or 'Fall back first' for the teammates' withdrawal, never 'go first'. The speaker provides cover.",
            _ => ""
        };
        return result;
    }
    // Both entry points cap input at 400 chars. The fixed linear expressions
    // must give the same hints even if a process is preempted during a match.
    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase |
        RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
    private static readonly Regex Spaces = Rx(@"[\s\u200B\uFEFF]+");
    private static readonly Regex Reported = Rx(@"为什么|是不是|能不能|该不该|要不要|到底|[?？]|吗[啊呀呢吧，。！,!.]*$|怎么说|什么意思|翻译|我没说|不是说要|谁说|他说|你说的|别听|假装|假撤|佯退|[“”「」『』""]");
    private static readonly Regex NonCombat = Rx(@"走路|走秀|走流程|走位教学|下班|上班|吃饭|公交|超市|出门|回学校|赶车|赶飞机|散步|电影|电视剧");
    private static readonly Regex OpponentWaiting = Rx(
        @"(?<actor>他|她|他们|她们|对面|对方|对手|敌人|敌方)(?:就|只|还|一直)?(?:正)?(?:在)?等(?:着)?(?<who>你们|你|我们|我)(?:出拳|重拳|打他|近战)?(?:好|再)?(?:弹反|格挡)");
    // Resolved hero names come from the shipped roster. Never interpolate arbitrary user text into system instructions.
    private static readonly string[] HeroNames = TacticalChat.HeroTable.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static readonly Regex NamedParry = Rx(@"(?:在|正|一直|就|还)*等(?:着)?(?<who>你们|你|我们|我)(?:出拳|重拳|打他|近战)?(?:好|再)?(?:弹反|格挡)");
    private static readonly Regex WarnPunch = Rx(@"(?:别|不要|千万别|不能|先别|别再|别乱|别用|别打|不要用|不要打|别出|别蓄力)(?:再|用|打|出|去|乱)?(?:重拳|重击|重近战|近战|蓄力拳|挥拳|拳他|出拳|打拳|蓄力重击|平a|melee)");
    private static readonly Regex ParrySpent = Rx(@"(?:等|骗|逼)(?<who>你们|他们|你|我|他|她|对面)(?:(?:先|把|开|用|交|出|完|掉|了|好|按){0,5})(?:弹反|格挡)(?:结束|交掉|用完|完|掉|后|了|再|才|过)");
    private static readonly Regex ParryUse = Rx(@"等(?<who>你们|他们|你|我|他|她|对面)(?:先|把)?(?:开|用|交|出|按)(?:完|掉|了|出)?(?:弹反|格挡)");
    private static readonly Regex Passive = Rx(@"(?<victim>他们|我们|你们|我|你|他|她)(?:刚才|又|刚|要是|如果|一旦)?被(?<actor>他们|对面|我们|你们|我|你|他|她)(?:给|直接)?(?:弹反|格挡)(?:了|掉了|住了)");
    private static readonly Regex ActiveParry = Rx(@"(?<actor>他们|我们|你们|我|你|他|她)(?:刚才|刚|成功|又)?弹反(?:了|掉了)(?<victim>他们|我们|你们|我|你|他|她)");
    private static readonly Regex ParryThreat = Rx(@"(?<actor>对面|敌人|对方|他们|他|她)(?:正|在|想|准备|会|等着|要|打算|可以|能|就要|打算要){1,3}(?:弹反|格挡)(?<who>我们|你们|我|你)");
    private static readonly Regex Cover = Rx(@"(?:^|[，。！,!.；;])(?<actor>我们|你们|我|你|他|她)(?:去|来|会|负责|先)?(?:掩护|保护|保住|保)(?<victim>你们|我们|他们|我|你|他|她)(?:先|赶紧|快|往后)?(?<action>撤退|撤|跑|走|后退|离开|回去)");
    private static readonly Regex RearGuard = Rx(@"(?:^|[，,。!！；;])(?:你们|你)(?:先|快|赶紧)?(?:走|撤|跑)(?:吧|啊)?[，,。.!！]*我(?:来|负责)?(?:断后|垫后|掩护)");
    private static readonly Regex Chase = Rx(@"(?:^|[，。！,!.；;])(?<actor>我们|他们|你们|我|你|他|她)(?:正|还)?(?:在)?追(?<victim>你们|我们|他们|我|你|他|她)");
    private static readonly Regex Initiate = Rx(@"(?:^|[，。！,!.；;])(?<actor>我们|你们|我|你|他|她)(?:来|负责)?(?:先手|先开团|先开|先上)[，,。.!！]*(?<follow>我们|你们|我|你|他|她)(?:来|再)?(?:跟上|跟进|跟伤害|补伤害|跟输出|补输出)");
    private static readonly Regex TargetCorrection = Rx(@"(?:先)?(?:别|不要)(?<verb>救|拉|保|追|打|抓)(?<first>我|你|他|她)(?:了)?[，,。.!！]*(?:先|去)?(?<verb2>救|拉|保|追|打|抓)(?<second>我们|你们|他们|她们|我|你|他|她)");
    // A bare 无敌 is conclusive only at a word boundary. Unknown extensions
    // (e.g. a countdown) must not override the rest of the team's message.
    private static readonly Regex Patron = Rx(
        @"(?:守护神|patron)(?:的|现在|已经|已|终于|又|还|都|目前|刚刚|刚|这会|暂时)?(?:" +
        @"(?<closed>不能打|打不了|不能攻击|无法攻击|无敌(?:状态|时间)?(?:还|暂时)?(?:没|没有|未)(?:结束|掉|解除|破|过|消失|失效))|" +
        @"(?<open>无敌(?:状态|时间)?(?:已经|已|终于|刚刚|刚|都|早就)?(?:被)?(?:没了|不在了|结束|解除|打破|破|掉|过了|消失|失效)(?:了)?|" +
        @"没无敌了|不再无敌了|能打|可以打|可以攻击|能攻击|能拆|可以拆|护盾掉了|护盾没了|可攻击|露出来|暴露了)|(?<bare>无敌))");
    private static readonly Regex IgnorePlayers = Rx(@"别管人|别打人|别管他们|不用管人|不管人|别追人|别管英雄|别打英雄");
    private static readonly Regex PrioritizeBuilding = Rx(@"(?:先)?(?:别|不要|不用)(?:打人|打英雄|追人|管人|追杀|杀人)[，,.。!！]*(?:先|直接|赶快|赶紧|快|都|一起)*(?:拆|打|集火|推)(?:掉|他们的|对面的|这座|这只|那个|这条|黄路|绿路|蓝路|紫路|左路|中路|右路)*(?:行者|守卫|守护神|神龛|塔|Walker|Guardian|Patron|Shrine)");
    private static readonly Regex SaveRescue = Rx(@"(?:别|不要|不用)(?:再|给我|对我)?(?:交|用|开|放)(?:救援光束|救援射线|RescueBeam|救援)[，,.。!！]*(?:我|我们)(?:可以|能|还可以|还能)?自己(?:跑|撤|走|回来|出去|活|逃)");
    private static readonly Regex ConditionalExit = Rx(@"(?:^|[，,、。.!！；;])(?:如果|要是|这波|我们|咱们|现在)*(?:打不过|打不赢|赢不了|接不了|打不了)(?:的话)?就(?:先|马上|立刻|直接|赶紧|快)?(?:撤退|撤|跑|走|退|拉开)(?:吧|啊|了|[，,.。!！；;]|$)");
    private static readonly Regex PrioritizeKills = Rx(@"(?:先)?(?:别|不要)打(?:守护神|patron)[，,。.!！]*(?:先|去)?(?:杀人|打人|杀他们|打英雄)");
    private static readonly Regex Race = Rx(@"(?:别|不要|不|不用|别再|别去)(?:回去|回家|回防)(?:了)?[，,。.!！]*(?:直接|赶紧|就)?换家|(?:直接|赶紧|这波|一起|^)(?:换家)[，,。.!！]*(?:别|不用|不要)(?:回去|回防|回家)");
    private static readonly Regex Defend = Rx(@"(?:别|不要|不|别再|别去)(?:换家|偷家)(?:了)?[，,。.!！]*(?:都|赶紧|快|全部|先)*(?:回防|回家守|回来守|回来防)");
    private static readonly Regex NearFeed = Rx(@"(?:差点儿|差点|险些|差一点|差一丢丢)(?:就|又|真|直接|给|自己|把自己)*(?:白给|送人头|送了|送掉|白送|送死|送出去|送一波|送头|送命)");
    private static readonly Regex Calm = Rx(@"(?:你|你们)?(?:别急|别激动|别生气)(?:啊|了)?[，,。.!！]*(?:我)?(?:没|又没|不是|真没|并没)(?:有)?(?:说|在说|骂|怪|嫌|喷|嘲讽|指责)(?:你|谁)");
    private static readonly Regex ForceSpell = Rx(@"骗(?:掉|出|个|一下|他|对面|他们|的|交|一|个|对手)*(?:大招|大|技能)[，,。.!！]*(?:先)?(?:别|不要)(?:真|真的|强)(?:开团|开|打|上)");
    private static readonly Regex Move = Rx(@"(?:^|[，,、。.!！；;])(?<word>(?:快|赶紧|先|快点|赶快|都|赶紧都|马上)?走(?:[，,、!！]*走){0,5})(?:了|吧|啊|呀|啦)?(?:[，,、。.!！；;]|$|打不过|能打|人少|他们|敌人|跟我|打不赢|打不了|没法打|赢不了|我们|这波|对面|被包了|打得过|可以打)");
    private static readonly Regex Losing = Rx(@"(?:^|[，,、。.!！；;]|走)(?:这波|这团|这里|我们|我方|咱们|咱|现在|根本|肯定|真|完全|已经|这把|我|这架|这边|这场|再打)*?(?:打不过|打不赢|打不了|赢不了|接不住|接不了|没法打|不能打|打不过去|人少|少人|没状态|要被包|被包了|别打|别接|撤退|别送|要死了|扛不住|顶不住|别上)|(?:他们|对面|敌人|对方)(?:快来|包来|人多|全来了|人太多|都来了|人齐了)|(?:打不过|打不赢|打不了)(?:了|啊)?(?:快走|走走|赶紧走)");
    private static readonly Regex Winning = Rx(@"(?:^|[，,、。.!！；;]|走)(?:这波|我们|咱们|我方|现在|肯定|这团|这把|都|一起)*(?:能打赢|能打|可以打|打得过|打的过|能赢|打得赢|跟我冲|跟我上|冲啊|冲冲|开团|上上|压上去|冲上去|上去打|打回去|反打)");
    private static readonly Regex EnemyRetreat = Rx(@"(?:他们|敌人|对面|对方|敌方|他|她)(?:正|还|已经|开始|在|要|想|往后)*(?:撤退|后撤|撤了|撤|跑了|退了|后退|逃跑)(?:了|啊|吧|[，,。.!！；;]|$)");
    private static readonly Regex NoRetreat = Rx(@"(?:^|[，,、。.!！；;])(?:你们|大家|都|千万|你|咱们|我们|先)*(?:别|不要|不用|不许|别再|别急着)(?:撤退|撤|后退|退|跑|走)(?:了|啊|呀|吧)?(?:$|[，,、。.!！；;]|这波|能打|跟我|继续)");
    private static readonly Regex PullBack = Rx(@"(?:^|[，,、。.!！；;]|打不过就|打不赢就)(?:这波|都|快|先|你们|我们|赶紧|立刻|赶快|马上|快点|一起|往后|向后|往回|直接|全队|大家)*(?:撤退|撤|后退|后撤|退|退退退|拉开|退回来|撤回来|跑|往回拉|往后拉)(?:退|撤|回来|出来|回去|快|吧|呀|啊|了|啦|开|一波|再|等|[，,、。.!！；;]|$)");
    private static readonly Regex ReturnFight = Rx(@"(?:再|等|然后|准备|回头|之后|找机会)(?:开团|开|打|回头|反打|上|进场|接团|打回去|回去打)|再(?:回去|一起|回来)(?:打|上)");
    private static readonly Regex Hold = Rx(@"(?:别|不要)(?:过去|上|开团|冲|进|动|去)(?:了)?[，,。.!！]*(?:原地|在原地|先|在这|在那里|站住|站着)*(?:等我|等人|等等|等一下|等队友|等我们|别动|等大招)");
    private static readonly Regex Opposite = Rx(@"(?:他们|对面|敌人|对方|他|她)(?:也|都|根本|已经|现在|肯定)*(?:打不过|打不赢|赢不了|打不了)|(?:不是|不会|谁说|不可能|不一定)(?:我们|我|咱们)?(?:能打|打不过|打不赢|不能打)|(?:不赢|不过|不了)(?:也|就|又|的话|再|才)|(?:如果|假如|要是|万一|除非|只要|就算|不管|即使)|假装|装作|假打|假撤|骗他们|但(?:是)?|不能不");
    private static readonly Regex MixedOrder = Rx(@"(?:我|我们)(?:先|要|得|来|准备)*(?:撤退|后撤|撤|走|退)[，,。.!！；;]*(?:你们|你|大家)(?:先|都)?(?:别|不要)(?:退|撤|走)");
    private static readonly Regex PursuitOrder = Rx(@"(?:^|[，,、。.!！；;])(?:都|我们|大家|一起|快|赶紧|直接|继续|跟我)*(?:追上去|追他们|追上他们|追击他们|追过去|追他|追击|追)(?:吧|啊|呀|了|[，,.。!！；;]|$)");
    private static readonly Regex EnemyLosing = Rx(@"(?:他们|对面|敌人|对方|他|她)(?:已经|也|都|根本|肯定|现在)*(?:打不过|打不赢|赢不了)(?:咱们|我们|我方|我|你们|你)");

    private static string Person(string zh, bool obj = false) => zh switch
    {
        "我" => obj ? "me" : "I",
        "你" or "你们" => "you",
        "他" => obj ? "him" : "he",
        "她" => obj ? "her" : "she",
        "我们" => obj ? "us" : "we",
        _ => obj ? "them" : "they"
    };
    private static string Be(string p) => p switch { "he" or "she" => "is", "I" => "am", _ => "are" };
    private static string Verb(string p, string verb) => p is "he" or "she" ? verb switch
    {
        "parry" => "parries",
        "chase" => "chases",
        _ => verb + "s"
    } : verb;
    private static string Named(Match m, string group) => m.Groups[group].Value;
    private static string? RosterPrefix(string text, Match match)
    {
        if (!match.Success || match.Index < 2) return null;
        var head = text[..match.Index];
        foreach (var name in HeroNames)
        {
            var form = name.Replace(" ", "", StringComparison.Ordinal);
            if (!head.EndsWith(form, StringComparison.OrdinalIgnoreCase)) continue;
            var pos = head.Length - form.Length;
            if (pos == 0 || !char.IsAsciiLetterOrDigit(head[pos - 1])) return name;
        }
        return null;
    }
    private static bool Any(string s, params string[] keys) => keys.Any(k => s.Contains(k, StringComparison.Ordinal));

    // A partial match inside a noun, a warning, or a hypothetical clause must not
    // become a positive order. Keep the original sentence intact for the model.
    private static string Tail(string s, Match m) => s[(m.Index + m.Length)..];
    private static readonly Regex Boundary = Rx(@"^(?:了|啦|呢|啊|呀|吧|哦)?(?:$|[，。！,!.、；;])");
    private static readonly Regex Risk = Rx(@"(?:会|要|必|得|肯定|一定|绝对|容易|可能|就|直接|去)(?:白给|送|死|输|团灭|暴毙|被抓|没命)|必败|打不过|守不住|别送|会出事|死定|就是送|只会输|送死|肯定没|会被秒|会被杀|会被抓|会被打死|会被反杀|要被秒");
    private static readonly Regex Cancel = Rx(@"不要|不用|不能|不想|不许|不准|不准备|不打算|不应该|不可以|不是|别|勿|禁止|千万不|没说|没让|不该|不再|不回头|别去");
    private static readonly Regex OpposingSubject = Rx(@"(?:他们|对方|敌方|对面|敌人|队友说|他让|她让|[，。！,!.、；;]他|[，。！,!.、；;]她)");
    private static readonly Regex NotCurrent = Rx(@"^(?:了)?(?:以后|之后|时候|的时候|之前|后|的话|再|才|就|[，,、]?(?:叫我|喊我|告诉我|通知|提醒|说一声)|没(?:$|有|[，,。!！])|了没|快要|还有|还剩|马上|即将|快结束|要结束|能持续|我们|你们|我|他|她|人|到|得过)");
    private static readonly Regex ConditionalHit = Rx(@"^(?:[，,]\s*)?(?:的话|再|就|才|以后|之后|时|那就|马上就)");
    private static readonly Regex FollowUpOrder = Rx(@"^[，,、]?(?:的话)?(?:再|才|然后再|再一起)(?:上去|上|进场|开团|反打|出手|攻击|打回去|冲)(?:吧|啊|呀)?(?:$|[，。！,!.、；;])");
    private static readonly Regex Notify = Rx(@"^了?[，,、]?(?:记得|请|就)?(?:叫我|喊我|告诉我|通知我|提醒我)");
    // A bare 等你先手 could be a team instruction. Only say "I" with an explicit
    // first-person subject or an attached first-person ultimate report.
    private static readonly Regex WaitingToEngage = Rx(
        @"^我(?:(?:有大招?|的?大招?(?:已经)?好了)[，,]?)?(?:在)?等(?<actor>你们|你|他|她|他们)(?:先手|先开团)$");
    private static readonly Regex LowDamage = Rx(
        @"^(?<actor>我们|他们|你们|我|你|他|她)打(?<victim>我们|他们|你们|我|你|他|她)(?:跟|就跟|像|就像|就是|纯属|纯)?刮痧(?:一样)?$");
    // Anchored first-person reports only. A remaining timer overrides shorthand.
    private static readonly Regex CooldownReport = Rx(
        @"^我(?:的)?(?<skill>大招|技能|弹反|格挡)?(?:" +
        @"没(?:有)?(?:cd|冷却)(?:了)?(?:[，,]?(?:(?<go>可以开|能开了|可以上|可以打了)|(?<hold>(?:但|但是|不过)?先?别开(?:团)?)|(?:还有|还剩|还要等|再等)(?<seconds>[1-9][0-9]{0,2})(?:秒|s)))?" +
        @"|(?<ready>(?:(?:cd|冷却)(?:已经)?好了|转好了|冷却结束了?))" +
        @"|(?<waiting>(?:还)?在(?:cd|冷却)(?:中)?|(?:cd|冷却)(?:还)?没好))$");
    private static readonly Regex Cooldown = Rx(@"(?:弹反|格挡)(?:的|进|在|还在|进入)?(?:冷却|cd)");
    private static bool IsConditionalHit(string s, Match hit) =>
        Any(s[..(hit.Index + hit.Length)], "如果", "要是", "假如", "万一", "一旦", "等到", "假设", "等我", "等他", "等她", "等你", "倘若", "若是") ||
        (ConditionalHit.IsMatch(Tail(s, hit)) && !Any(s, "刚被", "刚才", "刚刚", "昨天", "上次", "上把", "当时", "就死了", "就剩", "就没了", "就倒了", "就跑了"));
    private static string ActionClause(string s, Match action)
    {
        const string separators = "，。！,!.、；;";
        int start = action.Index, end = action.Index + action.Length;
        while (start > 0 && !separators.Contains(s[start - 1])) --start;
        while (end < s.Length && !separators.Contains(s[end])) ++end;
        return s[start..end];
    }
    private static bool IsMovementOrder(string s, Match followedBy)
    {
        if (!followedBy.Success) return false;
        var tail = Tail(s, followedBy);
        return !Risk.IsMatch(tail) && !Cancel.IsMatch(tail) && !OpposingSubject.IsMatch(tail);
    }

    // An awaiting enemy plus a warning against melee means the enemy is baiting a punch.
    // A player waiting for someone to spend their parry is the inverse construction.
    internal static bool MeleeTrap(string input)
    {
        if (input.Length > 400) return false;
        var s = Spaces.Replace(input, "");
        return s.Length <= 400 && WarnPunch.IsMatch(s) && OpponentWaiting.IsMatch(s) && !Cooldown.IsMatch(s) &&
            !ParrySpent.IsMatch(s) && !ParryUse.IsMatch(s) && !Reported.IsMatch(s) && !s.Contains("没说");
    }

    private static List<IntentHint> Analyze(string s)
    {
        List<IntentHint> plan = [];
        void Put(string key, string sense, params string[] cover) => PutRule(IntentRule.General, key, sense, cover);
        void PutRule(IntentRule rule, string key, string sense, params string[] cover)
        {
            key = key.Trim('，', ',', '、', '。', '.', '!', '！', '；', ';');
            if (key.Length is 0 or > 55 || plan.Count >= 2) return;
            plan.Add(new(key, sense, cover) { Rule = rule });
        }
        if (Reported.IsMatch(s) || NonCombat.IsMatch(s) || Any(s, "不是让", "没让你", "没叫你", "我没让", "别听他", "并不是", "并没有", "假装", "并不想")) return plan;
        var statement = s.TrimEnd('。', '！', '!', '.');
        if (s.Contains("等") && WaitingToEngage.Match(statement) is { Success: true } wait)
        {
            PutRule(IntentRule.WaitingPlayer, wait.Value,
                $"I am waiting for {Person(Named(wait, "actor"), true)} to engage first. Preserve any ultimate status.",
                "先手", "等你先手", "先开团");
            return plan;
        }
        if (s.Contains("刮痧") && LowDamage.Match(statement) is { Success: true } attack &&
           Named(attack, "actor") != Named(attack, "victim"))
        {
            var who = Person(Named(attack, "actor"));
            PutRule(IntentRule.LowDamage, attack.Value,
                $"{who} {Verb(who, "deal")} almost no damage to {Person(Named(attack, "victim"), true)}.", "刮痧");
            return plan;
        }
        if (Any(s, "CD", "cd", "Cd", "cD", "冷却", "转好了"))
        {
            var report = CooldownReport.Match(statement);
            if (report.Success)
            {
                string skill = Named(report, "skill") switch
                {
                    "大招" => "my ultimate",
                    "弹反" or "格挡" => "my parry",
                    _ => "my ability"
                };
                var seconds = Named(report, "seconds");
                string[] overlaps = ["CD", "冷却", "没CD", "技能", "大招", "弹反", "格挡"];
                if (seconds.Length > 0)
                {
                    var unit = seconds == "1" ? "second" : "seconds";
                    PutRule(IntentRule.Waiting, report.Value, $"{skill} is not ready. It will be ready in {seconds} {unit}.", overlaps);
                }
                else if (report.Groups["hold"].Success)
                {
                    PutRule(IntentRule.HoldEngage, report.Value, "I have no cooldown, but do not engage.", [.. overlaps, "别开", "别开团"]);
                }
                else if (report.Groups["waiting"].Success)
                    PutRule(IntentRule.Waiting, report.Value, $"{skill} is not ready yet.", overlaps);
                else if (report.Groups["ready"].Success || report.Groups["go"].Success)
                    PutRule(IntentRule.Ready, report.Value, $"{skill} is ready now.", overlaps);
                else
                    PutRule(IntentRule.NoCooldown, report.Value, "No cooldown remaining for the speaker.", overlaps);
                return plan;
            }
        }
        if (Any(s, "弹反", "格挡") && !Cooldown.IsMatch(s) && !Any(s, "没被", "不是被", "没等", "不等", "别等", "不在等", "没在等", "没有被", "不是他", "没弹反", "没格挡"))
        {
            var hit = Passive.Match(s);
            if (!hit.Success)
            {
                hit = ActiveParry.Match(s);
                if (hit.Success && !Boundary.IsMatch(Tail(s, hit)) && !ConditionalHit.IsMatch(Tail(s, hit))) hit = Match.Empty;
            }
            var spent = ParrySpent.Match(s);
            if (!spent.Success) spent = ParryUse.Match(s);
            var waiting = OpponentWaiting.Match(s);
            var threat = ParryThreat.Match(s);
            if (threat.Success && !Boundary.IsMatch(Tail(s, threat))) threat = Match.Empty;
            var hero = NamedParry.Match(s); var roster = RosterPrefix(s, hero);
            if (hit.Success)
            {
                var a = Person(Named(hit, "actor")); var b = Person(Named(hit, "victim"), true);
                if (IsConditionalHit(s, hit))
                {
                    bool order = FollowUpOrder.IsMatch(Tail(s, hit));
                    PutRule(order ? IntentRule.ConditionalOrder : IntentRule.General, hit.Value,
                        $"Conditional parry: if {a} {Verb(a, "parry")} {b}. " +
                        (order ? "Then give the stated imperative to the team without adding a subject." : "Keep the following action conditional, not a past event."), "弹反", "格挡");
                }
                else Put(hit.Value, $"Completed parry: {a} parried {b}. {a} performed the parry.", "弹反", "格挡");
            }
            else if (spent.Success)
            {
                var actor = Person(Named(spent, "who"));
                Put(spent.Value, $"Parry user: {actor}. {actor} {Verb(actor, "parry")} first. The other player waits or baits it out.", "等你弹反", "弹反", "格挡", "等我", "等我们");
            }
            else if (threat.Success || (waiting.Success || roster != null) && WarnPunch.IsMatch(s))
            {
                var role = threat.Success ? threat : waiting.Success ? waiting : hero;
                var a = role == hero ? roster! : Person(Named(role, "actor")); var b = Person(Named(role, "who"), true);
                var action = threat.Success ? $"{a} may parry {b}" : $"{a} {(role == hero ? "is" : Be(a))} waiting to parry {b}";
                var rule = threat.Success ? IntentRule.General : b switch { "me" => IntentRule.CounterMe, "us" => IntentRule.CounterUs, _ => IntentRule.Counter };
                PutRule(rule, role.Value, $"Parry threat: {action}. Parrier: {a}. " + (WarnPunch.IsMatch(s) ? "Warning: avoid that melee attack." : ""),
                    "弹反", "格挡", "重拳", "重近战", "近战", "等你弹反", "重击", "等我", "等我们");
            }
        }
        if (Any(s, "掩护", "断后", "垫后", "保护", "保我", "保他", "保你", "保她"))
        {
            var cover = Cover.Match(s); var rear = RearGuard.Match(s);
            if (rear.Success && Boundary.IsMatch(Tail(s, rear))) PutRule(IntentRule.CoverEscape, rear.Value, "You fall back first. I stay behind to cover your escape.", "断后", "先走", "掩护", "退", "走", "撤", "跑", "垫后");
            else if (cover.Success)
            {
                var a = Person(Named(cover, "actor")); var b = Person(Named(cover, "victim"), true);
                var escape = Boundary.IsMatch(Tail(s, cover)) || Named(cover, "action") is "撤" or "撤退" or "后退" or "离开";
                var movement = !escape && Any(Tail(s, cover), "上路", "下路", "中路", "蓝路", "绿路", "黄路", "紫路", "过去", "开团", "切后排", "往前");
                var detail = escape ? " The person being covered retreats." : movement ?
                    " Include the covered player's movement to the specified lane or task." : " Preserve the stated destination or task.";
                PutRule(movement ? IntentRule.CoverMovement : IntentRule.General, cover.Value, $"Covering roles: {a} {Verb(a, "cover")} {b}." + detail, "掩护", "撤退", "保我", "保你");
            }
        }
        if (s.Contains("追"))
        {
            var m = Chase.Match(s);
            if (m.Success && Boundary.IsMatch(Tail(s, m)))
            {
                var p = Person(Named(m, "actor")); var v = Person(Named(m, "victim"), true);
                Put(m.Value, $"Pursuit: {p} {Be(p)} chasing {v}.", "追", "追我", "追他");
            }
        }
        if (Any(s, "跟伤害", "跟进", "补伤害", "跟输出", "补输出", "跟上"))
        {
            var m = Initiate.Match(s);
            if (m.Success && Named(m, "actor") != Named(m, "follow"))
            {
                Put(m.Value, $"Initiator: {Person(Named(m, "actor"))}. Follow-up player: {Person(Named(m, "follow"))}.", "先手", "我先上", "我先手", "你先手", "跟伤害");
            }
        }
        if (Any(s, "别", "不要"))
        {
            var t = TargetCorrection.Match(s);
            if (t.Success && Boundary.IsMatch(Tail(s, t)) && Named(t, "verb") == Named(t, "verb2") && Named(t, "first") != Named(t, "second"))
            {
                var verb = Named(t, "verb") switch { "救" => "save", "拉" => "pull", "保" => "protect", "追" => "chase", "打" => "attack", _ => "catch" };
                var temporary = t.Value.StartsWith("先", StringComparison.Ordinal);
                var timing = temporary ? " yet" : "";
                PutRule(temporary ? IntentRule.HoldForNow : IntentRule.General, t.Value,
                    $"Do NOT {verb} {Person(Named(t, "first"), true)}{timing}. Requested action: {verb} {Person(Named(t, "second"), true)}.",
                    Named(t, "verb") + Named(t, "first"), Named(t, "verb") + Named(t, "second"), "先别", "先不要", "别救我");
            }
        }
        var building = PrioritizeBuilding.Match(s);
        if (building.Success)
            Put(building.Value, "Focus the specified building first. Do not fight enemy heroes. Preserve the lane.", "别打", "打人", "别追", "别管人", "杀人", "打英雄");
        if (Any(s, "救援", "RescueBeam"))
        {
            var rescue = SaveRescue.Match(s);
            if (rescue.Success) Put(rescue.Value, "Do not use the rescue ability. The speaker can get out without help.", "救援", "救援光束", "别交", "自己走");
        }
        if (Any(s, "守护神", "Patron", "patron") && !Any(s, "要是", "等守护神", "如果", "等Patron", "不是", "以为", "快要", "能打赢", "能打过", "打不了人", "能打到", "可以打到", "打不了我们", "能打人", "能打我", "能打你", "能打他", "可以攻击我", "打不动", "等到"))
        {
            var target = Patron.Match(s); var kills = PrioritizeKills.Match(s);
            if (kills.Success) Put(kills.Value, "Prioritize enemy heroes. Do not hit the Patron.", "守护神", "打人", "先杀人");
            else if (target.Success && target.Groups["open"].Success && Notify.IsMatch(Tail(s, target)) &&
                !Any(s, "假如", "假设", "已经", "现在", "刚刚", "刚", "别叫我", "不要叫我"))
                PutRule(IntentRule.NotifyPatron, target.Value, "Request: notify me when the Patron becomes vulnerable.", "守护神", "能打", "可以打", "能打了", "无敌", "Patron");
            else if (target.Success && (!target.Groups["bare"].Success || Boundary.IsMatch(Tail(s, target))) && !NotCurrent.IsMatch(Tail(s, target)) && !Any(s, "一旦", "假如", "假设", "等到", "等他", "在等", "问一下", "问你"))
            {
                var closed = !target.Groups["open"].Success;
                var cue = closed ? "The Patron is not vulnerable yet. It cannot be attacked." :
                    "The Patron is vulnerable now. This describes a target, not fight odds.";
                if (!closed && IgnorePlayers.IsMatch(s)) cue += " Focus the Patron over heroes.";
                PutRule(closed ? IntentRule.General : IntentRule.Vulnerable, target.Value, cue, "能打", "可以打", "打不了", "不能打", "无敌", "守护神", "Patron", "能打了");
            }
        }
        if (s.Contains("换家") || s.Contains("偷家"))
        {
            var stop = Defend.Match(s); var race = Race.Match(s);
            if (stop.Success) Put(stop.Value, "Cancel the base race. Return to defend our own base.", "换家", "偷家", "回防");
            else if (race.Success && Risk.IsMatch(Tail(s, race)))
                Put(race.Value, "Warning about losing a base race. Preserve the warning, do not order a race.", "换家", "回防", "回去");
            else if (race.Success && !Cancel.IsMatch(Tail(s, race))) Put(race.Value, "Base race: focus their base. Do not return to defend ours.", "换家", "回防", "回去");
        }
        if (Any(s, "骗", "别真开"))
        {
            var m = ForceSpell.Match(s);
            if (m.Success) Put(m.Value, "Bait out the enemy ability without actually committing to a fight.", "强开", "开团", "骗大");
        }
        if (Any(s, "差点", "差一", "险些") && !Any(s, "送了礼", "送了个", "送了一", "送了他", "送了你", "快递", "礼物", "送给", "差点没"))
        {
            var m = NearFeed.Match(s);
            if (m.Success) PutRule(IntentRule.NearMiss, m.Value, "Near miss: almost died or almost gave away a kill. No actual death.", "笑死", "白给", "送了", "送人头", "送死", "送掉");
        }
        if (Any(s, "别急", "别激动", "别生气"))
        {
            var m = Calm.Match(s);
            if (m.Success) Put(m.Value, "Reassurance: calm down, no offense. This is about feelings, not movement or timing.", "别急", "别生气", "菜");
        }

        var conditional = ConditionalExit.Match(s);
        if (conditional.Success && !Any(s, "别说", "不是", "不代表", "你以为", "假如", "未必", "假装", "等他们"))
            Put(conditional.Value, "Conditional retreat only IF the fight is unwinnable. Keep the condition.", "打不过", "打不赢", "撤", "撤退", "走", "先撤");
        else if (Any(s, "撤", "退", "走", "追", "跑", "拉开", "往后", "等我", "等人", "等等", "等队友") &&
            !Any(s, "如果", "假如", "假设", "要是", "万一", "除非", "不管是", "是不是", "差点", "你以为", "他说", "不能不", "我不想", "不许不"))
        {
            var enemy = EnemyRetreat.Match(s); var stay = NoRetreat.Match(s); var hold = Hold.Match(s);
            var leave = PullBack.Match(s); var move = Move.Match(s); var lose = EnemyLosing.Match(s);
            var split = MixedOrder.Match(s);
            if (split.Success) Put(split.Value, "The speaker pulls back. You stay in place. Keep these two orders separate.", "别走", "撤", "撤退", "我先走");
            else if (enemy.Success && !Any(s, "逼他们", "别让", "不让", "追不上", "让他们撤", "等他们", "没撤"))
                Put(enemy.Value, "Enemy movement: the enemy is pulling back. Keep their action separate from our orders.", "撤", "撤了", "撤退", "他们在撤退", "跑了");
            else if (lose.Success)
            {
                var pursue = PursuitOrder.Match(s);
                if (pursue.Success && !Any(s, "别追", "不要追", "不追", "不用追", "不许追", "别再追", "停追", "停止追", "别去追", "再追", "别让", "不让", "等他", "先别", "等我"))
                {
                    PutRule(IntentRule.Pursue, lose.Value, "The enemy cannot beat us. Our team should chase them.", "打不过", "打不赢", "追", "追上去", "追击", "追他们", "追他");
                }
                else Put(lose.Value, "Fight odds: the enemy cannot beat our side. Our side has the advantage.", "打不过", "打不赢");
            }
            else if (stay.Success && !leave.Success && !Any(s, "别走开", "别走错", "别走这"))
            {
                bool press = IsMovementOrder(s, stay) && Any(Tail(s, stay), "往前", "跟我冲", "向前", "压上去", "追上去", "继续推");
                Put(stay.Value, press ? "Stay in the fight and press forward. No retreat." : "Stay here or stay in the fight. Do NOT pull back.",
                    "别走", "别撤", "撤退", "别退", "退");
            }
            else if (hold.Success && !leave.Success)
                Put(hold.Value, "Hold position and wait. Do not advance yet.", "别上", "等我", "别冲", "别去", "别过去");
            else if (leave.Success && !stay.Success && !Any(s, "假撤", "为什么", "假装", "没说", "不是让", "要撤还是", "撤不了", "别往后", "换家", "掩护", "断后", "撤了他"))
            {
                var later = ReturnFight.Match(s, leave.Index);
                var rest = later.Success ? ActionClause(s, later) : "";
                if (later.Success && Cancel.IsMatch(rest) && !OpposingSubject.IsMatch(rest))
                    Put(leave.Value, "Retreat now. Preserve the negation on the later action. Do not add a return to battle.", "撤", "撤退", "先撤", "先退", "再打", "再上");
                else if (later.Success && !Risk.IsMatch(rest) && !OpposingSubject.IsMatch(rest) && !Cancel.IsMatch(rest))
                    Put(leave.Value, "Two stages: retreat first, then re-engage as stated. Retain the trigger or timing.", "撤", "撤退", "先撤", "先退");
                else if (!Any(s, "打不赢就", "打不过就", "打不了就", "别追他", "等他撤", "等他们", "我说"))
                    Put(leave.Value, "Retreat: get out or fall back. Preserve who is told to leave.", "撤退", "先撤", "快撤", "后撤");
            }
            else if (move.Success && !Opposite.IsMatch(s) && !Any(s, "断后", "掩护", "换家", "偷家", "守护神", "patron", "Patron", "别走", "别撤", "别跑", "走中路", "回家买", "走位", "我先走"))
            {
                var bad = Losing.IsMatch(s); var good = Winning.IsMatch(s);
                if (bad && !good) PutRule(IntentRule.Disengage, Named(move, "word"), "Direction: RETREAT. All repetitions mean one urgent order to get out.", "走", "快走", "走走", "走走走", "打不过", "打不赢", "来了");
                if (good && !bad) Put(Named(move, "word"), "Direction: ENGAGE. Here 走 means move in together to fight.", "走", "快走", "走走", "走走走", "能打");
            }
        }
        return plan;
    }
    internal static Term[] Apply(string raw, Term[] original, Term[] enriched, Func<string, bool> blocked, Func<Term, bool> personal)
    {
        if (raw.Length is < 2 or > 400 || Any(raw, "http://", "https://", "www.") || !raw.Any(x => x is >= '\u3400' and <= '\u9fff')) return enriched;
        var s = Spaces.Replace(raw, "");
        var candidates = Analyze(s);
        bool questionOrCondition = Reported.IsMatch(s) || Any(s, "如果", "假如", "万一", "等他们", "打不赢就", "打不过就");
        bool objective = Any(s, "守护神", "Patron", "patron");
        // A conditional report must not turn into an unconditional stock order.
        if (questionOrCondition || objective)
            enriched = enriched.Where(t => personal(t) || t.Kind == "name" ||
               (!(questionOrCondition && t.Source is "撤退" or "撤" or "撤了" or "先撤" or "快撤" or "别走" or "开团" or "追" or "快走") &&
                !(objective && t.Source is "能打" or "不能打" or "可以打"))).ToArray();
        if (candidates.Count == 0) return enriched;
        var high = new List<IntentHint>();
        var cost = 0;
        foreach (var cue in candidates)
        {
            if (blocked(cue.Source) || blocked(raw) || cue.Overlaps.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase) && blocked(k))) continue;
            var n = cue.Source.Length + cue.Target.Length;
            if (cost + n > MessageLexicon.MaxChars) continue;
            high.Add(cue); cost += n;
        }
        if (high.Count == 0) return enriched;
        int count = high.Count;
        var all = new List<Term>(high);
        foreach (var t in enriched)
        {
            if (personal(t) || t.Kind == "name") { all.Add(t); continue; }
            if (high.Any(g => g.Covers(t.Source))) continue;
            if (!original.Contains(t))
            {
                int n = t.Source.Length + t.Target.Length;
                if (count >= MessageLexicon.MaxHints || cost + n > MessageLexicon.MaxChars) continue;
                count++; cost += n;
            }
            all.Add(t);
        }
        return all.Take(40).ToArray();
    }
}
