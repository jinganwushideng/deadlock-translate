namespace DeadlockTranslate;

public sealed partial class Terms
{
    internal void WarmHeroIndex() => _ = Volatile.Read(ref current).Protection.Value;
    public static bool IsCanonicalHeroName(string? name) => HeroNameCorrection.IsCanonical(name);
    public static bool IsCanonicalHeroRoster(IReadOnlyCollection<string>? roster) => HeroNameCorrection.IsCanonicalRoster(roster);
    public HeroCorrectionResult CorrectHeroNames(string text, bool enabled = true, IReadOnlyCollection<string>? roster = null) =>
        CorrectHeroNames(text, enabled, roster, Volatile.Read(ref current));
    private HeroCorrectionResult CorrectHeroNames(string text, bool enabled, IReadOnlyCollection<string>? roster, Snapshot snapshot, bool draft = false) =>
        enabled && FindExact(text, snapshot) == null
        ? HeroNameCorrection.Correct(text, snapshot.Revision, defaultTerms, snapshot.Exact, snapshot.Protection, snapshot.Matcher, roster, draft)
        : new(text, [], snapshot.Revision);
    // The synchronous receive probe runs inside the game exchange lock. Ordinary chat
    // should not pay for full glossary preparation until a translation worker needs it.
    internal PreparedHeroChat? TryPrepareCorrectedChat(string text, bool chinese, bool bilingual, bool namesOnly,
        IReadOnlyCollection<string>? roster = null)
    {
        var snapshot = Volatile.Read(ref current);
        var correction = CorrectHeroNames(text, true, roster, snapshot);
        return correction.Corrections.Length == 0 ? null : PrepareCorrected(text, correction, chinese, bilingual, namesOnly, snapshot);
    }
    internal PreparedHeroChat PrepareHeroChat(
        string text, bool enabled, bool chinese, bool bilingual, bool namesOnly, IReadOnlyCollection<string>? roster = null) =>
        PrepareHeroChat(text, enabled, chinese, bilingual, namesOnly, roster, Volatile.Read(ref current));
    private PreparedHeroChat PrepareHeroChat(
        string text, bool enabled, bool chinese, bool bilingual, bool namesOnly, IReadOnlyCollection<string>? roster, Snapshot snapshot, bool preview = false)
    {
        return PrepareCorrected(text, CorrectHeroNames(text, enabled, roster, snapshot), chinese, bilingual, namesOnly, snapshot, preview);
    }
    private PreparedHeroChat PrepareCorrected(string text, HeroCorrectionResult correction, bool chinese,
        bool bilingual, bool namesOnly, Snapshot snapshot, bool preview = false)
    {
        var matched = chinese ? Match(text, snapshot) : MatchOutgoingNames(text, snapshot);
        var prepared = ProtectMatches(text, matched, snapshot, bilingual, true, !chinese || namesOnly, chinese, preview,
            outgoing: !chinese, corrections: correction.Corrections);
        return new(correction, prepared);
    }
    internal PreparedHeroChat PrepareSelected(string text, bool correct, PreparedHeroChat? packetChat, TermSelection selection)
    {
        var snapshot = Volatile.Read(ref current);
        var correction = correct && packetChat?.Prepared.Revision == snapshot.Revision
            ? packetChat.Input : CorrectHeroNames(text, correct, null, snapshot);
        var prepared = ProtectMatches(text, MatchOutgoingNames(text, snapshot), snapshot, false, true, true, false,
            outgoing: true, corrections: correction.Corrections, selection: selection);
        return new(new(text, correction.Corrections.Where(c => !selection.Disabled(c.English)).ToArray(), snapshot.Revision), prepared);
    }
}
