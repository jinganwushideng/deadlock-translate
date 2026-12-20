using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    // A local, read-only view of the same spans protected during typed sends.
    // Never submit an unfinished draft to a translator, history, telemetry or memo.
    internal DraftTermHints DraftHints(string text, bool correct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1024) return new([], 0);
        var snapshot = Volatile.Read(ref current);
        var chat = PrepareHeroChat(text, correct, false, false, true, null, snapshot, preview: true);
        var matches = chat.Prepared.Matches ?? [];
        var names = matches.Where(m => m.Action == "protected").ToArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<DraftTerm>();
        int end = 0;
        foreach (var match in matches.OrderBy(m => m.Start).ThenByDescending(m => m.Length))
        {
            if (match.Start < end) continue;
            var english = match.Display;
            if (match.Action != "protected")
            {
                // A phrase is a glossary hint, not a guaranteed word-for-word output.
                if (match.Action != "hint" || !snapshot.Exact.TryGetValue(match.Source, out var term) ||
                    term.Kind != "phrase" || term.Ambiguous || string.IsNullOrWhiteSpace(term.English) ||
                    names.Any(n => n.Start < match.Start + match.Length && match.Start < n.Start + n.Length))
                    continue;
                english = term.English;
            }
            end = match.Start + match.Length;
            if (string.IsNullOrWhiteSpace(english) || !seen.Add(english)) continue;
            items.Add(new(match.Target, english));
        }
        // A bounded, two-row strip follows the most recent terms in the draft.
        int more = Math.Max(0, items.Count - 4);
        return new(items.Skip(more).ToArray(), more);
    }

    private static readonly Regex DraftIdentifiers = new(
        @"(?:[a-z][a-z0-9+.-]*://|www\.)[^\s，。！？、；]+|[@#][\p{L}\p{N}_]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    public OutgoingTermHint[] DetectOutgoingHints(string text, Settings settings, TermIcons icons, int limit = 6)
    {
        if (!settings.Enabled || !settings.OutgoingEnabled || !settings.OutgoingTermHints ||
            string.IsNullOrWhiteSpace(text) || text.Length > 1024 || limit <= 0)
            return [];
        var snapshot = ForSettings(settings);
        var matches = new List<(int Start, int Length, Term Term, bool Personal)>();
        var identifiers = DraftIdentifiers.Matches(text);
        bool IsIdentifier(int start, int length) => identifiers.Any(m => start < m.Index + m.Length && m.Index < start + length);
        Span<char> initials = stackalloc char[text.Length];
        int initialsUsed = 0;
        foreach (char c in text)
        {
            var key = DraftInitial(c);
            if (initials[..initialsUsed].Contains(key)) continue;
            initials[initialsUsed++] = key;
            foreach (var term in snapshot.DraftCandidates[key])
            {
                if (!text.Contains(term.Source, StringComparison.OrdinalIgnoreCase)) continue;
                var personal = snapshot.Exact.TryGetValue(term.Source, out var exact) &&
                    exact != defaultTerms.GetValueOrDefault(term.Source);
                foreach (var match in snapshot.Matcher(term.Source).EnumerateMatches(text))
                {
                    if (IsIdentifier(match.Index, match.Length)) continue;
                    if (snapshot.ItemAliases.Contains(term.Source))
                    {
                        if (!ItemCallout(snapshot, text, match.Index, match.Length, true)) continue;
                    }
                    else if (term.Ambiguous && (!IsStandalone(term, text, match.Index, match.Length) &&
                        !HasGameContextAt(text, match.Index, match.Length) &&
                        !(term.OutgoingStandalone && HeroNameCorrection.HasLoadoutContext(text.AsSpan(match.Index + match.Length), snapshot.Protection, true))))
                        continue;
                    matches.Add((match.Index, match.Length, term, personal));
                }
            }
        }
        var accepted = new List<(int Start, int Length, Term Term, bool Personal)>();
        foreach (var match in matches.OrderByDescending(m => m.Personal).ThenByDescending(m => m.Length).ThenBy(m => m.Start))
        {
            if (accepted.Any(m => m.Start < match.Start + match.Length && match.Start < m.Start + m.Length)) continue;
            accepted.Add(match);
        }
        foreach (var correction in CorrectHeroNames(text, settings.HeroNameCorrection, null, snapshot, draft: true).Corrections)
        {
            if (correction.ResolvedTerm is not { } term ||
                accepted.Any(m => m.Start < correction.Start + correction.Length && correction.Start < m.Start + m.Length))
                continue;
            accepted.Add((correction.Start, correction.Length, term, term != defaultTerms.GetValueOrDefault(term.Source)));
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hints = new List<OutgoingTermHint>(Math.Min(limit, accepted.Count));
        foreach (var match in accepted.OrderBy(m => m.Start))
        {
            var english = match.Term.English.Trim();
            if (english.Length == 0 || !seen.Add(english)) continue;
            var display = !match.Personal && match.Term.Kind == "name"
                ? snapshot.Canonical.GetValueOrDefault(english, match.Term) : match.Term;
            var chinese = settings.ChineseNameStyle == "legacy" && !string.IsNullOrWhiteSpace(display.LegacyTarget)
                ? display.LegacyTarget : display.Target;
            var icon = match.Term.Kind == "name" ? icons.Lookup(english) : icons.Lookup("");
            hints.Add(new(text.Substring(match.Start, match.Length), chinese, english, icon.Kind, icon.Icon));
            if (hints.Count == limit) break;
        }
        return hints.ToArray();
    }
}
