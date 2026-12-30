using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed record HeroCorrection(string Source, string Target, string English, string Reason, int Start, int Length)
{
    internal Term? ResolvedTerm { get; init; }
}
public sealed record HeroCorrectionResult(string Text, HeroCorrection[] Corrections, int Revision = 0);

internal static class HeroNameCorrection
{
    private sealed record Form(string Source, string Pinyin, bool ContextOnly);
    private sealed record Hero(string English, string Chinese, Form[] Forms);
    private sealed record Data(Hero[] Heroes, Dictionary<string, string> Syllables,
        Dictionary<string, string>? LocalizedOnly = null);
    private sealed record HanName(Hero Hero, Form Form);
    private sealed record EnglishName(Hero Hero, string Spelling, int Words);
    private sealed record Candidate(int Start, int Length, Hero Hero, string Reason, Form? Form = null);

    private sealed class Index(Data data)
    {
        public readonly Dictionary<char, string> Reading = data.Syllables
            .SelectMany(pair => pair.Value.Select(character => (character, pair.Key)))
            .ToDictionary(pair => pair.character, pair => pair.Key);
        public readonly ILookup<string, HanName> Han = data.Heroes
            .SelectMany(hero => hero.Forms.Select(form => new HanName(hero, form)))
            .ToLookup(name => name.Form.Pinyin, StringComparer.Ordinal);
        public readonly ILookup<int, EnglishName> English = data.Heroes.Select(hero =>
            new EnglishName(hero, hero.English.ToLowerInvariant(), LatinWords.Matches(hero.English).Count))
            .ToLookup(name => name.Words);
        public readonly Dictionary<string, Hero> Canonical = data.Heroes.ToDictionary(hero => hero.English, StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> LocalizedOnly = new(data.LocalizedOnly ?? [], StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Exact = data.Heroes
            .SelectMany(hero => hero.Forms.Select(form => form.Source).Append(hero.English).Append(hero.Chinese))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // One immutable set of buckets per glossary revision. Preserve the original
    // ordinal prefilter and term-boundary regexes, including legacy/hidden aliases.
    internal sealed class ProtectionIndex
    {
        private readonly Dictionary<char, string[]> buckets;
        private readonly Dictionary<char, string[]> namesByInitial;

        // Reuse the active glossary, including personal names. Only accept partial
        // names while typing a purchase, never an arbitrary noun after 买/出.
        internal bool StartsName(ReadOnlySpan<char> text, bool partial)
        {
            if (text.IsEmpty || !namesByInitial.TryGetValue(Initial(text[0]), out var names)) return false;
            foreach (var name in names)
            {
                if (partial && name.AsSpan().StartsWith(text, StringComparison.OrdinalIgnoreCase)) return true;
                if (!text.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (text.Length == name.Length || !char.IsAsciiLetterOrDigit(name[^1]) ||
                    !char.IsAsciiLetterOrDigit(text[name.Length]) && text[name.Length] != '_') return true;
            }
            return false;
        }

        private static char Initial(char c) =>
            char.IsHighSurrogate(c) ? '\uD800' : char.ToUpperInvariant(c);

        internal ProtectionIndex(Term[] items)
        {
            namesByInitial = items.Where(t => t.Kind == "name" && t.English.Length > 0)
                .SelectMany(t => new[] { t.Source, t.Target })
                .Where(name => name.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase)
                .GroupBy(name => Initial(name[0])).ToDictionary(g => g.Key, g => g.ToArray());
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var term in items) sources.Add(term.Source);
            foreach (var term in items)
            {
                if (term.Kind != "name") continue;
                sources.Add(term.Target);
                if (term.LegacyTarget.Length > 0) sources.Add(term.LegacyTarget);
            }
            if (Names.Value is { } names) sources.UnionWith(names.Exact);
            buckets = sources.GroupBy(s => Initial(s[0])).ToDictionary(g => g.Key, g => g.ToArray());
        }

        internal void AddMatches(string text, Func<string, Regex> matcher, List<(int Index, int Length)> spans)
        {
            // Correct caps input at 1024 UTF-16 code units. A single regex pass
            // covers all occurrences, so only visit each initial once per message.
            Span<char> seen = stackalloc char[text.Length];
            int used = 0;
            foreach (char c in text)
            {
                var initial = Initial(c);
                if (seen[..used].Contains(initial)) continue;
                seen[used++] = initial;
                if (!buckets.TryGetValue(initial, out var sources)) continue;
                foreach (var source in sources)
                {
                    if (source.Length > text.Length || !text.Contains(source, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var match in matcher(source).EnumerateMatches(text))
                        spans.Add((match.Index, match.Length));
                }
            }
        }
    }

    private static readonly Lazy<Index?> Names = new(Load);
    internal static bool IsHeroName(string value) => Names.Value?.Canonical.ContainsKey(value)==true;
    private static readonly Regex HanRuns = Pattern(@"[\u3400-\u9fff]+");
    private static readonly Regex LatinWords = Pattern(@"(?<![\p{L}\p{N}_-[\p{IsCJKUnifiedIdeographs}\p{IsCJKUnifiedIdeographsExtensionA}]])[a-z]+(?![\p{L}\p{N}_-[\p{IsCJKUnifiedIdeographs}\p{IsCJKUnifiedIdeographsExtensionA}]])");
    private static readonly Regex MultiwordGap = Pattern(@"^[ \t]+(?:&[ \t]+)?$");
    private static readonly Regex MultipleSpaces = Pattern(@"[ \t]+");
    private static readonly Regex Identifiers = Pattern(@"(?:[a-z][a-z0-9+.-]*://|www\.)[^\s，。！？、；]+|[@#][\p{L}\p{N}_]+|[\p{L}\p{N}_]+(?:[.@#/\\:_’'-][a-z0-9_\u3400-\u9fff]+)+|\[[a-z]:[0-9]+:[0-9]+\]");
    // A classifier distinguishes an equipment request from a verb in ordinary speech.
    internal const string ItemRequest = @"(?:(?:来|來|整|搞|弄|拿|求|给|給|安排)(?:我|我们|我們|队友|隊友)?\s*(?:一|1|两|兩|2)?\s*(?:个|個|件|把|套)|(?:能不能|可不可以|麻烦|请|先|再|直接|帮我|给我|求|快|需要)\s*(?:来|來|整|搞|弄|拿|安排)(?:一下|下)?)";
    // Drafts often arrive one IME commit at a time. Keep a hero card while
    // a request is incomplete, without applying these fragments on a send.
    private const string PurchaseLead = @"(?:(?:你|请|請|麻烦|麻煩|能不能|可以|帮我|幫我|先|再|快|赶紧|趕緊|记得|記得|考虑|考慮|需要|要|该|該)\s*){0,3}";
    private static readonly Regex PendingRequest = Pattern(@"^" + PurchaseLead +
        @"(?:(?:来|來|整|搞|弄|拿|求|给|給|安|安排)(?:我|我们|我們|队友|隊友)?\s*(?:一|1|两|兩|2)?|能不?|可不?可?|麻|帮|幫|赶|趕|记|記|考|需)?\s*$");
    private static readonly Regex Purchase = Pattern(
        @"^" + PurchaseLead + @"(?:" + ItemRequest + @"|(?:出|买|買|购买|購買|补|補|做|卖|賣|换|換)(?:了|一下)?\s*(?:一|1)?\s*(?:个|個|件|把|套)?|(?:buy|build|rush|sell)\b(?:\s+an?\b)?)\s*");
    internal static bool HasLoadoutContext(ReadOnlySpan<char> after, Lazy<ProtectionIndex> protection, bool draft)
    {
        var next = after.TrimStart();
        if (!next.IsEmpty && next[0] is ',' or '，' or '、' or ':' or '：')
            next = next[1..].TrimStart();
        if (next.IsEmpty) return draft && !after.Trim().IsEmpty;
        if (draft && next.Length <= 24 && PendingRequest.IsMatch(next)) return true;
        var purchase = Purchase.EnumerateMatches(next);
        if (purchase.MoveNext())
        {
            var rest = next[purchase.Current.Length..];
            return rest.IsEmpty ? draft : protection.Value.StartsName(rest, draft);
        }
        return after.Length != next.Length && protection.Value.StartsName(next, false);
    }
    private static readonly Regex ChineseCommand = Pattern(@"(?:集火|小心|击杀|抓一下|盯住|救一下|保一下|对面(?:的)?|敌方(?:的)?|我方(?:的)?)\s*$");
    private static readonly Regex ChineseCallout = Pattern(@"^\s*(?:(?:没|没有|沒有)大(?:招|(?=$|[了吧啊吗嗎呢，、。！？,.;；…!?\s]))|大招(?:好了|没好|还在冷却)|[残殘丝絲]血|消失了|没技能|没闪|交(?:大招|技能|闪现)|在(?:后面|後面|后方|後方|左边|左邊|右边|右邊|中路|左路|右路|蓝路|藍路|黄路|黃路|紫路|绿路|綠路))");
    private static readonly Regex EnglishCommand = Pattern(@"(?:^|[,;.!?，；。！？、])\s*(?:(?:please|pls)\s+)?(?:focus|kill|stun|gank|silence|protect)\s+$");
    private static readonly Regex EnglishCallout = Pattern(@"^\s+(?:(?:(?:has|have)\s+)?no\s+(?:ult|ultimate)|(?:used|has|have)\s+(?:ult|ultimate)|(?:is\s+)?(?:low|one\s+hp|dead|missing|behind)|ults?\s+down)\b");
    private static readonly Regex TacticalEnglishCallout = Pattern(@"^\s+(?:(?:has\s+)?no\s+(?:ult|ultimate)|used\s+(?:ult|ultimate))(?:\s*[.!?,;。！？、，；]|\s*$)");
    private static readonly HashSet<string> OrdinaryHan = ["比例", "门市", "門市"];
    private static readonly HashSet<string> CommonEnglish = new(StringComparer.OrdinalIgnoreCase)
    {
        "Apollo", "Billy", "Calico", "Drifter", "Graves", "Holliday", "Mina", "Paige", "Paradox", "Pocket",
        "Rat King", "Seven", "Silver", "The Doorman", "Victor", "Vyper", "Warden"
    };
    private static readonly HashSet<string> OrdinaryEnglish = new(StringComparer.OrdinalIgnoreCase)
    {
        "bills", "driver", "flash", "gravel", "grave", "have", "hate", "hays", "hazy", "hazel", "holiday",
        "page", "rocket", "sever", "sewer", "shiver", "sliver", "slivers", "victim", "victory", "viper", "vicious", "wardens"
    };

    private static Regex Pattern(string expression) => new(expression,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    private static Index? Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "hero-correction.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var data = JsonSerializer.Deserialize<Data>(stream, ConfigStore.Json);
            if (data is not { Heroes.Length: > 0, Syllables.Count: > 0 } ||
                data.Syllables.Values.Any(string.IsNullOrEmpty) ||
                data.Heroes.Any(hero => hero is null || string.IsNullOrWhiteSpace(hero.English) ||
                    string.IsNullOrWhiteSpace(hero.Chinese) || hero.Forms == null ||
                    hero.Forms.Any(form => form is null || string.IsNullOrWhiteSpace(form.Source) ||
                        string.IsNullOrWhiteSpace(form.Pinyin)))) return null;
            return new Index(data);
        }
        catch (IOException) { return null; }
        catch (JsonException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }

    internal static bool IsCanonical(string? name) =>
        name != null && Names.Value?.Canonical.ContainsKey(name) == true;

    // The exact-match vocabulary is wider than the active roster. Never use
    // the additional localizations as roster evidence or spelling candidates.
    internal static string? LocalizedName(string english) => Names.Value is { } index
        ? index.Canonical.GetValueOrDefault(english)?.Chinese ?? index.LocalizedOnly.GetValueOrDefault(english)
        : null;

    internal static bool IsCanonicalRoster(IReadOnlyCollection<string>? roster) =>
        Names.Value is { } names && IsValidRoster(roster, names.Canonical.Keys);

    private static bool IsValidRoster(IReadOnlyCollection<string>? roster, IReadOnlyCollection<string> canonicalHeroes)
    {
        if (roster?.Count != 12) return false;
        var official = canonicalHeroes.ToHashSet(StringComparer.Ordinal);
        return roster.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 12 &&
            roster.All(name => name != null && official.Contains(name));
    }

    public static HeroCorrectionResult Correct(string text, int revision, IReadOnlyDictionary<string, Term> defaults,
        IReadOnlyDictionary<string, Term> terms, Lazy<ProtectionIndex> protection, Func<string, Regex> matcher,
        IReadOnlyCollection<string>? roster, bool draft = false)
    {
        var names = Names.Value;
        if (names == null || text.Length is 0 or > 1024) return new(text, [], revision);
        var candidates = new List<Candidate>();
        try
        {
            FindHan(text, names, candidates, protection, draft);
            FindStandaloneEnglish(text, names, defaults, terms, candidates, protection, draft);
            List<(int Index, int Length)>? protectedSpans = null;
            bool Protected(int index, int length)
            {
                if (protectedSpans == null)
                {
                    protectedSpans = Identifiers.Matches(text).Select(match => (match.Index, match.Length)).ToList();
                    protection.Value.AddMatches(text, matcher, protectedSpans);
                }
                return protectedSpans.Any(span => Overlaps(index, length, span.Index, span.Length));
            }

            foreach (var match in TacticalEnglishMatches(text, roster, names.Canonical.Keys, Protected))
                candidates.Add(new(match.Start, match.Length, names.Canonical[match.English], match.Reason));

            if (candidates.Count == 0) return new(text, [], revision);
            var supported = candidates
                .Where(candidate => !Protected(candidate.Start, candidate.Length))
                .GroupBy(candidate => (candidate.Start, candidate.Length))
                .OrderByDescending(group => group.Key.Length).ThenBy(group => group.Key.Start)
                .ToArray();
            var corrections = new List<HeroCorrection>();
            foreach (var group in supported)
            {
                var candidate = group.First();
                if (supported.Any(other => Overlaps(candidate.Start, candidate.Length, other.Key.Start, other.Key.Length) &&
                        other.Any(alternative => alternative.Hero != candidate.Hero)) ||
                    corrections.Any(other => Overlaps(candidate.Start, candidate.Length, other.Start, other.Length))) continue;
                var term = Resolve(group, defaults, terms);
                if (term == null) continue;
                var source = text.Substring(candidate.Start, candidate.Length);
                if (source == term.Target) continue;
                corrections.Add(new HeroCorrection(source, term.Target, candidate.Hero.English, candidate.Reason, candidate.Start, candidate.Length)
                    { ResolvedTerm = term });
            }
            if (corrections.Count == 0) return new(text, [], revision);

            corrections.Sort((first, second) => first.Start.CompareTo(second.Start));
            var output = new StringBuilder(text.Length);
            var end = 0;
            foreach (var correction in corrections)
            {
                output.Append(text, end, correction.Start - end).Append(correction.Target);
                end = correction.Start + correction.Length;
            }
            output.Append(text, end, text.Length - end);
            return new(output.ToString(), corrections.ToArray(), revision);
        }
        catch (RegexMatchTimeoutException) { return new(text, [], revision); }
    }

    private static Term? Resolve(IEnumerable<Candidate> candidates, IReadOnlyDictionary<string, Term> defaults, IReadOnlyDictionary<string, Term> terms)
    {
        var english = candidates.First().Hero.English;
        bool Compatible(Term term, string source) => term.Kind == "name" &&
            term.English.Equals(english, StringComparison.OrdinalIgnoreCase) &&
            (!term.Ambiguous || defaults.GetValueOrDefault(source) == term);
        if (!terms.TryGetValue(english, out var term) || !Compatible(term, english)) return null;

        Term? edited = null;
        foreach (var source in candidates.Select(candidate => candidate.Form?.Source).Distinct())
        {
            if (source == null || !defaults.ContainsKey(source) && !terms.ContainsKey(source)) continue;
            if (!terms.TryGetValue(source, out var alias) || !Compatible(alias, source)) return null;
            if (defaults.GetValueOrDefault(source) == alias) continue;
            if (edited != null && (edited.Target != alias.Target || edited.LegacyTarget != alias.LegacyTarget)) return null;
            edited = alias;
        }
        return edited ?? term;
    }

    private static void FindHan(string text, Index names, List<Candidate> candidates,
        Lazy<ProtectionIndex> protection, bool draft)
    {
        // A second addressed hero can supply context for the first one. Keep
        // this local to adjacent names, without crossing intervening prose.
        List<Candidate>? pending = null;
        foreach (Match run in HanRuns.Matches(text))
        {
            var runEnd = run.Index + run.Length;
            for (var start = run.Index; start + 2 <= runEnd; start++)
            {
                var before = text.AsSpan(0, start);
                var command = ChineseCommand.IsMatch(before) || EnglishCommand.IsMatch(before);
                var clause = StartsClause(before);
                if (!command && !clause && !char.IsWhiteSpace(before[^1])) continue;
                var pinyin = new StringBuilder();
                for (var end = start; end < runEnd && end - start < 8; end++)
                {
                    if (!names.Reading.TryGetValue(text[end], out var reading)) break;
                    if (end > start) pinyin.Append('|');
                    pinyin.Append(reading);
                    if (end == start) continue;
                    var forms = names.Han[pinyin.ToString()];
                    if (!forms.Any()) continue;
                    var after = text.AsSpan(end + 1);
                    var standalone = IsStandalone(before, after);
                    var callout = ChineseCallout.IsMatch(after) || EnglishCallout.IsMatch(after) || command && EndsClause(after);
                    var loadout = !callout && !standalone && HasLoadoutContext(after, protection, draft);
                    var separated = !after.IsEmpty && (char.IsWhiteSpace(after[0]) || IsClausePunctuation(after[0]));
                    if (!callout && !standalone && !loadout && !separated && !after.IsEmpty) continue;
                    var length = end - start + 1;
                    var source = text.Substring(start, length);
                    if (names.Exact.Contains(source) || OrdinaryHan.Contains(source)) continue;
                    foreach (var name in forms)
                    {
                        if (!callout && name.Form.ContextOnly) continue;
                        var candidate = new Candidate(start, length, name.Hero, "中文同音", name.Form);
                        if (callout || loadout || standalone) candidates.Add(candidate);
                        else if (clause || pending != null) (pending ??= []).Add(candidate);
                    }
                }
            }
        }
        if (pending == null) return;
        for (var i = pending.Count - 1; i >= 0; i--)
        {
            var candidate = pending[i];
            var end = candidate.Start + candidate.Length;
            var next = end;
            while (next < text.Length && (char.IsWhiteSpace(text[next]) || text[next] is '，' or ',' or '、')) next++;
            if (next > end && candidates.Any(other => other.Start == next))
                candidates.Add(candidate);
            else if (next == text.Length && pending.Any(first => first.Start + first.Length < candidate.Start &&
                text.AsSpan(first.Start + first.Length, candidate.Start - first.Start - first.Length).Trim(" ，、,\t").IsEmpty))
                candidates.Add(candidate);
        }
    }

    private static void FindStandaloneEnglish(string text, Index names, IReadOnlyDictionary<string, Term> defaults,
        IReadOnlyDictionary<string, Term> terms, List<Candidate> candidates, Lazy<ProtectionIndex> protection, bool draft)
    {
        var words = LatinWords.Matches(text);
        for (var first = 0; first < words.Count; first++)
        {
            var start = words[first].Index;
            for (var last = first; last < words.Count && last - first < 3; last++)
            {
                if (last > first)
                {
                    var priorEnd = words[last - 1].Index + words[last - 1].Length;
                    if (!MultiwordGap.IsMatch(text.AsSpan(priorEnd, words[last].Index - priorEnd))) break;
                }
                var end = words[last].Index + words[last].Length;
                var length = end - start;
                if (length is < 4 or > 30) continue;
                var before = text.AsSpan(0, start);
                var after = text.AsSpan(end);
                if (!IsStandalone(before, after) && (!StartsClause(before) || !HasLoadoutContext(after, protection, draft))) continue;
                var source = MultipleSpaces.Replace(text.Substring(start, length).ToLowerInvariant(), " ");
                if (names.Exact.Contains(source) || OrdinaryEnglish.Contains(source)) continue;
                foreach (var name in names.English[last - first + 1])
                {
                    if (name.Spelling.Length < 5 || CommonEnglish.Contains(name.Hero.English) ||
                        defaults.GetValueOrDefault(name.Hero.English)?.Ambiguous == true ||
                        terms.GetValueOrDefault(name.Hero.English)?.Ambiguous == true) continue;
                    var reason = EnglishEdit(source, name.Spelling);
                    if (reason != null) candidates.Add(new(start, length, name.Hero, reason));
                }
            }
        }
    }

    internal static (int Start, int Length, string English, string Reason)[] TacticalEnglishMatches(
        string text, IReadOnlyCollection<string>? roster, IReadOnlyCollection<string> canonicalHeroes,
        Func<int, int, bool> isGlossaryProtected, bool enabled = true)
    {
        if (!enabled || text.Length is < 5 or > 1024 || !IsValidRoster(roster, canonicalHeroes)) return [];
        var official = canonicalHeroes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var present = roster!.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = official.Where(name => present.Contains(name) && name.Length is >= 5 and <= 32 &&
            name.All(char.IsAsciiLetter)).Select(name => (Name: name, Lower: name.ToLowerInvariant())).ToArray();
        var matches = new List<(int, int, string, string)>();
        try
        {
            var identifiers = Identifiers.Matches(text);
            foreach (Match token in LatinWords.Matches(text))
            {
                if (token.Length is < 5 or > 32 || official.Contains(token.Value) || OrdinaryEnglish.Contains(token.Value)) continue;
                var before = text.AsSpan(0, token.Index);
                var after = text.AsSpan(token.Index + token.Length);
                var command = (EnglishCommand.IsMatch(before) || ChineseCommand.IsMatch(before)) && EndsClause(after);
                if (!command && !((TacticalEnglishCallout.IsMatch(after) || ChineseCallout.IsMatch(after)) && StartsClause(before))) continue;
                if (after.IndexOfAny('@', '/') >= 0 || before.Contains("://", StringComparison.Ordinal) ||
                    identifiers.Any(identifier => Overlaps(token.Index, token.Length, identifier.Index, identifier.Length))) continue;
                var source = token.Value.ToLowerInvariant();
                var near = candidates.Select(name => (name.Name, Reason: OneEdit(source, name.Lower)))
                    .Where(name => name.Reason != null).Take(2).ToArray();
                if (near.Length == 1 && !isGlossaryProtected(token.Index, token.Length))
                    matches.Add((token.Index, token.Length, near[0].Name, near[0].Reason!));
            }
        }
        catch (RegexMatchTimeoutException) { return []; }
        return matches.ToArray();
    }

    private static string? OneEdit(string source, string target)
    {
        var diff = source.Length - target.Length;
        if (diff is < -1 or > 1) return null;
        var index = 0;
        while (index < source.Length && index < target.Length && source[index] == target[index]) index++;
        if (diff == -1 && source.AsSpan(index).SequenceEqual(target.AsSpan(index + 1))) return "英文漏字";
        if (diff == 1 && source.AsSpan(index + 1).SequenceEqual(target.AsSpan(index))) return "英文多字";
        if (diff != 0 || index == source.Length) return null;
        if (index + 1 < source.Length && source[index] == target[index + 1] && source[index + 1] == target[index] &&
            source.AsSpan(index + 2).SequenceEqual(target.AsSpan(index + 2))) return "英文字母顺序颠倒";
        return source.AsSpan(index + 1).SequenceEqual(target.AsSpan(index + 1)) ? "英文一处拼写差异" : null;
    }

    private static string? EnglishEdit(string source, string target)
    {
        var diff = source.Length - target.Length;
        if (diff is < -1 or > 2) return null;
        var index = 0;
        while (index < source.Length && index < target.Length && source[index] == target[index]) index++;
        if (diff == -1 && index > 0 && IsLatin(target[index]) &&
            source.AsSpan(index).SequenceEqual(target.AsSpan(index + 1))) return "英文漏字";
        if (diff > 0 && index > 0 && IsLatin(source[index]) && source[index] == source[index - 1] &&
            AllRepeated(source.AsSpan(index, diff), source[index]) && source.AsSpan(index + diff).SequenceEqual(target.AsSpan(index)))
            return "英文重复按键";
        if (diff == 0 && index + 1 < source.Length && IsLatin(source[index]) && IsLatin(source[index + 1]) &&
            source[index] == target[index + 1] && source[index + 1] == target[index] &&
            source.AsSpan(index + 2).SequenceEqual(target.AsSpan(index + 2))) return "英文字母顺序颠倒";
        if (target.Length < 7 || index == 0 || index >= source.Length || !IsLatin(source[index])) return null;
        if (diff == 0 && IsLatin(target[index]) && source.AsSpan(index + 1).SequenceEqual(target.AsSpan(index + 1)) ||
            diff == 1 && source.AsSpan(index + 1).SequenceEqual(target.AsSpan(index))) return "英文一处拼写差异";
        return null;
    }

    private static bool AllRepeated(ReadOnlySpan<char> text, char value)
    {
        foreach (var letter in text) if (letter != value) return false;
        return true;
    }

    private static bool IsLatin(char value) => value is >= 'a' and <= 'z';
    private static bool Overlaps(int start, int length, int otherStart, int otherLength) =>
        start < otherStart + otherLength && otherStart < start + length;
    private static bool StartsClause(ReadOnlySpan<char> before) => before.Trim() is { Length: 0 } || IsClausePunctuation(before.TrimEnd()[^1]);
    private static bool EndsClause(ReadOnlySpan<char> after) => after.Trim() is { Length: 0 } || IsClausePunctuation(after.TrimStart()[0]);
    private static bool IsClausePunctuation(char character) => character is ',' or '，' or '、' or ';' or '；' or '.' or '。' or '!' or '！' or '?' or '？' or '…';
    private static bool IsStandalone(ReadOnlySpan<char> before, ReadOnlySpan<char> after)
    {
        if (!before.Trim().IsEmpty) return false;
        foreach (var character in after)
        {
            if (!char.IsWhiteSpace(character) && character is not ('.' or '。' or '!' or '！' or '?' or '？' or '…')) return false;
        }
        return true;
    }
}
