using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    private bool ControllerAlias(Term term, bool inputDevices) => inputDevices && term.Kind=="name"
        && (term.English=="Mo & Krill" || term.English=="Armor Piercer")
        && term.Source.ToLowerInvariant() is "m&k" or "mnk" or "m+k" or "mkb" or "m & k"
        && defaultTerms.TryGetValue(term.Source,out var stock) && stock==term;

    public (string Text, Dictionary<string, string> Map) Protect(string text, bool bilingual, bool resolveContext = false, bool namesOnly = false, bool chinese = true)
    {
        var p = Prepare(text, bilingual, resolveContext, namesOnly, chinese);
        return (p.Text, p.Map);
    }
    public PreparedTermText Prepare(string text, bool bilingual, bool resolveContext = true, bool namesOnly = true, bool chinese = true, bool preview = false)
    {
        var snapshot = Volatile.Read(ref current);
        return ProtectMatches(text, Match(text, snapshot), snapshot, bilingual, resolveContext, namesOnly, chinese, preview);
    }
    public (string Text, Dictionary<string, string> Map) ProtectOutgoing(string text)
    {
        var p = PrepareOutgoingNames(text);
        return (p.Text, p.Map);
    }
    public PreparedTermText PrepareOutgoingNames(string text, bool preview = false)
    {
        var snapshot = Volatile.Read(ref current);
        return ProtectMatches(text, MatchOutgoingNames(text, snapshot), snapshot, false, true, true, false, preview, outgoing: true);
    }
    private static Term[] MatchOutgoingNames(string text, Snapshot snapshot)
    {
        // Protect against the original text: converting 狼女 to ambiguous "Silver" first
        // would lose the certainty supplied by that nickname. Include Chinese canonical names.
        return Match(text, snapshot)
            .Concat(MatchOutgoing(text, snapshot).Select(snapshot.OutgoingCandidate))
            .DistinctBy(t => t.Source, StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Source.Length).ToArray();
    }

    private PreparedTermText ProtectMatches(
        string text,
        Term[] matched,
        Snapshot snapshot,
        bool bilingual,
        bool resolveContext,
        bool namesOnly,
        bool chinese,
        bool collectPreview = false,
        bool outgoing = false,
        IReadOnlyList<HeroCorrection>? corrections = null,
        TermSelection? selection = null)
    {
        bool inputDevices = IsInputDeviceChat(text);
        bool controllerAlias(Term term) => ControllerAlias(term, inputDevices);
        var map = new Dictionary<string, string>();
        var preview = new List<TermMatchPreview>();
        var spans = new List<(int Start, int Length, Term Term)>();
        var identifiers = outgoing ? DraftIdentifiers.Matches(text) : null;
        bool IsIdentifier(Match match) => identifiers != null &&
            identifiers.Any(m => match.Index < m.Index + m.Length && m.Index < match.Index + match.Length);
        // Mirror the draft's personal-override priority while preserving the
        // existing longest-first order among candidates of the same priority.
        var ordered = outgoing ? matched.OrderByDescending(t => IsPersonal(snapshot, t)).AsEnumerable() : matched;
        foreach (var t in ordered)
        {
            if (controllerAlias(t)) continue;
            foreach (Match match in snapshot.Matcher(t.Source).Matches(text))
            {
                if (IsIdentifier(match)) continue;
                var itemAlias = outgoing && snapshot.ItemAliases.Contains(t.Source);
                if (itemAlias && !ItemCallout(snapshot, text, match.Index, match.Length)) continue;
                var hintOnly = namesOnly && (t.Kind != "name" || outgoing && string.IsNullOrWhiteSpace(t.English));
                var action = spans.Any(s => match.Index < s.Start + s.Length && match.Index + match.Length > s.Start)
                    ? "overlap"
                :
                hintOnly ? "hint" : t.Ambiguous && (!resolveContext || t.Kind != "name" ||
                    !itemAlias && !ResolvesAmbiguity(snapshot, t, text, match.Index, match.Length, outgoing)) ? "ambiguous" : "protected";
                if (collectPreview && preview.Count < 120) preview.Add(new(t.Source, t.Target, Display(t, bilingual, chinese), action, match.Index, match.Length));
                if (action != "protected") continue;
                spans.Add((match.Index, match.Length, t));
            }
        }
        foreach (var correction in corrections ?? [])
        {
            if (correction.ResolvedTerm is not { } term || controllerAlias(term) ||
                spans.Any(span => correction.Start < span.Start + span.Length && span.Start < correction.Start + correction.Length))
                continue;
            spans.Add((correction.Start, correction.Length, term));
            if (collectPreview && preview.Count < 120)
                preview.Add(new(term.Source, term.Target, Display(term, bilingual, chinese), "protected", correction.Start, correction.Length));
        }
        // Decide every occurrence against the original sentence, before replacing neighboring phrases.
        var output = new System.Text.StringBuilder();
        var end = 0;
        var occupiedTokens = TokenMatcher.Matches(text).Select(m => "DLTERM" + m.Groups[1].Value + "X").ToHashSet(StringComparer.Ordinal);
        var tokenIndex = 0;
        foreach (var span in spans.OrderBy(s => s.Start))
        {
            // Keep disabled spans occupied so a shorter alias cannot take over.
            if (selection?.Disabled(span.Term.English) == true) continue;
            output.Append(text, end, span.Start - end);
            string token;
            do { token = "DLTERM" + (tokenIndex++) + "X"; } while (occupiedTokens.Contains(token));
            map[token] = Display(span.Term, bilingual, chinese);
            output.Append(token);
            end = span.Start + span.Length;
        }
        output.Append(text, end, text.Length - end);
        // Resolved names are already in current/requiredNames. Only uncovered phrases
        // and unresolved ambiguities need model hints; never hint a shorter overlapping name.
        var hints = matched.Where(t => !controllerAlias(t) && (!outgoing || !snapshot.ItemAliases.Contains(t.Source)) && selection?.Disabled(t.English) != true && snapshot.Matcher(t.Source).Matches(text).Any(m => !IsIdentifier(m) && !spans.Any(s => m.Index >= s.Start && m.Index + m.Length <= s.Start + s.Length))).ToArray();
        return new(output.ToString(), map, hints, snapshot.Revision, preview.ToArray());
    }
    private static readonly Regex TokenMatcher = new(@"DL\s*TERM\s*(\d+)\s*X", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    public static string Restore(string text, Dictionary<string, string> map)
    {
        if (map.Count == 0) return text;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = TokenMatcher.Replace(text, m =>
        {
            var key = "DLTERM" + m.Groups[1].Value + "X";
            if (!map.TryGetValue(key, out var value)) return m.Value;
            seen.Add(key);
            return value;
        });
        if (seen.Count != map.Count) throw new InvalidDataException("翻译服务损坏了术语占位符");
        return result;
    }
}
