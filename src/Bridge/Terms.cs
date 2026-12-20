using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlockTranslate;

public record Term(
    string Source,
    string Target,
    string English,
    string Kind = "name",
    bool Ambiguous = false,
    string LegacyTarget = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OutgoingStandalone = false);
public record OutgoingTerm(string Chinese, string English, bool Ambiguous);
public record TermMatchPreview(string Source, string Target, string Display, string Action, int Start, int Length);
public record TermPreviewInput(string Text, string Direction = "incoming", string Provider = "quality", bool Bilingual = true, string NameStyle = "current", bool? HeroNameCorrection = null);
public record PreparedTermText(string Text, Dictionary<string, string> Map, Term[] Hints, int Revision = 0, TermMatchPreview[]? Matches = null);
// All reverses the meaning of Names, so a user can restore one term after disabling all.
public sealed record TermSelection(bool All, string[] Names)
{
    public bool Disabled(string english) => All != (Names is { Length: <= 32 } &&
        Names.Contains(english.Trim(), StringComparer.OrdinalIgnoreCase));
}
public sealed record PreparedHeroChat(HeroCorrectionResult Input, PreparedTermText Prepared);
public sealed record OutgoingTermHint(string Matched, string Zh, string En, string Kind, string Icon);
public sealed record DraftTerm(string Zh, string En);
public sealed record DraftTermHints(DraftTerm[] Items, int More);

public sealed partial class Terms
{
    private readonly string userPath;
    private readonly IReadOnlyDictionary<string, Term> defaultTerms;
    private readonly IReadOnlyDictionary<string, string> defaultSpokenNames;
    internal IReadOnlyDictionary<string, string> StockNameTranslations() => defaultSpokenNames;

    private Snapshot current;
    private readonly object gate = new();
    private readonly string revisionScope = Guid.NewGuid().ToString("N");
    private string Tag(Snapshot state) => $"\"{revisionScope}-{state.EditRevision}\"";
    public (Term[] Items, string Tag) ReadVersioned()
    {
        var state = Volatile.Read(ref current);
        return (state.AllItems.ToArray(), Tag(state));
    }
    public int Revision => Volatile.Read(ref current).Revision;
    internal string Fingerprint => Volatile.Read(ref current).Fingerprint;

    public Terms(string dataDirectory, string defaultsFile, ConfigStore? config = null)
    {
        userPath = Path.Combine(dataDirectory, "terms.json");
        var defaults = File.Exists(defaultsFile) ? JsonSerializer.Deserialize<Term[]>(File.ReadAllText(defaultsFile), ConfigStore.Json) ?? [] : [];
        defaultTerms = defaults.ToDictionary(t => t.Source, StringComparer.OrdinalIgnoreCase);
        defaultSpokenNames = defaults.Where(term => term.Kind == "name" && term.English == term.Source &&
            term.English.Length is > 1 and <= 60 && term.Target.Any(IsHan))
            .GroupBy(term => term.English, StringComparer.OrdinalIgnoreCase)
            .Take(350).ToDictionary(group => group.Key, group => group.First().Target, StringComparer.OrdinalIgnoreCase);
        var items = File.Exists(userPath) ? JsonSerializer.Deserialize<Term[]>(File.ReadAllText(userPath), ConfigStore.Json) ?? [] : defaults;
        Validate(items);
        current = new(items, disabled: config?.Current.DisabledTermSources.ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (config != null)
            config.Changed += () =>
        {
            lock (gate)
            {
                var sources = config.Current.DisabledTermSources;
                if (current.Disabled.SetEquals(sources)) return;
                Volatile.Write(ref current, WithDisabled(current, sources));
            }
        };
    }
    private static Snapshot WithDisabled(Snapshot state, string[] sources) =>
        new(state.AllItems, state.Revision + 1, state.EditRevision,
        ConfigStore.NormalizeDisabledSources(sources).ToHashSet(StringComparer.OrdinalIgnoreCase));
    private Snapshot ForSettings(Settings settings)
    {
        var state = Volatile.Read(ref current);
        var sources = settings.DisabledTermSources;
        return state.Disabled.SetEquals(sources) ? state : WithDisabled(state, sources);
    }
    internal int Count => Volatile.Read(ref current).AllItems.Length;
    public Term[] All => Volatile.Read(ref current).AllItems.ToArray();
    public void Save(Term[] terms) => TrySave(terms, null, out _);
    public bool TrySave(Term[] terms, string? expectedTag, out string tag)
    {
        var copy = terms.ToArray();
        lock (gate)
        {
            tag = Tag(current);
            if (expectedTag != null && expectedTag != tag) return false;
            Validate(copy);
            var next = new Snapshot(copy, current.Revision + 1, current.EditRevision + 1, current.Disabled);
            // Publish the updated protection index together with the edited terms.
            if (current.Protection.IsValueCreated) _ = next.Protection.Value;
            ConfigStore.WriteAtomic(userPath, JsonSerializer.SerializeToUtf8Bytes(copy, ConfigStore.Json));
            Volatile.Write(ref current, next);
            tag = Tag(next);
            return true;
        }
    }
    public static void Validate(Term[] terms)
    {
        if (terms.Length > 5000) throw new ArgumentException("词库最多 5000 条");
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < terms.Length; i++)
        {
            var t = terms[i];
            if (t == null || string.IsNullOrWhiteSpace(t.Source) || t.Source.Length > 100) throw new ArgumentException($"第 {i + 1} 条原词必填，最多 100 字");
            if (string.IsNullOrWhiteSpace(t.Target) || t.Target.Length > 150) throw new ArgumentException($"第 {i + 1} 条当前中文必填，最多 150 字");
            if (t.English == null || t.English.Length > 100 || t.LegacyTarget == null || t.LegacyTarget.Length > 150 || t.Kind is not ("name" or "phrase"))
                throw new ArgumentException($"第 {i + 1} 条英文全称、旧译名或类型无效");
            if (!sources.Add(t.Source)) throw new ArgumentException($"第 {i + 1} 条原词重复，请编辑已有词条");
        }
    }
}
