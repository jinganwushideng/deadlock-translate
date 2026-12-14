namespace DeadlockTranslate;

internal sealed record VoiceOptions(
    bool Enabled = false,
    string Model = "small-q5_1",
    string CustomPath = "",
    string Backend = "vulkan",
    string Language = "auto",
    string Translation = "none",
    bool TestMode = false,
    bool LightweightDraft = false,
    string ApiMode = "local",
    string ApiProvider = "bailian",
    string ApiOutput = "transcript",
    string ApiEndpoint = "",
    string ApiModel = "",
    string ApiRegion = "beijing",
    string ApiWorkspace = "",
    bool ApiLocalFallback = false,
    bool CompatibilityCapture = false)
{
    public VoiceOptions Validated()
    {
        if (Model != "custom" && !VoiceModels.Presets.Any(item => item.Id == Model))
            throw new ArgumentException("未知的语音模型。");
        if (Backend is not ("cpu" or "cuda" or "vulkan") || Translation is not ("none" or "fast" or "quality"))
            throw new ArgumentException("未知的语音识别或翻译选项。");
        if (Language is not ("auto" or "en" or "zh" or "ru" or "ja" or "ko" or "es" or "pt" or "fr" or "de"))
            throw new ArgumentException("未知的语音语言。");
        var path = (CustomPath ?? "").Trim().Trim('"');
        if (path.Length > 1024 || path.Length > 0 && (!Path.IsPathFullyQualified(path) ||
            path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2..].Contains(':') ||
            !Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("请填写本地 .bin 模型的完整路径。");
        if (ApiMode is not ("local" or "realtime" or "sliced" or "deepseek") ||
            ApiProvider is not ("bailian" or "custom") || ApiOutput is not ("transcript" or "direct") ||
            ApiRegion is not ("beijing" or "singapore"))
            throw new ArgumentException("未知的语音 API 选项。");
        var endpoint = (ApiEndpoint ?? "").Trim();
        var model = (ApiModel ?? "").Trim();
        var workspace = (ApiWorkspace ?? "").Trim();
        if (endpoint.Length > 1024 || model.Length > 120 || workspace.Length > 63 ||
            workspace.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("请检查语音 API 地址、模型或业务空间 ID。");
        var value = this with { CustomPath = path, ApiEndpoint = endpoint, ApiModel = model, ApiWorkspace = workspace };
        if (ApiMode != "local") VoiceApiProfile.Resolve(value, TranslationLanguages.Presets[0]);
        return value;
    }
}

internal sealed record VoiceModelRequest(string Model, string Mirror);
internal sealed record VoiceOptionsUpdate(bool? Enabled, string? Model, string? CustomPath,
    string? Backend, string? Language, string? Translation, bool? TestMode = null, bool? LightweightDraft = null,
    string? ApiMode = null, string? ApiProvider = null, string? ApiOutput = null,
    string? ApiEndpoint = null, string? ApiModel = null, string? ApiRegion = null, string? ApiWorkspace = null,
    bool? ApiLocalFallback = null, string? ApiKey = null, bool ClearApiKey = false, bool? CompatibilityCapture = null);
internal sealed record VoiceCaption(long Id, string Text, string? Translation, int Revision = 0, int Utterance = 0,
    bool Final = false, int? AgeSeconds = null, int? RemainingMs = null,
    string? Language = null, string? TranslationPhase = null, string[]? MatchedTerms = null, bool Direct = false);
public sealed record VoiceShown(int Utterance, int Stages);
