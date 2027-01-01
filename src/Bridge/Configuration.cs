using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeadlockTranslate;

public record Settings {
    // Preserve the original per-feature choices while this profile is active.
    public bool ModelOnly { get; init; }
    public bool QuickNoThinking { get; init; } = true;
    public bool CodexEnabled { get; init; }
    public string CodexModel { get; init; } = "";
    public string CodexHotkey { get; init; } = HotkeyChord.Default;
    public bool CodexFallbackLlm { get; init; }
    public string Mode { get; init; } = "hybrid";
    public string FastProvider { get; init; } = "bing";
    // Opt-in for text chat only. Builds and voice retain the original provider.
    public bool MyMemoryChat { get; init; }
    internal string ChatProvider => MyMemoryChat && !ModelOnly && FastProvider == "bing" ? "mymemory" : FastProvider;
    public bool BuildTextAutoEnabled { get; init; }
    public string BuildTextMode { get; init; } = "fast";
    public string BuildTextTargetLanguage { get; init; } = "zh-Hans";
    public string BuildTextCustomLanguage { get; init; } = "";
    public string BuildTextCustomLanguageCode { get; init; } = "";
    public string BuildTextFastProvider { get; init; } = "common";
    public string BuildTextModel { get; init; } = "";
    public bool? BuildTextThinking { get; init; }
    public int BuildTextContextChars { get; init; } = 6000;
    public int BuildTextMaxTokens { get; init; } = 8192;
    public string AzureRegion { get; init; } = "";
    public string LlmBaseUrl { get; init; } = "https://api.deepseek.com";
    // auto preserves endpoint selection for configurations written before presets.
    public string LlmPreset { get; init; } = "auto";
    public string LlmCustomBaseUrl { get; init; } = "";
    public string LlmCustomModel { get; init; } = "";
    public string LlmCustomIncomingModel { get; init; } = "";
    public string LlmCustomOutgoingModel { get; init; } = "";
    public string LlmCustomBuildTextModel { get; init; } = "";
    public string Model { get; init; } = "deepseek-flash";
    public int LlmMaxTokens { get; init; } = 4096;
    public bool LlmThinkingEnabled { get; init; } = true;
    public string LlmThinkingApi { get; init; } = "auto";
    public bool LlmStreaming { get; init; } = true;
    public bool LlmKeepAliveEnabled { get; init; } = false;
    public int LlmKeepAliveSeconds { get; init; } = 120;
    public bool LlmIndependentProfiles { get; init; } = false;
    public string IncomingModel { get; init; } = "";
    public string OutgoingModel { get; init; } = "";
    public bool? IncomingThinking { get; init; }
    public bool? OutgoingThinking { get; init; }
    public bool OutgoingUseContext { get; init; } = false;
    public int OutgoingContextCount { get; init; } = 3;
    public int OutgoingContextSeconds { get; init; } = 30;
    public int FastTimeoutSeconds { get; init; } = 5;
    public int LlmTimeoutSeconds { get; init; } = 30;
    public int LlmConcurrency { get; init; } = 4;
    public int FastConcurrency { get; init; } = 4;
    public int OutgoingConcurrency { get; init; } = 3;
    public int OutgoingQueueLimit { get; init; } = 12;
    public string IncomingDisplayMode { get; init; } = "native";
    public bool IncomingShowOwnTranslations { get; init; } = true;
    public string IncomingTone { get; init; } = "none";
    public string IncomingCustomTone { get; init; } = "";
    public int IncomingFeedSeconds { get; init; } = 8;
    public int IncomingFeedLines { get; init; } = 3;
    public bool IncomingShowHeroName { get; init; } = true;
    public bool IncomingShowAccountName { get; init; } = true;
    public string IncomingHeroNamePosition { get; init; } = "before";
    public int IncomingOpacity { get; init; } = 90;
    public int IncomingFeedWidth { get; init; } = 340;
    public string IncomingFeedPosition { get; init; } = "center-left";
    public int IncomingFeedOffsetX { get; init; } = 28;
    public int IncomingFeedOffsetY { get; init; } = 0;
    public string SettingsBackgroundMode { get; init; } = "static";
    public int FontSize { get; init; } = 17;
    public bool BilingualNames { get; init; } = true;
    public string ChineseNameStyle { get; init; } = "current";
    public bool HeroNameCorrection { get; init; } = true;
    public bool Enabled { get; init; } = true;
    // Kept readable for old configurations; it no longer decides the receive scope.
    public bool TranslateOwn { get; init; } = false;
    public string IncomingScope { get; init; } = "all_players";
    public string IncomingTargetLanguage { get; init; } = "zh-Hans";
    public bool IncomingSkipChinese { get; init; }
    public string IncomingCustomLanguage { get; init; } = "";
    public string IncomingCustomLanguageCode { get; init; } = "";
    public string Transport { get; init; } = "fragment";
    public int ScanIntervalMs { get; init; } = 200;
    public bool OutgoingEnabled { get; init; } = true;
    public string[] DisabledTermSources { get; init; } = [];
    public bool OutgoingTermHints { get; init; } = true;
    public string OutgoingTermHintModifier { get; init; } = "LAlt";
    public string OutgoingTermHintDisplay { get; init; } = "bilingual";
    public string OutgoingHotkey { get; init; } = HotkeyChord.Default;
    public bool VoiceInputEnabled { get; init; }
    public string VoiceInputTeamKey { get; init; } = "";
    public string VoiceInputAllKey { get; init; } = "";
    public string VoiceInputTranslateKey { get; init; } = "";
    public string VoiceInputChannelKey { get; init; } = "";
    public string VoiceInputDevice { get; init; } = "";
    public string VoiceInputLanguage { get; init; } = "zh";
    public bool ReserveSendSlot { get; init; } = true;
    public string OutgoingMode { get; init; } = "auto";
    public int OutgoingTimeoutSeconds { get; init; } = 30;
    public bool OutgoingFallbackFast { get; init; } = false;
    public string OutgoingDisplayMode { get; init; } = "translation";
    public bool OutgoingSeparateBilingual { get; init; } = false;
    public bool OutgoingSplitLong { get; init; } = false;
    public QuickMessage[] QuickMessages { get; init; } = [];
    public OutgoingLanguageBinding[] OutgoingLanguageBindings { get; init; } = [];
    public bool DeepSeekCostPopup { get; init; } = true;
    public string OutgoingTone { get; init; } = "none";
    public string OutgoingCustomTone { get; init; } = "";
    public string OutgoingEnglishCase { get; init; } = "normal";
    public string OutgoingTargetLanguage { get; init; } = "en";
    public string OutgoingCustomLanguage { get; init; } = "";
    public string OutgoingCustomLanguageCode { get; init; } = "";
    public string? AzureKey { get; init; }
    public string? LlmKey { get; init; }
}

public sealed class ConfigStore {
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object gate = new();
    public string DirectoryPath { get; }
    private Settings settings = new();
    private Dictionary<string, string> secrets = new();
    private readonly string revisionScope=Guid.NewGuid().ToString("N");
    private long revision;
    // Snapshot, Public and Save read this only under gate. Build it once per
    // committed edit instead of formatting the same value on every game poll.
    private string? revisionTag;
    private string RevisionTag => revisionTag ??= revisionScope+"-"+revision;
    public event Action? Changed;
    private readonly bool forceModelOnly;
    private Settings? effective;
    public bool ApiOnly { get { lock (gate) return forceModelOnly || settings.ModelOnly; } }
    internal const string DisabledTranslator = "纯 API 模式已停用普通翻译服务。请配置大模型，或先关闭纯 API 模式。";
    private static Settings ApplyPolicy(Settings input) => input with
    {
        ModelOnly = true, Mode = "quality", OutgoingMode = "quality", BuildTextMode = "quality",
        OutgoingFallbackFast = false
    };
    // A queued request retains the stricter policy if the profile changes.
    internal bool UseModelOnly(Settings snapshot) => snapshot.ModelOnly || ApiOnly;
    internal Settings Routes(Settings input) =>
        UseModelOnly(input) && (input is not { ModelOnly:true, Mode:"quality", OutgoingMode:"quality",
            BuildTextMode:"quality", OutgoingFallbackFast:false }) ? ApplyPolicy(input) : input;
    public ConfigStore(string directory,bool apiOnly=false) {
        forceModelOnly=apiOnly;
        if (apiOnly) settings = settings with { ModelOnly=true, OutgoingHotkey="Enter" };
        DirectoryPath = directory; Directory.CreateDirectory(directory);
        var secretsPath = Path.Combine(directory, "secrets.dpapi");
        if (File.Exists(secretsPath)) {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(secretsPath), null, DataProtectionScope.CurrentUser);
            secrets = JsonSerializer.Deserialize<Dictionary<string,string>>(bytes) ?? new();
        }
        var settingsPath = Path.Combine(directory, "settings.json");
        if (File.Exists(settingsPath)) {
            var raw = File.ReadAllText(settingsPath);
            settings = JsonSerializer.Deserialize<Settings>(raw, Json) ?? new();
            settings = settings with { DisabledTermSources = NormalizeDisabledSources(settings.DisabledTermSources) };
            Validate(settings);
            // A configuration written before 0.2.2 has no receive scope. The requested default is
            // every player's visible chat, so migrate once and keep every other value untouched.
            using var document = JsonDocument.Parse(raw);
            var migrated = false;
            if(forceModelOnly && !HasProperty(document.RootElement,"outgoingHotkey"))
                settings=settings with { OutgoingHotkey="Enter" };
            if(!HasProperty(document.RootElement,"codexHotkey") && settings.CodexEnabled && settings.OutgoingHotkey=="Enter") {
                settings=settings with { CodexHotkey="Enter" };
                migrated=true;
            }
            if (!HasProperty(document.RootElement, "llmIndependentProfiles")) {
                settings = settings with { LlmIndependentProfiles = LlmProfiles.HasOverrides(settings) };
                // Preserve the existing file until the user saves; infer once per load.
            }
            if (!HasProperty(document.RootElement, "incomingScope")) {
                settings = settings with { IncomingScope = "all_players" };
                migrated = true;
            }
            if (migrated) WriteSettings(settings);
        } else Validate(settings);
    }
    private Settings Effective => effective ??= (forceModelOnly || settings.ModelOnly ? ApplyPolicy(settings) : settings);
    public Settings Current { get { lock (gate) return Effective; } }
    internal (Settings Settings, string Revision) Snapshot() {
        lock (gate) return (Effective, RevisionTag);
    }
    public string Secret(string name) { lock (gate) return secrets.GetValueOrDefault(name, ""); }
    public (bool Official,string Key) DeepSeekCredentials(){
        lock(gate)return (DeepSeekUsage.IsOfficial(settings.LlmBaseUrl),secrets.GetValueOrDefault("llm",""));
    }
    public string LlmSecretFor(Settings snapshot){lock(gate){
        if(snapshot.LlmBaseUrl!=settings.LlmBaseUrl || snapshot.Model!=settings.Model)throw new InvalidOperationException("大模型配置已变更，旧排队任务未继续请求，请重试");
        return secrets.GetValueOrDefault("llm","");
    }}
    public object Public() {lock(gate)return new { settings = settings with { AzureKey = null, LlmKey = null }, hasAzureKey = secrets.GetValueOrDefault("azure","").Length > 0, hasLlmKey = secrets.GetValueOrDefault("llm","").Length > 0, revision=RevisionTag };}
    public bool Save(Settings value,string? expectedRevision=null) {
        value=value with { DisabledTermSources=NormalizeDisabledSources(value.DisabledTermSources) };
        Validate(value);
        if (forceModelOnly) value = value with { ModelOnly=true };
        value=value with{OutgoingHotkey=HotkeyChord.ParseSend(value.OutgoingHotkey).Canonical,CodexHotkey=HotkeyChord.ParseSend(value.CodexHotkey).Canonical,QuickMessages=value.QuickMessages.Select(q=>q with{Hotkey=HotkeyChord.Parse(q.Hotkey).Canonical}).ToArray(),OutgoingLanguageBindings=value.OutgoingLanguageBindings.Select(q=>q with{Hotkey=HotkeyChord.Parse(q.Hotkey).Canonical,Name=q.Name.Trim(),Code=q.Code.Trim()}).ToArray()};
        lock (gate) {
            if(expectedRevision!=null&&expectedRevision!=RevisionTag)throw new ConfigConflictException();
            var updated = new Dictionary<string,string>(secrets);
            if (value.AzureKey != null) updated["azure"] = value.AzureKey.Trim();
            if (value.LlmKey != null) updated["llm"] = value.LlmKey.Trim();
            var clean = value with { AzureKey = null, LlmKey = null };
            var secretChanged=updated.Count!=secrets.Count||updated.Any(p=>!secrets.TryGetValue(p.Key,out var old)||old!=p.Value);
            var bytes=JsonSerializer.SerializeToUtf8Bytes(clean, Json);
            var settingsChanged=!bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(settings, Json));
            if(!secretChanged&&!settingsChanged)return false;
            if(secretChanged)WriteAtomic(Path.Combine(DirectoryPath, "secrets.dpapi"), ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(updated), null, DataProtectionScope.CurrentUser));
            if(settingsChanged)WriteAtomic(Path.Combine(DirectoryPath, "settings.json"), bytes);
            settings = clean; secrets = updated; effective=null;
            revision++;
            revisionTag=null;
        }
        Changed?.Invoke();
        return true;
    }
    private void WriteSettings(Settings value) {
        lock (gate) {
            var clean = value with { AzureKey = null, LlmKey = null };
            WriteAtomic(Path.Combine(DirectoryPath, "settings.json"), JsonSerializer.SerializeToUtf8Bytes(clean, Json));
            settings = clean;
            effective=null;
        }
    }
    private static bool HasProperty(JsonElement root, string name) {
        if (root.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in root.EnumerateObject()) if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public static void WriteAtomic(string path, byte[] data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(temp, path, true); return; }
                // Windows readers can hold the destination briefly without delete sharing.
                catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < 4 &&
                    (ex is IOException or UnauthorizedAccessException) &&
                    (ex.HResult & 0xffff) is 5 or 32 or 33)
                {
                    Thread.Sleep(15 << attempt);
                }
            }
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    internal static string[] NormalizeDisabledSources(IEnumerable<string>? sources) {
        var result=(sources??[]).Where(s=>!string.IsNullOrWhiteSpace(s)).Select(s=>s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(501).ToArray();
        if(result.Length>500 || result.Any(s=>s.Length>100))
            throw new ArgumentException("最多屏蔽 500 个匹配词，每个最多 100 字。");
        return result;
    }
    public static void Validate(Settings s) {
        if (!LocalCodex.ValidModel(s.CodexModel))
            throw new ArgumentException("Codex 模型名无效。可留空，或只使用字母、数字、点、短横线、斜杠、下划线和冒号。");
        if(s.SettingsBackgroundMode is not ("static" or "translucent" or "blur"))throw new ArgumentException("设置背景模式无效");
        OutgoingStyle.Validate(s);
        IncomingStyle.Validate(s);
        LlmProfiles.Validate(s);
        QuickMessages.Validate(s);
        OutgoingLanguageHotkeys.Validate(s);
        VoiceDictation.Validate(s);
        DisplayPreviewOptions.From(s).Validate();
        if(!LlmRequestOptions.ValidBudget(s.LlmMaxTokens))throw new ArgumentException("模型输出上限须在 512 到 16384 token 之间");
        if(!LlmRequestOptions.ValidThinkingApi(s.LlmThinkingApi))throw new ArgumentException("无效的思考接口格式");
        if(s.LlmPreset is not ("auto" or "deepseek" or "custom"))throw new ArgumentException("请选择 DeepSeek 或自定义服务。");
        if(new[]{s.LlmCustomModel,s.LlmCustomIncomingModel,s.LlmCustomOutgoingModel,s.LlmCustomBuildTextModel}
            .Any(value=>value==null||value.Length>150||value.Any(char.IsControl)))throw new ArgumentException("自定义模型 ID 无效。");
        if(s.LlmCustomBaseUrl==null||s.LlmCustomBaseUrl.Length>2048||
            s.LlmCustomBaseUrl.Length>0&&(!Uri.TryCreate(s.LlmCustomBaseUrl,UriKind.Absolute,out var customUrl)||
            (customUrl.Scheme!="https"&&!(customUrl.Scheme=="http"&&customUrl.IsLoopback))||
            customUrl.UserInfo!=""||customUrl.Query!=""||customUrl.Fragment!=""))
            throw new ArgumentException("自定义 API 地址须为 HTTPS 或本机 HTTP 地址，且不能包含密钥或参数。");
        if(s.LlmKeepAliveSeconds is <60 or >1800)throw new ArgumentException("大模型保活间隔须为 60～1800 秒");
        if(s.OutgoingContextCount is <1 or >3 || s.OutgoingContextSeconds is <15 or >30)throw new ArgumentException("发送上下文须为 1～3 条、15～30 秒");
        HotkeyChord.ParseSend(s.OutgoingHotkey);
        HotkeyChord.ParseSend(s.CodexHotkey);
        foreach(var name in new[]{s.IncomingCustomLanguage,s.OutgoingCustomLanguage})
            if(name==null||name.Length>80||name.Any(char.IsControl))throw new ArgumentException("自定义语言名称格式无效");
        foreach(var code in new[]{s.IncomingCustomLanguageCode,s.OutgoingCustomLanguageCode})
            if(code==null||code.Length>32||code.Any(char.IsControl))throw new ArgumentException("自定义语言代码格式无效");
        TranslationLanguages.Incoming(s);TranslationLanguages.Outgoing(s);
        TranslationLanguages.Resolve(s.BuildTextTargetLanguage,s.BuildTextCustomLanguage,s.BuildTextCustomLanguageCode);
        if(s.BuildTextMode is not ("fast" or "quality" or "hybrid") ||
           s.BuildTextFastProvider is not ("common" or "bing" or "azure") ||
           s.BuildTextModel==null || s.BuildTextModel.Length>150 || s.BuildTextModel.Any(char.IsControl) ||
           s.BuildTextContextChars is <1000 or >12000 || !LlmRequestOptions.ValidBudget(s.BuildTextMaxTokens))
            throw new ArgumentException("出装翻译配置无效。");
        if (!new[]{"fast","quality","hybrid","smart"}.Contains(s.Mode) || !new[]{"bing","azure"}.Contains(s.FastProvider)) throw new ArgumentException("无效的翻译模式或服务商");
        if (s.FastTimeoutSeconds is < 2 or > 15 || s.LlmTimeoutSeconds is < 5 or > 90 || s.LlmConcurrency is < 1 or > 8 || s.FastConcurrency is <1 or >8 || s.OutgoingConcurrency is <1 or >8 || s.OutgoingQueueLimit is <3 or >32) throw new ArgumentException("超时、并发数或队列容量超出范围");
        if (s.FontSize is < 12 or > 24 || s.ScanIntervalMs is < 100 or > 1000) throw new ArgumentException("显示参数超出范围");
        if (s.ChineseNameStyle != "current" && s.ChineseNameStyle != "legacy") throw new ArgumentException("中文译名样式无效");
        if (s.Transport != "fragment" && s.Transport != "navigation") throw new ArgumentException("无效的桥接模式");
        if (s.IncomingScope != "all_players" && s.IncomingScope != "teammates") throw new ArgumentException("无效的翻译范围");
        if(!new[]{"auto","fast","quality"}.Contains(s.OutgoingMode) || s.OutgoingTimeoutSeconds is <5 or >90) throw new ArgumentException("发送翻译模式或超时无效");
        if(s.OutgoingTermHintModifier is not ("LAlt" or "RAlt" or "LCtrl" or "RCtrl" or "Ctrl+Shift" or "off")) throw new ArgumentException("无效的词条快捷键");
        if(s.OutgoingTermHintDisplay is not ("bilingual" or "zh" or "en")) throw new ArgumentException("无效的词条提示语言");
        if(s.OutgoingDisplayMode != "translation" && s.OutgoingDisplayMode != "bilingual") throw new ArgumentException("无效的发送内容");
        if (!Uri.TryCreate(s.LlmBaseUrl, UriKind.Absolute, out var url) || (url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback)) || url.UserInfo != "" || url.Query != "" || url.Fragment != "") throw new ArgumentException("API 地址必须为 HTTPS，或本机 HTTP 地址，且不能包含密钥、查询参数或片段");
        if (s.Model.Length is < 1 or > 150 || s.AzureRegion.Length > 80) throw new ArgumentException("模型名或区域无效");
    }
}
public sealed class ConfigConflictException():Exception("另一个设置窗口已修改配置，请先处理冲突，当前输入已保留。");
