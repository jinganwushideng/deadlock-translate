using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    private sealed class Snapshot
    {
        public readonly Term[] AllItems;
        public readonly int EditRevision;
        public readonly HashSet<string> Disabled;
        public readonly ILookup<char, int> IncomingIndex, OutgoingIndex;
        public readonly Term[] Items;
        public readonly int Revision;
        public readonly string Fingerprint;
        public readonly Dictionary<string, Term> Exact;
        public readonly OutgoingTerm[] Outgoing;
        public readonly Dictionary<string, Term> Canonical;
        public readonly ILookup<char, Term> DraftCandidates;
        public readonly HashSet<string> ItemAliases, HeroCallouts;
        public readonly ILookup<char, string> CalloutStarts, CalloutEnds;
        public readonly ILookup<char, string> ItemStarts, ItemEnds, HeroStarts;
        public readonly Lazy<HeroNameCorrection.ProtectionIndex> Protection;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> patterns = new(StringComparer.OrdinalIgnoreCase);
        public Snapshot(Term[] items, int revision = 0, int editRevision = 0, HashSet<string>? disabled = null)
        {
            Revision = revision;
            EditRevision = editRevision;
            AllItems = items;
            Disabled = disabled ?? new(StringComparer.OrdinalIgnoreCase);
            Items = items.Where(t => !Disabled.Contains(t.Source.Trim())).ToArray();
            Exact = Items.ToDictionary(t => t.Source, StringComparer.OrdinalIgnoreCase);
            IncomingIndex = Enumerable.Range(0, Items.Length).ToLookup(i => DraftInitial(Items[i].Source[0]));
            Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Items)));
            Outgoing = Items.Where(t => t.Kind == "name" && t.English.Length > 0)
                .SelectMany(t => new[] { new OutgoingTerm(t.Target, t.English, t.Ambiguous), new OutgoingTerm(t.Source, t.English, t.Ambiguous) })
                .Where(t => t.Chinese.Any(IsHan) && !Disabled.Contains(t.Chinese.Trim())).GroupBy(t => t.Chinese, StringComparer.Ordinal)
                // A risky shorthand must not make the full Chinese item or hero name ambiguous.
                // A direct Chinese glossary entry (including a personal alias) takes precedence.
                .Select(g =>
            {
                var first = g.First();
                if (Exact.TryGetValue(g.Key, out var explicitName) && explicitName.Kind == "name" && explicitName.English.Length > 0)
                    return new OutgoingTerm(g.Key, explicitName.English, explicitName.Ambiguous);
                var ambiguous = Exact.TryGetValue(first.English, out var canonical) && canonical.Target == g.Key
                    ? canonical.Ambiguous : g.Any(t => t.Ambiguous);
                return new OutgoingTerm(g.Key, first.English, ambiguous);
            })
                .OrderByDescending(t => t.Chinese.Length).ToArray();
            OutgoingIndex = Enumerable.Range(0, Outgoing.Length).ToLookup(i => DraftInitial(Outgoing[i].Chinese[0]));
            Canonical = Items.Where(t => t.Kind == "name" && t.English.Length > 0)
                .GroupBy(t => t.English, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.FirstOrDefault(t => t.Source.Equals(g.Key, StringComparison.OrdinalIgnoreCase)) ?? g.First(),
                StringComparer.OrdinalIgnoreCase);
            ItemAliases = Items.Where(t => t.OutgoingStandalone && t.Kind == "name" && HeroNameCorrection.LocalizedName(t.English) == null)
                .Select(t => t.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A full name, a shorthand and its English spelling can all be the other
            // end of a counterplay relation. Never use a hero as an equipment anchor.
            var gear = Items.Where(t => ItemAliases.Contains(t.Source)).Select(t => t.English).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = Outgoing.Where(t => gear.Contains(t.English) && (!t.Ambiguous || ItemAliases.Contains(t.Chinese)))
                .Select(t => t.Chinese).Concat(ItemAliases).Concat(gear.Where(s => !Disabled.Contains(s)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            ItemStarts = names.ToLookup(s => DraftInitial(s[0]));
            ItemEnds = names.ToLookup(s => DraftInitial(s[^1]));
            HeroStarts = Outgoing.Where(t => t.Chinese.Length >= 2 && !t.Ambiguous && HeroNameCorrection.IsCanonical(t.English))
                .ToLookup(t => DraftInitial(t.Chinese[0]), t => t.Chinese);
            var candidates = Items.Where(t => t.English.Length > 0)
                .Concat(Outgoing.Where(t => !Exact.ContainsKey(t.Chinese)).Select(OutgoingCandidate)).ToArray();
            DraftCandidates = candidates.ToLookup(t => DraftInitial(t.Source[0]));
            // A complete hero name addresses a teammate even if the word also
            // has an everyday meaning. Do not transfer that privilege to 7/gt.
            HeroCallouts = candidates.Where(t => t.Kind == "name" &&
                    HeroNameCorrection.LocalizedName(t.English) is { } zh &&
                    (!t.Ambiguous || t.OutgoingStandalone || t.Source == zh ||
                        t.Source.Equals(t.English, StringComparison.OrdinalIgnoreCase)))
                .Select(t => t.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CalloutStarts = HeroCallouts.ToLookup(s => DraftInitial(s[0]));
            CalloutEnds = HeroCallouts.ToLookup(s => DraftInitial(s[^1]));
            // Even a muted nickname must be shielded from fuzzy hero correction.
            Protection = new(() => new HeroNameCorrection.ProtectionIndex(AllItems));
        }
        public Term OutgoingCandidate(OutgoingTerm name) =>
            Exact.TryGetValue(name.Chinese, out var direct) && direct.Kind == "name" && direct.English == name.English
                ? direct : new Term(name.Chinese, name.Chinese, name.English, "name", name.Ambiguous);
        // The keys come from the snapshot's validated entries and the fixed hero catalog.
        // Avoid the process-wide 15-regex cache thrashing on messages with many names.
        public Regex Matcher(string source) => patterns.GetOrAdd(source, s => new Regex(Pattern(s), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)));
    }

    private static char DraftInitial(char c) => char.IsHighSurrogate(c) ? '\uD800' : char.ToUpperInvariant(c);
}
