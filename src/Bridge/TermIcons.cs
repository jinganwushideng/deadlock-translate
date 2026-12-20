using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed class TermIcons {
    public sealed record Entry(string Icon, string Kind);
    private sealed record FileData(Dictionary<string, Entry>? Entries);
    private static readonly Entry Fallback = new("", "term");
    private static readonly Regex ImagePath = new(
        @"\A(file://\{images\}/|s2r://panorama/images/)(?:[a-z0-9_-]+/)*[a-z0-9_-]+\.(?:png|psd|svg|vsvg|vtex)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));
    private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);

    public TermIcons(string filePath) {
        try {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length > 2_000_000) return;
            using var stream = info.OpenRead();
            var parsed = JsonSerializer.Deserialize<FileData>(stream, ConfigStore.Json);
            if (parsed?.Entries is null) return;
            foreach (var (name, entry) in parsed.Entries) {
                if (string.IsNullOrWhiteSpace(name) || entry?.Icon is not { Length: > 0 and <= 256 } icon ||
                    !ImagePath.IsMatch(icon) || entry.Kind is not ("hero" or "item" or "ability" or "term")) continue;
                entries.TryAdd(name.Trim(), entry);
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
        }
    }

    public Entry Lookup(string english) => entries.GetValueOrDefault(english, Fallback);
}
