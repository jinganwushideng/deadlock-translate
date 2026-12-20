using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Terms
{
    // In target-language output particles can touch English names (Vindictaに,
    // Counterspell로). Keep the original token rules for input and other languages.
    private static string QualityPattern(string value, string? targetCode)
    {
        var additional = targetCode?.Split('-')[0].ToLowerInvariant() switch
        {
            "ja" => @"\u3041-\u3096\u30A1-\u30FA",
            "ko" => @"\uAC00-\uD7A3",
            _ => ""
        };
        if (additional.Length == 0) return Pattern(value);
        return WordPattern(value, @"[\p{L}\p{N}_-[" + HanRanges + additional + "]]");
    }
    public static string NormalizeQualityNames(string text, Dictionary<string, string> map, string? targetCode = null)
    {
        var index = 0;
        foreach (var value in map.Values.Distinct())
        {
            var split = value.IndexOf('（');
            var chinese = split >= 0 ? value[..split] : value;
            var english = split >= 0 ? value[(split + 1)..].TrimEnd('）') : "";
            var marker = "DLTKEEPNAME" + (index++) + "X";
            if (split < 0 && !value.Any(IsHan))
            {
                // International names are whole tokens; normalize harmless casing without
                // accepting an unrelated longer word as proof that a required name survived.
                var required = QualityPattern(value, targetCode);
                if (!Regex.IsMatch(text, required, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                    throw new InvalidDataException("大模型翻译未保留明确的游戏专名");
                text = Regex.Replace(text, required, _ => marker, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            }
            else if (text.Contains(value, StringComparison.Ordinal)) { text = text.Replace(value, marker, StringComparison.Ordinal); }
            else if (text.Contains(chinese, StringComparison.Ordinal)) { text = text.Replace(chinese, marker, StringComparison.Ordinal); }
            else if (english.Length > 0 && Regex.IsMatch(text, @"(?<![（(])" + Pattern(english), RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)))
            {
                text = Regex.Replace(text, @"(?<![（(])" + Pattern(english), _ => marker, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));
            }
            else throw new InvalidDataException("大模型翻译未保留明确的游戏专名");
            text = text.Replace(marker, value, StringComparison.Ordinal);
        }
        return text;
    }
    public string NormalizeOutgoingQualityNames(string text, Dictionary<string, string> map, string? targetCode = null)
    {
        // Resolve only required, known names. Formatting and unambiguous glossary
        // aliases can be repaired locally; absent names/pronouns are never invented.
        text = TokenMatcher.Replace(text, m => map.GetValueOrDefault("DLTERM" + m.Groups[1].Value + "X", m.Value));
        var snapshot = Volatile.Read(ref current);
        foreach (var name in map.Values.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length))
        {
            var canonicalPattern = QualityPattern(name, targetCode);
            if (Regex.IsMatch(text, canonicalPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))) continue;
            var flexible = canonicalPattern.Replace(@"\ ", @"[\s\p{Pd}_]+", StringComparison.Ordinal);
            text = Regex.Replace(text, flexible, _ => name, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            if (Regex.IsMatch(text, canonicalPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))) continue;
            var aliases = snapshot.Items.Where(t => t.Kind == "name" && !t.Ambiguous && t.English.Equals(name, StringComparison.OrdinalIgnoreCase))
                .SelectMany(t => new[] { t.Source, t.Target, t.LegacyTarget }).Where(a => a.Length >= 2 && !a.Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(a => a.Length);
            foreach (var alias in aliases) text = Regex.Replace(text, QualityPattern(alias, targetCode), _ => name, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        }
        return NormalizeQualityNames(text, map, targetCode);
    }
}
