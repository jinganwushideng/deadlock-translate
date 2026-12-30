using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    public object Preview(TermPreviewInput input, Settings settings)
    {
        if (input.Text == null || input.Text.Length is < 1 or > 1024 || input.Direction is not ("incoming" or "outgoing") || input.Provider is not ("fast" or "quality") || input.NameStyle is not ("current" or "legacy"))
            throw new ArgumentException("请输入最多 1024 字的测试文本并选择有效方向、引擎与译名");
        var outgoing = input.Direction == "outgoing";
        var language = outgoing ? TranslationLanguages.Outgoing(settings) : TranslationLanguages.Incoming(settings);
        var chinese = !outgoing && language.ChineseGlossary;
        var snapshot = ForSettings(settings);
        var (correction, prepared) = PrepareHeroChat(input.Text, input.HeroNameCorrection ?? settings.HeroNameCorrection, chinese, input.Bilingual,
            input.Provider == "quality", null, snapshot, preview: true);
        var exact = outgoing ? null : Exact(input.Text, input.Bilingual, chinese, snapshot, heroCallout: true);
        string Render(string value) => RenderChineseStyle(value, correction.Text, chinese && input.NameStyle == "legacy", snapshot);
        return new
        {
            revision = prepared.Revision,
            localOnly = true,
            exact = exact == null ? null : Render(exact),
            correctedText = correction.Text,
            corrections = correction.Corrections,
            prepared = Render(Restore(prepared.Text, prepared.Map)),
            matches = prepared.Matches?.Select(m => m with { Display = Render(m.Display) }),
            note = "预览在本机完成，使用已保存的词库。支持检查单独输入的英文英雄名拼写和明确报点中的中文错字。"
        };
    }

    public string Display(Term t, bool bilingual, bool chinese = true) => chinese
        ? t.Target + (bilingual && t.Kind == "name" && t.English.Length > 0 ? "（" + t.English + "）" : "")
        : t.English.Length > 0 ? t.English : t.Source;
    public string RenderChineseStyle(string translated, string source, bool legacy)
    {
        return RenderChineseStyle(translated, source, legacy, Volatile.Read(ref current));
    }
    private static string RenderChineseStyle(string translated, string source, bool legacy, Snapshot snapshot)
    {
        if (!legacy) return translated;
        // Only names relevant to this message can change. A global text rewrite could
        // turn an unrelated sentence about a mech toy into a reference to the Walker.
        // Canonical names are still validated internally before choosing a display style.
        var matched = Match(source, snapshot);
        var pairs = snapshot.Items.Where(t => (t.Kind == "name" || t.LegacyTarget.Length > 0)
            && matched.Any(m => m.English.Length > 0 && m.English == t.English || m.Target.Contains(t.Target, StringComparison.Ordinal)))
            .GroupBy(t => t.Target, StringComparer.Ordinal).Select(g => g.OrderByDescending(t => matched.Any(m => m.Source == t.Source)).ThenByDescending(t => t.Source == t.English).First())
            .OrderByDescending(t => t.Target.Length).ToArray();
        if (!pairs.Any(t => t.LegacyTarget.Length > 0 && t.LegacyTarget != t.Target)) return translated;
        // Include unchanged/blank names as longer identity matches, so a shorter
        // overlapping name cannot override an explicit "keep current" preference.
        var map = pairs.ToDictionary(t => t.Target, t => t.LegacyTarget.Length > 0 ? t.LegacyTarget : t.Target, StringComparer.Ordinal);
        return Regex.Replace(translated, string.Join("|", pairs.Select(t => Pattern(t.Target))), m => map[m.Value], RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }
}
