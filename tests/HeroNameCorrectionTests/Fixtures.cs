using System.Text.Json;

namespace DeadlockTranslate;

// Only the profile I/O and settings used by the linked glossary are needed here.
public sealed class ConfigStore
{
    public Settings Current { get; } = new();
    public event Action? Changed { add {} remove {} }
    internal static string[] NormalizeDisabledSources(string[] sources) => sources;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void WriteAtomic(string path, byte[] data)
    {
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }
}

public sealed record Settings
{
    public string[] DisabledTermSources { get; init; } = [];
    public bool Enabled { get; init; } = true;
    public bool OutgoingEnabled { get; init; } = true;
    public bool OutgoingTermHints { get; init; } = true;
    public string ChineseNameStyle { get; init; } = "current";
    public bool HeroNameCorrection { get; init; } = true;
    public bool IncomingSkipChinese { get; init; }
    public string IncomingTargetLanguage { get; init; } = "zh-Hans";
    public string IncomingCustomLanguage { get; init; } = "";
    public string IncomingCustomLanguageCode { get; init; } = "";
    public string OutgoingTargetLanguage { get; init; } = "en";
    public string OutgoingCustomLanguage { get; init; } = "";
    public string OutgoingCustomLanguageCode { get; init; } = "";
}
