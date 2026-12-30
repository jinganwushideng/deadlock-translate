using System.Text;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

// Validate the normalized translation, before memoization and before assembling
// bilingual output. A preserved mention is data, never proof of a translation.
internal static class ChatOutput
{
    static readonly Regex Mentions = new(@"[@＠][\p{L}\p{M}\p{N}_-]{1,64}(?![\p{L}\p{M}\p{N}_-])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    internal static bool EnglishTarget(TranslationLanguage language)
    {
        if (!string.IsNullOrWhiteSpace(language.ServiceCode))
            return language.ServiceCode.Split('-')[0].Equals("en", StringComparison.OrdinalIgnoreCase);
        if (language.Id != "custom") return false;
        var name = TranslationLanguages.CustomNameKey(language);
        return name is "英语" or "英語" or "英文" or "english" or "englishus" or "englishuk" or "englishgb"
            or "americanenglish" or "britishenglish" or "en" or "enus" or "engb" or "enuk";
    }

    internal static bool LooksEnglish(string source, string answer)
    {
        var line = OutgoingService.CleanMessage(answer);
        if (line.Length == 0 || line[0] is '/' or '!' or '／' or '！' || line.Contains("<think>", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("http://", StringComparison.OrdinalIgnoreCase) || line.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("\u0060\u0060\u0060", StringComparison.Ordinal)) return false;

        if (line.Contains('@') || line.Contains('＠'))
        {
            var allowed = Mentions.Matches(source).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
            line = Mentions.Replace(line, m => allowed.Contains(m.Value) ? " " : m.Value).Trim();
        }
        bool latin = false;
        foreach (var c in line.EnumerateRunes())
        {
            if (!Rune.IsLetter(c)) continue;
            if (c.Value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 0x00C0 and <= 0x024F or >= 0x1E00 and <= 0x1EFF) latin = true;
            else return false;
        }
        // Numeric pings are only safe if they were already present as such.
        return latin || (line.Any(char.IsAsciiDigit) && line == OutgoingService.CleanMessage(source));
    }

    internal static bool LooksTarget(string source, string answer, TranslationLanguage target)
    {
        if (EnglishTarget(target)) return LooksEnglish(source, answer);
        var line = OutgoingService.CleanMessage(answer);
        if (line.Length == 0 || line[0] is '/' or '!' or '／' or '！' || line.Contains("<think>", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("http://", StringComparison.OrdinalIgnoreCase) || line.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("```", StringComparison.Ordinal)) return false;
        if (line.Equals(OutgoingService.CleanMessage(source), StringComparison.Ordinal)) return line.Any(char.IsLetterOrDigit);
        return line.Any(char.IsLetterOrDigit);
    }
}
