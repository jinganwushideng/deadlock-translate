using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    // Han sentences have no word spaces. Keep Latin/Cyrillic token boundaries, while
    // allowing both 中文外号没大招 and Bebop没大招. Never match QSR inside qsrhelper.
    private const string HanRanges = @"\p{IsCJKUnifiedIdeographs}\p{IsCJKUnifiedIdeographsExtensionA}";
    private const string SpacedWordChar = @"[\p{L}\p{N}_-[" + HanRanges + "]]";
    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff';
    public static string Pattern(string source) => WordPattern(source, SpacedWordChar);
    private static string WordPattern(string source, string word) =>
        (source.Length > 0 && IsHan(source[0]) ? "" : "(?<!" + word + ")")
    + Regex.Escape(source) + (source.Length > 0 && IsHan(source[^1]) ? "" : "(?!" + word + ")");
    // Cheap ordinal shortlist first: do not construct a regex for every word in the expanded lexicon.
    public Term[] Match(string text) => Match(text, Volatile.Read(ref current));
    // Visit each initial once. Restore glossary order for ties regardless of input order.
    private static IEnumerable<int> CandidateIndices(string text, ILookup<char, int> index)
    {
        var seen = new HashSet<char>();
        foreach (var c in text)
        {
            var key = DraftInitial(c);
            if (seen.Add(key)) foreach (var i in index[key]) yield return i;
        }
    }
    private static Term[] Match(string text, Snapshot snapshot)
    {
        var hits = new List<int>();
        foreach (var i in CandidateIndices(text, snapshot.IncomingIndex))
        {
            var source = snapshot.Items[i].Source;
            if (text.Contains(source, StringComparison.OrdinalIgnoreCase) && snapshot.Matcher(source).IsMatch(text)) hits.Add(i);
        }
        return hits.OrderByDescending(i => snapshot.Items[i].Source.Length).ThenBy(i => i)
            .Take(40).Select(i => snapshot.Items[i]).ToArray();
    }
    public OutgoingTerm[] MatchOutgoing(string text) => MatchOutgoing(text, Volatile.Read(ref current));
    private static OutgoingTerm[] MatchOutgoing(string text, Snapshot snapshot)
    {
        if (!text.Any(IsHan)) return [];
        return CandidateIndices(text, snapshot.OutgoingIndex)
            .Where(i => text.Contains(snapshot.Outgoing[i].Chinese, StringComparison.Ordinal))
            .Order().Take(30).Select(i => snapshot.Outgoing[i]).ToArray();
    }
    public string PrepareOutgoing(string text, OutgoingTerm[] glossary)
    {
        var snapshot = Volatile.Read(ref current);
        var replacements = glossary.Where(t => !snapshot.Disabled.Contains(t.Chinese.Trim())).DistinctBy(t => t.Chinese).OrderByDescending(t => t.Chinese.Length).ToArray();
        if (replacements.Length == 0) return text;
        var map = replacements.ToDictionary(t => t.Chinese, StringComparer.Ordinal);
        var identifiers = DraftIdentifiers.Matches(text);
        return Regex.Replace(
            text,
            string.Join("|", replacements.Select(t => Regex.Escape(t.Chinese))),
            m =>
        {
            var term = map[m.Value];
            if (identifiers.Any(id => m.Index < id.Index + id.Length && id.Index < m.Index + m.Length)) return m.Value;
            var context = snapshot.ItemAliases.Contains(term.Chinese)
                ? ItemCallout(snapshot, text, m.Index, m.Length)
                : ResolvesAmbiguity(snapshot, snapshot.OutgoingCandidate(term), text, m.Index, m.Length, outgoing: true);
            return context ? term.English : m.Value;
        },
            RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(50));
    }

    private static Term? FindExact(string text, Snapshot snapshot)
    {
        var normalized = text.Normalize(System.Text.NormalizationForm.FormKC).Replace('’', '\'')
            .Trim().Trim('!', '?', '.', '。', '…').Trim();
        if (snapshot.Exact.TryGetValue(normalized, out var term)) return term;
        return snapshot.Exact.GetValueOrDefault(Regex.Replace(normalized, @"\s+", " ", RegexOptions.CultureInvariant));
    }

    public string? Exact(string text, bool bilingual, bool chinese = true) =>
        Exact(text, bilingual, chinese, Volatile.Read(ref current));
    // An entire chat message can address a hero. Keep ordinary glossary
    // lookups (e.g. build text) conservative about words like "silver".
    internal string? ExactIncomingChat(string text, bool bilingual, bool chinese) =>
        Exact(text, bilingual, chinese, Volatile.Read(ref current), heroCallout: true);
    private string? Exact(string text, bool bilingual, bool chinese, Snapshot snapshot, bool heroCallout = false)
    {
        var term = FindExact(text, snapshot);
        if (term?.Ambiguous == true && !(heroCallout && snapshot.HeroCallouts.Contains(term.Source))) return null;
        if (!chinese && (term?.Kind != "name" || string.IsNullOrEmpty(term.English))) return null;
        return term == null ? null : Display(term, bilingual, chinese);
    }
    internal string? ExactChatPhrase(string text, TranslationLanguage target)
    {
        if (FindExact(text, Volatile.Read(ref current)) is not { Kind: "phrase", Ambiguous: false } term) return null;
        if (target.ChineseGlossary) return term.Target;
        if (target.Id == "en" && term.English.Equals(term.Source, StringComparison.OrdinalIgnoreCase)) return text;
        return null;
    }
}
