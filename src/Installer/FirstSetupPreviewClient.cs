using System.Text.Json.Nodes;

namespace DeadlockTranslate.Setup;

// --preview only. The simulated backend never reads or writes an installed profile.
internal sealed class FirstSetupPreviewClient : IFirstSetupClient
{
    private JsonObject settings = JsonNode.Parse("""
        {
          "enabled": true, "outgoingEnabled": true,
          "incomingTargetLanguage": "zh-Hans", "outgoingTargetLanguage": "en",
          "outgoingDisplayMode": "translation", "outgoingHotkey": "LAlt+Space",
          "mode": "fast", "outgoingMode": "fast", "fastProvider": "bing",
          "llmBaseUrl": "https://api.deepseek.com", "llmPreset": "deepseek", "model": "deepseek-flash",
          "incomingScope": "all_players", "outgoingSeparateBilingual": true
        }
        """)!.AsObject();
    private int revision;
    private bool hasKey;
    internal int Saves { get; private set; }
    internal int SaveAttempts { get; private set; }
    internal int Trials { get; private set; }
    internal int Tours { get; private set; }
    internal bool Disposed { get; private set; }
    internal bool ConflictOnSave { get; set; }
    internal bool FailFirstTrial { get; set; }
    internal bool FailTour { get; set; }

    public Task<JsonObject> GetConfigAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult(new JsonObject
        {
            ["settings"] = settings.DeepClone(), ["revision"] = $"preview-{revision}", ["hasLlmKey"] = hasKey
        });
    }

    public Task<JsonArray> GetLanguagesAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult(JsonNode.Parse("""
            [{"id":"zh-Hans","name":"简体中文"},{"id":"zh-Hant","name":"繁体中文"},{"id":"en","name":"英语"},
             {"id":"ja","name":"日语"},{"id":"ko","name":"韩语"},{"id":"ru","name":"俄语"},{"id":"de","name":"德语"}]
            """)!.AsArray());
    }

    public Task<JsonObject> SaveAsync(JsonObject value, string expected, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        SaveAttempts++;
        if (ConflictOnSave)
        {
            ConflictOnSave = false;
            settings["incomingScope"] = "teammates";
            revision++;
        }
        if (expected != $"preview-{revision}") throw new FirstSetupConflictException();
        if (Saves != 0) throw new IOException("此向导已经保存设置。");
        settings = (JsonObject)value.DeepClone();
        hasKey |= settings.Remove("llmKey");
        Saves++;
        revision++;
        return GetConfigAsync(cancellation);
    }

    public Task<string> TestAsync(string provider, string text, string direction, string expected, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (expected != $"preview-{revision}") throw new FirstSetupConflictException();
        Trials++;
        if (FailFirstTrial && Trials == 1) throw new IOException("预览中的模拟服务暂时不可用。");
        return Task.FromResult(text.StartsWith("Let's", StringComparison.Ordinal) ? "我们先守住这一路。" : "Let's hold this lane first.");
    }

    public Task OpenTourAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Saves == 0) throw new IOException("请先保存翻译设置。");
        Tours++;
        if (FailTour) throw new IOException("预览中的模拟浏览器暂时不可用。");
        return Task.CompletedTask;
    }

    public void Dispose() => Disposed = true;
}
