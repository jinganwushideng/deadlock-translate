using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public sealed partial class Translators
{
    private const string MemoryLimit = "MyMemory 免费额度已用完或请求受限，请稍后再试。原文已保留。";
    private const string MemoryStage = "mymemory-translate";
    private const string MemoryInvalid = "MyMemory 未返回有效译文，已保留原文。";

    private Task<string> FastRequest(string provider, string text, Settings config, CancellationToken ct, string target) =>
        provider switch
        {
            "bing" => Bing(text, ct, target),
            "azure" => Azure(text, config, ct, target),
            "mymemory" => MyMemory(text, target, config, ct),
            _ => throw new InvalidOperationException("免费翻译服务未配置。")
        };

    // Only translate complete calls. Keep the placeholders intact for Terms.Restore.
    private static readonly Regex EngageCall = new(
        @"^等\s*(DLTERM\d+X)\s*回来再开团(?:[，,。 ]+\s*(别追|不要追))?[。！!.]?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static string? LocalEngageCall(PreparedTermText prepared, Settings config)
    {
        if (prepared.Map.Count != 1 ||
            config.DisabledTermSources.Any(s => s.Length > 0 && prepared.Text.Contains(s,StringComparison.OrdinalIgnoreCase)))
            return null;
        var match = EngageCall.Match(prepared.Text.Trim());
        if (!match.Success || !prepared.Map.TryGetValue(match.Groups[1].Value, out var hero)) return null;
        return $"Wait for {hero} to get back before engaging." + (match.Groups[2].Success ? " Don't chase." : "");
    }

    private async Task<string> MyMemory(string text, string target, Settings config, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (config.ChatProvider != "mymemory" || store.Current.ChatProvider != "mymemory" || store.UseModelOnly(config))
            throw new InvalidOperationException("免费聊天服务已变更，请重新试译。");
        if (Encoding.UTF8.GetByteCount(text) > 500)
            throw new InvalidOperationException("MyMemory 每条最多 500 个 UTF-8 字节，请缩短消息后再试。");

        var language = target switch { "zh-Hans" => "zh-CN", "zh-Hant" => "zh-TW", "pt" => "pt-BR", _ => target };
        var epoch = Interlocked.Read(ref qualityEpoch);
        var previous = providerIssues.GetValueOrDefault("mymemory");
        // Public lookup only. Never submit contributions, identifiers, credentials or conversation history.
        var uri = "https://api.mymemory.translated.net/get?langpair=" +
                  Uri.EscapeDataString("autodetect|" + language) + "&q=" + Uri.EscapeDataString(text);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var delay = response.Headers.RetryAfter?.Delta ??
                (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(1);
            if (epoch == Interlocked.Read(ref qualityEpoch))
                cooldowns["mymemory"] = new(clock() + (long)Math.Max(1000, delay.TotalMilliseconds), MemoryStage, MemoryLimit, HttpStatusCode.TooManyRequests, LogReason.RateLimit);
            throw Failure(response.StatusCode,"mymemory", MemoryStage,epoch,MemoryLimit);
        }
        if (!response.IsSuccessStatusCode)
            throw Failure(response.StatusCode, "mymemory", MemoryStage, epoch,
                $"MyMemory 暂时无法翻译（HTTP {(int)response.StatusCode}），请稍后试译。");

        // The lookup API also returns application errors and quota warnings inside HTTP 200.
        // Neither service messages nor arbitrary server response text may be sent to game chat.
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if(root.ValueKind != JsonValueKind.Object) throw new JsonException();
            var status = root.TryGetProperty("responseStatus",out var code) ? code.ToString() : "";
            if(status=="429" || root.TryGetProperty("quotaFinished",out var quota) && quota.ValueKind==JsonValueKind.True)
            {
                if (epoch == Interlocked.Read(ref qualityEpoch))
                    cooldowns["mymemory"] = new(clock() + 60000, MemoryStage, MemoryLimit, HttpStatusCode.TooManyRequests, LogReason.RateLimit);
                throw Failure(HttpStatusCode.TooManyRequests, "mymemory", MemoryStage, epoch, MemoryLimit);
            }
            if(status!="200" ||
               !root.TryGetProperty("responseData",out var data) || data.ValueKind!=JsonValueKind.Object ||
               !data.TryGetProperty("translatedText",out var value) || value.ValueKind!=JsonValueKind.String)
                throw new JsonException();
            var translated = WebUtility.HtmlDecode(value.GetString()!).Trim();
            if(translated.Length is 0 or >2500 || translated.StartsWith('<') || translated.Any(char.IsControl) ||
               translated.StartsWith("PLEASE SELECT TWO DISTINCT LANGUAGES",StringComparison.OrdinalIgnoreCase) ||
               translated.StartsWith("MYMEMORY WARNING",StringComparison.OrdinalIgnoreCase) ||
               translated.StartsWith("INVALID LANGUAGE PAIR",StringComparison.OrdinalIgnoreCase) ||
               translated.StartsWith("NO QUERY SPECIFIED",StringComparison.OrdinalIgnoreCase))
                throw new JsonException();
            ClearIssue("mymemory",previous,epoch);
            return translated;
        }
        catch(JsonException)
        {
            throw Failure(response.StatusCode,"mymemory",MemoryStage,epoch,MemoryInvalid,LogReason.InvalidData);
        }
    }
}
