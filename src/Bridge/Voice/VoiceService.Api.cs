using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace DeadlockTranslate;

internal sealed partial class VoiceService
{
    private readonly VoiceApiClient voiceApi = new();
    private readonly string voiceKeyFile;
    private VoiceApiSecret? voiceSecret;
    private string? cloudProblem;

    private sealed record VoiceApiSecret(string Scope, string Key);

    private sealed class CloudVoiceTurn(CancellationToken workerToken)
    {
        public CancellationTokenSource Lifetime { get; } = CancellationTokenSource.CreateLinkedTokenSource(workerToken);
        public Channel<byte[]> Audio { get; } = Channel.CreateBounded<byte[]>(512);
        public bool Finished { get; private set; }
        public bool HadResult { get; set; }
        public string LastText { get; set; } = "";
        public long Part { get; set; }

        public void Stop()
        {
            if (!Finished) Lifetime.Cancel();
        }

        public void Complete()
        {
            Finished = true;
            Audio.Writer.TryComplete();
            Lifetime.Dispose();
        }
    }

    private void ReadVoiceKey()
    {
        try
        {
            if (File.Exists(voiceKeyFile))
                voiceSecret = JsonSerializer.Deserialize<VoiceApiSecret>(ProtectedData.Unprotect(
                    File.ReadAllBytes(voiceKeyFile), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException or JsonException)
        {
            cloudProblem = "语音 API 密钥无法读取，请重新填写。";
        }
    }

    private static string KeyScope(VoiceOptions value) =>
        value.ApiProvider == "bailian" ? $"bailian:{value.ApiRegion}:{value.ApiWorkspace}" :
        Uri.TryCreate(value.ApiEndpoint, UriKind.Absolute, out var endpoint) ? "custom:" + endpoint.Authority : "";

    private string OfficialDeepSeekVoiceKey()
    {
        var credentials = config.DeepSeekCredentials();
        return credentials.Official ? credentials.Key : "";
    }

    private string VoiceKey(VoiceOptions value) => value.ApiMode == "deepseek" ? OfficialDeepSeekVoiceKey() :
        voiceSecret is { } saved && saved.Scope == KeyScope(value) ? saved.Key : "";

    private bool WriteVoiceKey(VoiceOptions value, string? key, bool clear)
    {
        if (value.ApiMode == "deepseek") return false;
        var candidate = key?.Trim();
        if (candidate is { Length: > 2048 } || candidate?.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c > 126) == true)
            throw new ArgumentException("语音 API 密钥格式无效。");
        if (clear)
        {
            if (File.Exists(voiceKeyFile)) File.Delete(voiceKeyFile);
            bool changed = voiceSecret != null;
            voiceSecret = null;
            return changed;
        }
        if (string.IsNullOrEmpty(candidate)) return false;
        var scope = KeyScope(value);
        if (scope.Length == 0) throw new ArgumentException("请先填写自定义语音 API 地址。");
        var secret = new VoiceApiSecret(scope, candidate);
        if (voiceSecret == secret) return false;
        var protectedKey = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(secret), null, DataProtectionScope.CurrentUser);
        ConfigStore.WriteAtomic(voiceKeyFile, protectedKey);
        voiceSecret = secret;
        return true;
    }

    private int PendingCloudRetry()
    {
        var now = Environment.TickCount64;
        var turn = currentTurn is { RetryCloud: true, EndedAt: not null } ? currentTurn :
            previousTurn is { RetryCloud: true, EndedAt: not null } ? previousTurn : null;
        if (turn == null || now >= turn.Deadline) return 0;
        turn.RetryCloud = false;
        return turn.Utterance;
    }

    private void OnCloudAudio(long generation, VoiceOptions selected, JsonElement root, string? kind, CancellationToken workerToken)
    {
        if (selected.ApiMode == "local" || !root.TryGetProperty("epoch", out var identity) ||
            !identity.TryGetInt64(out var messageEpoch) || messageEpoch != generation ||
            !root.TryGetProperty("utterance", out var number) || !number.TryGetInt32(out var id)) return;
        lock (gate)
        {
            if (generation != epoch || !TeammateSignal || TurnFor(id) is not { } turn) return;
            if (kind == "start" && turn.Cloud == null)
            {
                var key = VoiceKey(selected);
                if (key.Length == 0)
                {
                    if (selected.ApiMode != "deepseek") cloudProblem = "请保存当前语音服务的 API 密钥。";
                    return;
                }
                VoiceApiProfile profile;
                try
                {
                    var target = TranslationLanguages.Incoming(config.Current);
                    profile = VoiceApiProfile.Resolve(selected, target);
                    if (profile is { Direct: true, Realtime: true } && selected.ApiProvider == "bailian" && target.ChineseGlossary)
                    {
                        // Built-in Deadlock names. Do not upload user glossary entries.
                        profile = profile with { Glossary = terms.StockNameTranslations() };
                    }
                }
                catch (ArgumentException ex) { cloudProblem = ex.Message; return; }
                var cloud = new CloudVoiceTurn(workerToken);
                turn.Cloud = cloud;
                _ = Task.Run(() => ReadCloud(turn, cloud, profile, key, generation, selected, workerToken));
            }
            else if (kind == "audio" && turn.Cloud is { Finished: false } running &&
                root.TryGetProperty("pcm", out var data) && data.ValueKind == JsonValueKind.String)
            {
                var samples = data.GetBytesFromBase64();
                if (samples.Length is > 0 and <= 1920 && samples.Length % 2 == 0 && !running.Audio.Writer.TryWrite(samples))
                {
                    FailCloud(turn, selected, "语音 API 响应过慢，已跳过这句。");
                    running.Stop();
                }
            }
            else if (kind == "end" && turn.Cloud is { Finished: false } ending)
            {
                ending.Audio.Writer.TryComplete();
                ending.Lifetime.CancelAfter(TimeSpan.FromSeconds(14));
            }
        }
    }

    private async Task ReadCloud(CaptionTurn turn, CloudVoiceTurn cloud, VoiceApiProfile profile, string key,
        long generation, VoiceOptions selected, CancellationToken workerToken)
    {
        var ct = cloud.Lifetime.Token;
        List<(string Id, int? AudioMs)>? speechCharges = selected.ApiMode == "deepseek" ? [] : null;
        try
        {
            await voiceApi.Run(profile, key, cloud.Audio.Reader, (value, language, final) =>
            {
                string text = value.Trim();
                if (text.Length > 400) text = text[..400];
                if (text.Length == 0) return;
                lock (gate)
                {
                    if (ct.IsCancellationRequested || generation != epoch || !TeammateSignal ||
                        TurnFor(turn.Utterance) != turn || Environment.TickCount64 >= turn.Deadline) return;
                    if (!final && ReferenceEquals(turn, previousTurn)) return;
                    cloud.HadResult = true;
                    cloudProblem = null;
                    if (!final && text == cloud.LastText) return;
                    cloud.LastText = text;
                    if (profile.Direct)
                    {
                        var prior = turn.Caption;
                        turn.Caption = new(prior?.Id ?? ++captionId, text, text, Revision: (prior?.Revision ?? 0) + 1,
                            Utterance: turn.Utterance, Final: final, Language: profile.Target,
                            TranslationPhase: final ? null : "streaming", MatchedTerms: CaptionTerms(text), Direct: true);
                        turn.CaptionAt = Environment.TickCount64;
                    }
                    else
                    {
                        long part = profile.Realtime ? 1 : final ? cloud.Part : ++cloud.Part;
                        bool enoughForDraft = !profile.Realtime || text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 ||
                            text.Count(c => c is >= '\u3400' and <= '\u9fff' or >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7a3') >= 5;
                        AcceptTranscript(text, language, part, !final, false, turn.Utterance,
                            generation, !config.ApiOnly && selected.Translation == "none" ? selected with { Translation = "fast" } : selected,
                            new VoiceTrace(Utterance: turn.Utterance, Language: language),
                            workerToken, null, cloud: true, allowDraftTranslation: enoughForDraft);
                    }
                }
            }, ct, speechCharges == null ? null : (id, audioMs) => speechCharges.Add((id, audioMs)));
            lock (gate)
                if (generation == epoch && TurnFor(turn.Utterance) == turn && !cloud.HadResult)
                    FailCloud(turn, selected, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or IOException or
            OperationCanceledException or TimeoutException or JsonException or InvalidOperationException)
        {
            lock (gate)
                if (generation == epoch && TurnFor(turn.Utterance) == turn && !workerToken.IsCancellationRequested &&
                    Environment.TickCount64 < turn.Deadline)
                    FailCloud(turn, selected, ex is VoiceApiException ? ex.Message :
                        ex is OperationCanceledException or TimeoutException ? "语音 API 等待超时。" : "语音 API 连接失败，请检查网络、密钥和接口协议。");
        }
        finally
        {
            try
            {
                if (speechCharges is { Count: > 0 })
                {
                    using var receipt = translators.Spend.Begin("voice-asr");
                    foreach (var charge in speechCharges)
                        translators.Spend.RecordSpeech(charge.Id, key, charge.AudioMs);
                }
            }
            finally
            {
                lock (gate) cloud.Complete();
            }
        }
    }

    private void FailCloud(CaptionTurn turn, VoiceOptions selected, string? message)
    {
        turn.StopTranslation();
        turn.RetractedCaption = turn.Caption?.Id;
        turn.Caption = null;
        turn.RetryCloud = selected.ApiLocalFallback;
        cloudProblem = message;
        if (message != null) audit.Record("backend", LogKind.VoiceState, new(Stage: "voice-api-failed"));
    }
}
