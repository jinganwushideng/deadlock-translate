using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DeadlockTranslate.Setup;

internal interface IFirstSetupClient : IDisposable
{
    Task<JsonObject> GetConfigAsync(CancellationToken cancellation);
    Task<JsonArray> GetLanguagesAsync(CancellationToken cancellation);
    Task<JsonObject> SaveAsync(JsonObject settings, string revision, CancellationToken cancellation);
    Task<string> TestAsync(string provider, string text, string direction, string revision, CancellationToken cancellation);
    Task OpenTourAsync(CancellationToken cancellation);
}

internal sealed class FirstSetupProfile(JsonObject settings, string revision, bool hasKey)
{
    internal JsonObject Settings { get; } = settings;
    internal string Revision { get; } = revision;
    internal bool HasKey { get; } = hasKey;

    internal static FirstSetupProfile Read(JsonObject profile)
    {
        if (profile["settings"] is not JsonObject settings || Text(profile, "revision") is not { Length: > 0 } revision)
            throw new IOException("后台返回的翻译配置不完整。");
        return new(settings, revision, Flag(profile, "hasLlmKey"));
    }

    internal static string Text(JsonObject? settings, string name, string fallback = "") =>
        settings?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : fallback;

    internal static bool Flag(JsonObject? settings, string name) =>
        settings?[name] is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled;
}

internal sealed record FirstSetupChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

internal sealed class FirstSetupDraft
{
    internal const string DeepSeekUrl = "https://api.deepseek.com";
    internal static readonly string[] DeepSeekModels = ["deepseek-flash", "deepseek-v4-pro"];

    internal sealed class Direction(JsonObject settings, string prefix, string enabledName)
    {
        internal string Prefix { get; } = prefix;
        internal string Label => Prefix == "incoming" ? "接收" : "发送";
        internal bool Enabled { get; set; } = FirstSetupProfile.Flag(settings, enabledName);
        internal string Language { get; set; } = FirstSetupProfile.Text(settings, prefix + "TargetLanguage", prefix == "incoming" ? "zh-Hans" : "en");
        internal string CustomName { get; set; } = FirstSetupProfile.Text(settings, prefix + "CustomLanguage");
        internal string CustomCode { get; set; } = FirstSetupProfile.Text(settings, prefix + "CustomLanguageCode");

        internal void Apply(JsonObject target)
        {
            target[enabledName] = Enabled;
            target[Prefix + "TargetLanguage"] = Language;
            if (Language != "custom") return;
            target[Prefix + "CustomLanguage"] = CustomName.Trim();
            target[Prefix + "CustomLanguageCode"] = CustomCode.Trim();
        }
    }

    internal FirstSetupDraft(FirstSetupProfile profile, JsonArray languages)
    {
        var settings = profile.Settings;
        Incoming = new(settings, "incoming", "enabled");
        Outgoing = new(settings, "outgoing", "outgoingEnabled");
        Languages = languages.OfType<JsonObject>()
            .Select(language => new FirstSetupChoice(FirstSetupProfile.Text(language, "id"), FirstSetupProfile.Text(language, "name")))
            .Where(language => language.Value.Length > 0 && language.Label.Length > 0 && language.Value != "custom")
            .DistinctBy(language => language.Value).ToArray();
        if (Languages.Length == 0) throw new IOException("后台没有返回可选语言。");
        Hotkey = HotkeyChord.TryParse(FirstSetupProfile.Text(settings, "outgoingHotkey"), out var hotkey)
            ? hotkey!.Canonical : HotkeyChord.Default;
        Format = FirstSetupProfile.Text(settings, "outgoingDisplayMode") == "bilingual" ? "bilingual" : "translation";
        Quality = FirstSetupProfile.Text(settings, "mode") == "quality" ||
            FirstSetupProfile.Text(settings, "outgoingMode") == "quality";
        var address = FirstSetupProfile.Text(settings, "llmBaseUrl");
        var model = FirstSetupProfile.Text(settings, "model");
        CustomApi = FirstSetupProfile.Text(settings, "llmPreset") == "custom" ||
            (address.Length > 0 && !SameEndpoint(address, DeepSeekUrl));
        CustomAddress = CustomApi ? address : FirstSetupProfile.Text(settings, "llmCustomBaseUrl");
        CustomModel = CustomApi ? model : FirstSetupProfile.Text(settings, "llmCustomModel");
        DeepSeekModel = DeepSeekModels.Contains(model) ? model : DeepSeekModels[0];
    }

    internal Direction Incoming { get; }
    internal Direction Outgoing { get; }
    internal FirstSetupChoice[] Languages { get; }
    internal string Hotkey { get; set; }
    internal string Format { get; set; }
    internal bool Quality { get; private set; }
    internal bool CustomApi { get; private set; }
    internal string CustomAddress { get; private set; }
    internal string CustomModel { get; set; }
    internal string DeepSeekModel { get; set; }
    internal string Key { get; set; } = "";
    internal string Address => CustomApi ? CustomAddress.Trim() : DeepSeekUrl;
    internal string Model => (CustomApi ? CustomModel : DeepSeekModel).Trim();
    internal string FormatLabel => Format == "bilingual" ? "译文附原文" : "只发译文";
    internal string ServiceLabel => Quality ? $"{(CustomApi ? "自定义 API" : "DeepSeek 官方")}  ·  {Model}" : "免费翻译  ·  Bing";

    internal void SelectQuality(bool useQuality)
    {
        if (Quality != useQuality) Key = "";
        Quality = useQuality;
    }

    internal void SelectApi(bool useCustom)
    {
        if (CustomApi != useCustom) Key = "";
        CustomApi = useCustom;
    }

    internal void ChangeAddress(string address)
    {
        if (!string.Equals(CustomAddress.Trim(), address.Trim(), StringComparison.Ordinal)) Key = "";
        CustomAddress = address;
    }

    internal string DescribeLanguage(Direction direction)
    {
        return direction.Language == "custom" ? direction.CustomName.Trim() :
            Languages.FirstOrDefault(language => language.Value == direction.Language)?.Label ?? "请选择语言";
    }

    internal string? LanguageProblem(bool requireFreeCode = false)
    {
        foreach (var direction in new[] { Incoming, Outgoing })
        {
            if (direction.Language != "custom")
            {
                if (Languages.All(language => language.Value != direction.Language))
                    return $"请选择{direction.Label}翻译的目标语言。";
                continue;
            }
            var name = direction.CustomName.Trim();
            var code = direction.CustomCode.Trim();
            if (name.Length is 0 or > 80 || name.Any(char.IsControl))
                return $"请填写有效的{direction.Label}自定义语言名称。";
            if (code.Length > 32 || code.Length > 0 && !Regex.IsMatch(code, @"\A[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z",
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                return $"请填写有效的{direction.Label}语言代码，例如 nl 或 zh-Hant。";
            if (requireFreeCode && direction.Enabled && code.Length == 0)
                return $"免费翻译需要{direction.Label}语言代码。请返回语言页填写，或选择大模型 API。";
        }
        return null;
    }

    internal string? ShortcutProblem(FirstSetupProfile profile)
    {
        if (!HotkeyChord.TryParse(Hotkey, out var chord))
            return "请加上 Ctrl、Alt 或 Shift，或单独选择 F1–F12。Alt＋F4 会关闭窗口。";
        var settings = profile.Settings;
        var otherBindings = new[] { "voiceInputTeamKey", "voiceInputAllKey", "voiceInputTranslateKey", "voiceInputChannelKey" }
            .Select(name => FirstSetupProfile.Text(settings, name));
        if (!BuildInfo.IsLite)
        {
            var shortcuts = new[] { "quickMessages", "outgoingLanguageBindings" }
                .SelectMany(name => settings[name] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Where(item => FirstSetupProfile.Flag(item, "enabled"))
                .Select(item => FirstSetupProfile.Text(item, "hotkey"));
            otherBindings = otherBindings.Concat(shortcuts);
        }
        foreach (var other in otherBindings)
        {
            if (HotkeyChord.TryParse(other, out var existing) && existing!.VirtualKey == chord!.VirtualKey &&
                Enumerable.Range(0, 64).Any(mask => chord.Matches((KeyModifiers)mask) && existing.Matches((KeyModifiers)mask)))
                return "与已配置的快捷短语、语言切换或语音快捷键冲突。请选择另一组按键。";
        }
        return null;
    }

    internal bool CanReuseKey(FirstSetupProfile profile) =>
        profile.HasKey && SameEndpoint(Address, FirstSetupProfile.Text(profile.Settings, "llmBaseUrl"));

    internal string? ProviderProblem(FirstSetupProfile profile)
    {
        if (!Quality) return LanguageProblem(requireFreeCode: true);
        if (!TryAddress(Address, out _)) return "请填写有效的 HTTPS API 地址。本机服务可以使用 HTTP。";
        if (Model.Length is 0 or > 150 || Model.Any(char.IsControl)) return "请填写有效的模型 ID，最长 150 个字符。";
        if (Key.Trim().Length == 0 && !CanReuseKey(profile)) return "请填写这个 API 地址对应的 Key。";
        return null;
    }

    internal JsonObject MakeSettings(FirstSetupProfile profile)
    {
        var settings = (JsonObject)profile.Settings.DeepClone();
        settings.Remove("llmKey");
        settings.Remove("azureKey");
        Incoming.Apply(settings);
        Outgoing.Apply(settings);
        settings["outgoingHotkey"] = HotkeyChord.Parse(Hotkey).Canonical;
        if (Format != FirstSetupProfile.Text(profile.Settings, "outgoingDisplayMode")) settings["outgoingSeparateBilingual"] = false;
        settings["outgoingDisplayMode"] = Format;
        var mode = Quality ? "quality" : "fast";
        settings["mode"] = mode;
        settings["outgoingMode"] = mode;
        if (!Quality)
        {
            settings["fastProvider"] = "bing";
            return settings;
        }
        settings["llmPreset"] = CustomApi ? "custom" : "deepseek";
        settings["llmBaseUrl"] = Address;
        settings["model"] = Model;
        settings["incomingModel"] = "";
        settings["outgoingModel"] = "";
        if (CustomApi)
        {
            settings["llmCustomBaseUrl"] = Address;
            settings["llmCustomModel"] = Model;
        }
        if (Key.Trim() is { Length: > 0 } key) settings["llmKey"] = key;
        return settings;
    }

    internal static bool SameEndpoint(string first, string second)
    {
        if (!TryAddress(first, out var left) || !TryAddress(second, out var right)) return false;
        if (left.GetLeftPart(UriPartial.Authority) != right.GetLeftPart(UriPartial.Authority)) return false;
        static string BasePath(Uri url)
        {
            var path = url.AbsolutePath.TrimEnd('/');
            return path.EndsWith("/chat/completions", StringComparison.Ordinal) ? path[..^"/chat/completions".Length] : path;
        }
        var leftPath = BasePath(left);
        var rightPath = BasePath(right);
        return leftPath == rightPath || left.GetLeftPart(UriPartial.Authority) == DeepSeekUrl &&
            leftPath is "" or "/v1" && rightPath is "" or "/v1";
    }

    private static bool TryAddress(string address, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out uri) && address.Length <= 2048 &&
            !address.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character == '\\') &&
            (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    }
}
