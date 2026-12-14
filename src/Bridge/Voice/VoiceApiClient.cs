using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Buffers.Binary;
using System.Threading.Channels;

namespace DeadlockTranslate;

internal sealed record VoiceApiProfile(Uri Endpoint, string Model, bool Realtime, bool Direct, string Source, string Target, IReadOnlyDictionary<string, string>? Glossary = null)
{
    private static readonly Uri DeepSeekEndpoint = new("https://api.deepseek.com/v1/tools/asr");

    public bool DeepSeekAsr => Endpoint.Scheme == Uri.UriSchemeHttps && Endpoint.IdnHost == "api.deepseek.com" &&
        Endpoint.IsDefaultPort && Endpoint.AbsolutePath == "/v1/tools/asr" &&
        Endpoint.Query.Length == 0 && Endpoint.UserInfo.Length == 0 && Endpoint.Fragment.Length == 0;

    public static VoiceApiProfile Resolve(VoiceOptions options, TranslationLanguage target)
    {
        var targetCode = target.ServiceCode?.Split('-')[0].ToLowerInvariant() ?? "";
        if (options.ApiMode == "deepseek")
            return new(DeepSeekEndpoint, "", Realtime: false, Direct: false, Source: "auto", Target: targetCode);

        bool realtime = options.ApiMode == "realtime";
        bool direct = options.ApiOutput == "direct";
        var (path, model) = (realtime, direct) switch
        {
            (true, false) => ("/api-ws/v1/realtime", "qwen3-asr-flash-realtime"),
            (true, true) => ("/api-ws/v1/realtime", "qwen3.8-livetranslate-flash-realtime"),
            (false, false) => ("/compatible-mode/v1/chat/completions", "qwen3-asr-flash"),
            _ => ("/compatible-mode/v1/chat/completions", "qwen3-livetranslate-flash")
        };
        if (options.ApiProvider == "custom") model = options.ApiModel;
        string scheme = realtime ? "wss" : "https";
        string host = options.ApiRegion == "singapore" ? "dashscope-intl.aliyuncs.com" : "dashscope.aliyuncs.com";
        if (options.ApiWorkspace.Length > 0)
        {
            var region = options.ApiRegion == "singapore" ? "ap-southeast-1" : "cn-beijing";
            host = $"{options.ApiWorkspace}.{region}.maas.aliyuncs.com";
        }
        string address = options.ApiProvider == "custom" ? options.ApiEndpoint : $"{scheme}://{host}{path}";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) ||
            endpoint.Host.Length == 0 || endpoint.UserInfo.Length > 0 || endpoint.Fragment.Length > 0)
            throw new ArgumentException($"请填写完整的 {scheme.ToUpperInvariant()} 语音 API 请求地址。");

        var profile = new VoiceApiProfile(endpoint, model, realtime, direct, options.Language, targetCode);
        if (options.ApiProvider == "custom" && profile.DeepSeekAsr)
        {
            if (realtime || direct)
                throw new ArgumentException("DeepSeek 语音识别请使用分片上传，并由同频翻译转写。");
            return profile with { Model = "", Source = "auto" };
        }
        if (endpoint.Scheme != scheme || model.Length == 0)
            throw new ArgumentException($"请填写完整的 {scheme.ToUpperInvariant()} 语音 API 请求地址和模型。");
        if (realtime)
        {
            var builder = new UriBuilder(endpoint);
            string query = builder.Query.TrimStart('?');
            builder.Query = string.Join("&", query.Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(value => !Uri.UnescapeDataString(value.Split('=')[0]).Equals("model", StringComparison.OrdinalIgnoreCase))
                .Append("model=" + Uri.EscapeDataString(model)));
            endpoint = builder.Uri;
        }
        if (direct && targetCode.Length == 0) throw new ArgumentException("语音直译需要接收目标语言代码。");
        return profile with { Endpoint = endpoint };
    }
}

internal sealed class VoiceApiException(string message) : IOException(message);

internal sealed class VoiceApiClient : IDisposable
{
    private readonly SocketsHttpHandler handler = new() { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4) };
    private readonly HttpClient http;
    public VoiceApiClient() => http = new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

    public Task Run(VoiceApiProfile profile, string key, ChannelReader<byte[]> audio,
        Action<string, string?, bool> publish, CancellationToken ct, Action<string, int?>? recordSpeech = null) =>
        profile.Realtime ? Realtime(profile, key, audio, publish, ct) : Sliced(profile, key, audio, publish, ct, recordSpeech);

    private async Task Realtime(VoiceApiProfile profile, string key, ChannelReader<byte[]> audio,
        Action<string, string?, bool> publish, CancellationToken token)
    {
        using var socket = new ClientWebSocket();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromSeconds(5));
        socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
        socket.Options.SetRequestHeader("OpenAI-Beta", "realtime=v1");
        await socket.ConnectAsync(profile.Endpoint, http, handshake.Token);
        var session = new Dictionary<string, object?>
        {
            ["input_audio_format"] = "pcm",
            ["sample_rate"] = 16000
        };
        if (profile.Direct)
        {
            session["output_modalities"] = new[] { "text" };
            session["translation"] = profile.Glossary is { Count: > 0 }
                ? new { language = profile.Target, corpus = new { phrases = profile.Glossary } }
                : (object)new { language = profile.Target };
        }
        else
        {
            session["modalities"] = new[] { "text" };
            session["turn_detection"] = new { type = "server_vad", threshold = 0.2, silence_duration_ms = 350 };
            if (profile.Source != "auto") session["input_audio_transcription"] = new { language = profile.Source };
        }
        await Send("session.update", session: session, ct: handshake.Token);
        while (true)
        {
            using var reply = await Receive(handshake.Token);
            if (EventType(reply.RootElement) == "session.updated") break;
            Check(reply.RootElement);
        }

        var sending = SendAudio();
        var receiving = ReadResults();
        try
        {
            var first = await Task.WhenAny(sending, receiving);
            await first;
            if (first == sending) await receiving.WaitAsync(TimeSpan.FromSeconds(7), token);
            else if (!sending.IsCompleted) throw new VoiceApiException("语音 API 提前结束了会话。");
            await sending;
        }
        finally
        {
            await stop.CancelAsync();
            socket.Abort();
            try { await Task.WhenAll(sending, receiving); } catch (Exception) { /* The active task reported the failure. */ }
        }

        async Task SendAudio()
        {
            await foreach (var frame in audio.ReadAllAsync(stop.Token))
                await Send("input_audio_buffer.append", Convert.ToBase64String(frame), ct: stop.Token);
            if (!profile.Direct)
                await Send("input_audio_buffer.append", Convert.ToBase64String(new byte[12800]), ct: stop.Token);
            await Send("session.finish", ct: stop.Token);
        }

        async Task ReadResults()
        {
            var original = new Dictionary<string, string>();
            var translation = new StringBuilder();
            string? language = profile.Source == "auto" ? null : profile.Source;
            while (true)
            {
                using var reply = await Receive(stop.Token);
                var value = reply.RootElement;
                Check(value);
                var type = EventType(value);
                var id = Read(value, "item_id") ?? "";
                switch (type)
                {
                    case "conversation.item.input_audio_transcription.text":
                        original[id] = (Read(value, "text") ?? "") + Read(value, "stash");
                        language = Read(value, "language") ?? language;
                        break;
                    case "conversation.item.input_audio_transcription.delta":
                        original[id] = original.GetValueOrDefault(id) + Read(value, "delta");
                        break;
                    case "conversation.item.input_audio_transcription.completed":
                        original[id] = Read(value, "transcript") ?? original.GetValueOrDefault(id) ?? "";
                        language = Read(value, "language") ?? language;
                        break;
                    case "response.text.delta" when profile.Direct:
                        translation.Append(Read(value, "delta"));
                        break;
                    case "session.finished":
                        Publish(final: true);
                        return;
                    default:
                        continue;
                }
                Publish(final: false);
            }
            void Publish(bool final)
            {
                string value = profile.Direct ? translation.ToString() : Join(original.Values);
                if (!string.IsNullOrWhiteSpace(value)) publish(value, language, final);
            }
        }

        static void Check(JsonElement value)
        {
            if (EventType(value) is "error" or "conversation.item.input_audio_transcription.failed" ||
                EventType(value) == "response.done" && value.TryGetProperty("response", out var response) &&
                Read(response, "status") is not (null or "completed"))
                throw new VoiceApiException("语音 API 无法处理本次音频，请检查模型、权限和语言。");
        }
        static string? EventType(JsonElement value) => Read(value, "type");

        async Task Send(string type, string? frame = null, object? session = null, CancellationToken ct = default)
        {
            var message = new Dictionary<string, object> { ["type"] = type, ["event_id"] = Guid.NewGuid().ToString("N") };
            if (frame != null) message["audio"] = frame;
            if (session != null) message["session"] = session;
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message).AsMemory(), WebSocketMessageType.Text, true, ct);
        }

        async Task<JsonDocument> Receive(CancellationToken ct)
        {
            using var message = new MemoryStream();
            var bytes = new byte[4096];
            ValueWebSocketReceiveResult frame;
            do
            {
                frame = await socket.ReceiveAsync(bytes.AsMemory(), ct);
                if (frame.MessageType != WebSocketMessageType.Text || message.Length + frame.Count > 128 * 1024)
                    throw new VoiceApiException("语音 API 连接已中断或返回了无效事件。");
                message.Write(bytes, 0, frame.Count);
            } while (!frame.EndOfMessage);
            return JsonDocument.Parse(message.ToArray());
        }
    }

    private async Task Sliced(VoiceApiProfile profile, string key, ChannelReader<byte[]> audio,
        Action<string, string?, bool> publish, CancellationToken ct, Action<string, int?>? recordSpeech)
    {
        var slice = new VoiceApiSlice();
        var parts = new List<string>();
        await foreach (var frame in audio.ReadAllAsync(ct))
            if (slice.Append(frame) is { } pcm) await Submit(pcm);
        if (slice.Flush() is { } tail) await Submit(tail);
        if (parts.Count > 0) publish(Join(parts), null, true);

        async Task Submit(byte[] pcm)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            var translated = await ShortAudio(profile, key, pcm, deadline.Token, recordSpeech);
            if (string.IsNullOrWhiteSpace(translated)) return;
            parts.Add(translated.Trim());
            publish(Join(parts), null, false);
        }
    }

    internal async Task<string> ShortAudio(VoiceApiProfile profile, string key, byte[] pcm, CancellationToken ct,
        Action<string, int?>? recordSpeech = null)
    {
        if (profile.DeepSeekAsr) return await DeepSeekAudio(profile.Endpoint, key, pcm, ct, recordSpeech);

        var audio = new { data = "data:audio/wav;base64," + Convert.ToBase64String(Wav(pcm)), format = "wav" };
        var body = new Dictionary<string, object>
        {
            ["model"] = profile.Model,
            ["messages"] = new[] { new { role = "user", content = new[] { new { type = "input_audio", input_audio = audio } } } },
            ["stream"] = profile.Direct
        };
        if (profile.Direct)
        {
            body["modalities"] = new[] { "text" };
            var languages = new Dictionary<string, string> { ["target_lang"] = profile.Target };
            if (profile.Source != "auto") languages["source_lang"] = profile.Source;
            body["translation_options"] = languages;
        }
        else
        {
            var options = new Dictionary<string, object> { ["enable_itn"] = true };
            if (profile.Source != "auto") options["language"] = profile.Source;
            body["asr_options"] = options;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, profile.Endpoint) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw HttpFailure(response.StatusCode);
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);
            var builder = new StringBuilder();
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string payload = line[5..].Trim();
                if (payload == "[DONE]") break;
                using var item = JsonDocument.Parse(payload);
                builder.Append(TextResult(item.RootElement, "delta"));
                if (builder.Length > 4096) throw new VoiceApiException("语音 API 返回文本过长。");
            }
            return builder.ToString();
        }
        await response.Content.LoadIntoBufferAsync(128 * 1024, ct);
        using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return TextResult(result.RootElement, "message");
    }

    private async Task<string> DeepSeekAudio(Uri endpoint, string key, byte[] pcm, CancellationToken ct,
        Action<string, int?>? recordSpeech)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Wav(pcm));
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "speech.wav");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw HttpFailure(response.StatusCode);
        await response.Content.LoadIntoBufferAsync(128 * 1024, ct);
        using var reply = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = reply.RootElement;
        var transcript = Read(root, "text") ?? throw new VoiceApiException("DeepSeek 返回了无法识别的转写结果。");
        if (recordSpeech != null)
        {
            var id = Read(root, "request_id");
            int? audioMs = root.TryGetProperty("duration_ms", out var duration) &&
                duration.ValueKind == JsonValueKind.Number && duration.TryGetInt32(out int ms) &&
                ms is > 0 and <= 120000 ? ms : null;
            recordSpeech(id is { Length: > 0 and <= 200 } ? id : Guid.NewGuid().ToString("N"), audioMs);
        }
        return transcript;
    }

    private static VoiceApiException HttpFailure(HttpStatusCode status) => new((int)status switch
    {
        401 or 403 => "语音 API 拒绝访问，请检查密钥、地域及模型权限。",
        429 => "语音 API 请求受限，请检查额度或稍后重试。",
        _ => $"语音 API 请求失败（HTTP {(int)status}）。"
    });

    private static string TextResult(JsonElement root, string key)
    {
        if (root.TryGetProperty("error", out _)) throw new VoiceApiException("语音 API 无法处理本次音频。");
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0 || !choices[0].TryGetProperty(key, out var message) ||
            !message.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        return content.ValueKind == JsonValueKind.Array ? Join(content.EnumerateArray().Select(value => Read(value, "text") ?? "")) : "";
    }

    private static string? Read(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;

    internal static string Join(IEnumerable<string> parts) => string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));

    internal static byte[] Wav(byte[] pcm)
    {
        var wav = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), 16000);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), 32000);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), pcm.Length);
        pcm.CopyTo(wav, 44);
        return wav;
    }

    public void Dispose() => http.Dispose();
}

internal sealed class VoiceApiSlice
{
    private const int BytesPerMs = 32;
    private readonly List<byte> pending = new(2000 * BytesPerMs);
    private int quietBytes;
    private int voicedBytes;
    private bool submitted;

    public byte[]? Append(byte[] frame)
    {
        pending.AddRange(frame);
        long power = 0;
        for (int i = 0; i < frame.Length - 1; i += 2)
        {
            int sample = BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(i));
            power += sample * sample;
        }
        bool speech = power > (long)(frame.Length / 2) * 90 * 90;
        if (speech) voicedBytes += frame.Length;
        quietBytes = speech ? 0 : quietBytes + frame.Length;
        if (pending.Count >= (submitted ? 2050 : 1450) * BytesPerMs ||
            pending.Count >= 480 * BytesPerMs && quietBytes >= 260 * BytesPerMs)
            return Flush();
        return null;
    }

    public byte[]? Flush()
    {
        var slice = voicedBytes >= 100 * BytesPerMs ? pending.ToArray() : null;
        submitted |= slice != null;
        pending.Clear();
        quietBytes = 0;
        voicedBytes = 0;
        return slice;
    }
}

