using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;
internal sealed class FastProviderBusyException : Exception;
public interface ITranslator {
    int TermRevision => 0;
    PreparedHeroChat? PrepareIncomingRosterChat(string text, Settings config, bool namesOnly,
        IReadOnlyCollection<string>? roster) => null;
    string? LocalIncoming(string text, Settings config) => null;
    string? LocalIncoming(string text, Settings config, PreparedHeroChat? prepared) => LocalIncoming(text,config);
    Task<string> Fast(string text, Settings config, CancellationToken ct);
    Task<string> Fast(string text, Settings config, CancellationToken ct, PreparedHeroChat? prepared) => Fast(text,config,ct);
    Task<string> Quality(string text, string[] context, Settings config, CancellationToken ct);
    Task<string> Quality(string text, string[] context, Settings config, CancellationToken ct, PreparedHeroChat? prepared) =>
        Quality(text,context,config,ct);
}
public sealed partial class Translators : ITranslator, IDisposable {
    private readonly ConfigStore store;private readonly Terms terms;private readonly HttpClient http;
    private readonly AsyncConcurrency fastSlots;private readonly PriorityConcurrency llmSlots;
    private readonly TranslationMemo sendMemo=new();
    private readonly TranslationMemo qualityMemo=new();private long qualityEpoch;
    private readonly object heroWarmupGate = new();
    private Task? heroWarmup;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,ProviderCooldown> cooldowns=new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,ProviderIssue> providerIssues=new();
    public ProviderIssue[] Issues=>providerIssues.Values.OrderBy(x=>x.Provider).ToArray();
    private readonly DiagnosticLog? log;
    private readonly Func<long> clock;
    private sealed record ProviderCooldown(long Until,string Stage,string Message,HttpStatusCode Status,LogReason Reason);
    public LlmTelemetry Telemetry {get;}
    public DeepSeekUsage Spend {get;}
    public Translators(ConfigStore store,Terms terms,HttpClient http,DiagnosticLog? log=null):this(store,terms,http,log,null){}
    internal Translators(ConfigStore store,Terms terms,HttpClient http,DiagnosticLog? log,Func<long>? clock){this.store=store;this.terms=terms;this.http=http;this.log=log;this.clock=clock??(()=>Environment.TickCount64);Telemetry=new(log);Spend=new(store,http);fastSlots=new(store.Current.FastConcurrency);llmSlots=new(store.Current.LlmConcurrency,store.Current.OutgoingEnabled&&store.Current.ReserveSendSlot);store.Changed+=UpdateLimits;}
    private void UpdateLimits(){CancelKeepAlive();fastSlots.SetLimit(store.Current.FastConcurrency);llmSlots.Configure(store.Current.LlmConcurrency,store.Current.OutgoingEnabled&&store.Current.ReserveSendSlot);Interlocked.Increment(ref qualityEpoch);qualityMemo.Clear();sendMemo.Clear();providerIssues.Clear();_ = WarmHeroCorrectionAsync();}

    // Called after the local listener starts, and when settings change. This is
    // strictly local: no translation request, message history, result cache or usage.
    internal Task WarmHeroCorrectionAsync()
    {
        var settings = store.Current;
        if (!settings.HeroNameCorrection) return Task.CompletedTask;
        lock (heroWarmupGate)
            return heroWarmup ??= Task.Run(() =>
            {
                try
                {
                    terms.WarmHeroIndex();
                    _ = LocalIncoming("蓝梦没大", settings);
                    _ = LocalIncoming("Yamto", settings);
                    _ = terms.PrepareHeroChat("微妲残血", enabled:true, chinese:false, bilingual:false, namesOnly:true);
                }
                catch (RegexMatchTimeoutException)
                {
                    // A timed-out synthetic example must not delay live messages.
                }
            });
    }
    public object Stats=>new{fast=fastSlots.Stats,llm=llmSlots.Stats,qualityCache=qualityMemo.Stats,recent=Telemetry.Recent};
    // A hotkey alone must never change the provider selected by the user.
    private void CheckCooldown(string provider){
        if(!cooldowns.TryGetValue(provider,out var cooldown))return;
        if(cooldown.Until<=clock()){
            if(cooldowns.TryRemove(new KeyValuePair<string,ProviderCooldown>(provider,cooldown)) &&
               provider=="bing" && cooldown.Reason==LogReason.Unauthorized)
                Interlocked.Exchange(ref bingRejections,0);
            return;
        }
        providerIssues[provider]=new(provider,cooldown.Stage,(int)cooldown.Status,cooldown.Reason.ToString(),DateTime.UtcNow);
        throw new ProviderRequestException(provider,cooldown.Stage,cooldown.Message,cooldown.Status,cooldown.Reason);
    }
    private async Task<IDisposable> EnterProvider(string provider,CancellationToken ct,bool priority=false,string? model=null){
        CheckCooldown(provider);var lease=provider=="llm"?await EnterRealLlm(ct,priority,model):await fastSlots.Enter(ct);
        try{ct.ThrowIfCancellationRequested();CheckCooldown(provider);return lease;}catch{lease.Dispose();throw;}
    }
    public void Dispose(){CancelKeepAlive();store.Changed-=UpdateLimits;qualityMemo.Dispose();sendMemo.Dispose();apiProbeGate.Dispose();}

    private const string BingUserAgent="Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/139.0.0.0 Safari/537.36";
    private const string BingUnavailable="Bing 免密钥翻译暂时拒绝请求。无需填写密钥或更改管理员权限。请稍后试译，或主动切换免费聊天服务。";
    private const string BingCooldownPaused="Bing 免密钥翻译连续拒绝请求，本地已暂停请求约 30 秒（非限流）。无需填写密钥或更改管理员权限，请稍后再试译，或主动切换免费聊天服务。";
    private const string RateLimitCooldown="服务限流冷却中，请稍后重试";
    private int bingRejections;
    private readonly SemaphoreSlim bingLock = new(1);
    private sealed record BingCredentials(string Key,string Token,string Ig,string Iid,Uri Origin,DateTime Until);
    private BingCredentials? bing;
    int ITranslator.TermRevision => terms.Revision;

    public string? LocalIncoming(string text, Settings config) => LocalIncoming(text,config,null);

    public string? LocalIncoming(string text, Settings config, PreparedHeroChat? prepared)
    {
        var language = TranslationLanguages.Incoming(config);
        if(store.UseModelOnly(config))return null;
        var exact = ExactIncoming(text, config, language);
        if(config.Mode=="smart" && exact==null && terms.Tactical(text,false,config) is string tactic){
            log?.Record("translation",LogKind.TacticalRoute,new(Stage:"tactic-in"));
            return tactic;
        }
        if (exact != null || !config.HeroNameCorrection) return exact;
        var chat = prepared?.Prepared.Revision == terms.Revision ? prepared :
            terms.TryPrepareCorrectedChat(text, language.ChineseGlossary, config.BilingualNames, namesOnly:true);
        return chat == null ? null : LocalCorrectedName(chat, config, language);
    }

    private PreparedHeroChat AddModelHint(PreparedHeroChat chat,string text,bool outgoing,Settings config)
    {
        // The guide is sent as a glossary field in the untrusted JSON payload.
        // Only the model result enters the display/send cache.
        if(!store.UseModelOnly(config) || text.Length>150)return chat;
        var language=outgoing ? TranslationLanguages.Outgoing(config) : TranslationLanguages.Incoming(config);
        string? suggestion=outgoing ? terms.ExactChatPhrase(text,language) : ExactIncoming(text,config,language);
        suggestion??=terms.Tactical(text,outgoing,config,hintOnly:true);
        if(string.IsNullOrWhiteSpace(suggestion) || suggestion==text || suggestion.Length>320)return chat;
        var hints=chat.Prepared.Hints;
        if(hints.Any(h=>string.Equals(h.Source,text,StringComparison.OrdinalIgnoreCase)))return chat;
        return chat with {Prepared=chat.Prepared with {Hints=[new Term(text,suggestion,"","phrase"),..hints]}};
    }

    private string? ExactIncoming(string text, Settings config, TranslationLanguage language)
    {
        var exact = language.Id == "en" ? terms.ExactChatPhrase(text, language) : null;
        exact ??= terms.ExactIncomingChat(text, config.BilingualNames, language.ChineseGlossary);
        return exact == null ? null : RenderIncoming(exact, text, config, language);
    }

    private PreparedHeroChat CurrentChat(string text, Settings config, bool chinese, bool namesOnly, bool correct,
        PreparedHeroChat? packetChat) => correct && packetChat?.Prepared.Revision == terms.Revision
            ? packetChat : terms.PrepareHeroChat(text, correct, chinese, config.BilingualNames, namesOnly);

    private PreparedHeroChat? PrepareRosterChat(string text, Settings config, bool chinese, bool namesOnly,
        IReadOnlyCollection<string>? roster)
    {
        if (!config.HeroNameCorrection || roster == null) return null;
        return terms.TryPrepareCorrectedChat(text, chinese, config.BilingualNames, namesOnly, roster);
    }

    public PreparedHeroChat? PrepareIncomingRosterChat(string text, Settings config, bool namesOnly,
        IReadOnlyCollection<string>? roster) => PrepareRosterChat(text, config,
            TranslationLanguages.Incoming(config).ChineseGlossary, namesOnly, roster);

    internal PreparedHeroChat? PrepareOutgoingRosterChat(string text, Settings config, IReadOnlyCollection<string>? roster) =>
        PrepareRosterChat(text, config, chinese:false, namesOnly:true, roster);

    private string? LocalCorrectedName(PreparedHeroChat chat, Settings config, TranslationLanguage language)
    {
        if (chat.Input.Corrections.Length == 0) return null;
        var local = TranslationPrompt.NameList(chat.Prepared, language.Id == "en");
        return local == null ? null : RenderIncoming(local, chat.Input.Text, config, language);
    }

    private string RenderIncoming(string translated, string source, Settings config, TranslationLanguage language) =>
        terms.RenderChineseStyle(translated, source, language.ChineseGlossary && config.ChineseNameStyle == "legacy");

    public Task<string> Fast(string text, Settings config, CancellationToken ct) => Fast(text,config,ct,false);
    public Task<string> Fast(string text, Settings config, CancellationToken ct, PreparedHeroChat? prepared) =>
        Fast(text,config,ct,false,prepared);
    internal async Task<string> Fast(string text, Settings config, CancellationToken ct, bool background,
        PreparedHeroChat? packetChat = null) {
        var language=TranslationLanguages.Incoming(config);
        if(store.UseModelOnly(config))throw new InvalidOperationException(ConfigStore.DisabledTranslator);
        if (!background && TranslationLanguages.SkipChineseIncoming(text, config)) return text;
        if ((!background||language.ChineseGlossary||language.Id=="en") && ExactIncoming(text,config,language) is string exact) return exact;
        var chat = CurrentChat(text, config, language.ChineseGlossary, namesOnly:false,
            correct:!background && config.HeroNameCorrection, packetChat);
        if (LocalCorrectedName(chat, config, language) is string local) return local;
        var protectedText = chat.Prepared;
        var target=TranslationLanguages.RequireServiceCode(language);
        var provider=background ? config.FastProvider : config.ChatProvider;
        if(!background && provider is "mymemory" or "bing" && language.ChineseGlossary &&
           TranslationPrompt.NameList(protectedText) is string glossary)
            return RenderIncoming(glossary,chat.Input.Text,config,language);
        if(provider=="mymemory" && terms.Tactical(text,false,config,hintOnly:true) is string localCall)return localCall;
        using var admission=background ? fastSlots.TryEnterBackground() ?? throw new FastProviderBusyException()
            : await EnterProvider(provider,ct);
        if(background){ct.ThrowIfCancellationRequested();CheckCooldown(config.FastProvider);}
        string result = await FastRequest(provider,protectedText.Text,config,ct,target);
        return RenderIncoming(Terms.Restore(result, protectedText.Map),chat.Input.Text,config,language);
    }
    private async Task<string> Azure(string text, Settings config, CancellationToken ct,string target="zh-Hans") {
        return (await AzureBatch([text],config,ct,target))[0];
    }
    private async Task<string[]> AzureBatch(string[] texts, Settings config, CancellationToken ct,string target) {
        var epoch=Interlocked.Read(ref qualityEpoch);var previous=providerIssues.GetValueOrDefault("azure");
        var key = store.Secret("azure"); if(key.Length == 0) throw new InvalidOperationException("未配置 Azure 密钥");
        using var req = new HttpRequestMessage(HttpMethod.Post,"https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to="+target);
        req.Headers.Add("Ocp-Apim-Subscription-Key",key);
        if(config.AzureRegion.Length>0) req.Headers.Add("Ocp-Apim-Subscription-Region", config.AzureRegion);
        req.Content = JsonContent.Create(texts.Select(text=>new {Text=text}).ToArray());
        using var res = await http.SendAsync(req,ct); await CheckApiResponse(res,"azure","azure-translate",epoch,ct);
        using var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if(json.RootElement.ValueKind!=JsonValueKind.Array||json.RootElement.GetArrayLength()!=texts.Length)
            throw new InvalidDataException("Unexpected Azure translation response count");
        var result=json.RootElement.EnumerateArray().Select(item=>item.GetProperty("translations")[0].GetProperty("text").GetString()??"").ToArray();
        ClearIssue("azure",previous,epoch);return result;
    }
    private async Task<BingCredentials> BingToken(CancellationToken ct,Uri? preferredOrigin=null,long epoch=-1){
        var cached=Volatile.Read(ref bing);
        if(cached!=null && cached.Until>DateTime.UtcNow&&(preferredOrigin==null||cached.Origin==preferredOrigin))return cached;
        await bingLock.WaitAsync(ct);
        try{
            cached=Volatile.Read(ref bing);
            if(cached!=null && cached.Until>DateTime.UtcNow&&(preferredOrigin==null||cached.Origin==preferredOrigin))return cached;
            var uri=new Uri((preferredOrigin?.AbsoluteUri.TrimEnd('/')??"https://www.bing.com")+"/translator?dlt="+DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            string html="";Uri? origin=null;var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(var hops=0;hops<=3;hops++){
                if(!visited.Add(uri.AbsoluteUri))throw Failure(HttpStatusCode.Redirect,"bing","bing-page",epoch,"Bing 官方页面跳转循环，请稍后重试或手动配置其他翻译服务");
                using var req=new HttpRequestMessage(HttpMethod.Get,uri);
                req.Headers.UserAgent.ParseAdd(BingUserAgent);
                req.Headers.CacheControl=new CacheControlHeaderValue{NoCache=true};
                using var page=await http.SendAsync(req,ct);
                if(IsRedirect(page.StatusCode)){
                    if(hops==3||!BingRedirect(uri,page.Headers.Location,false,out var next))throw Failure(page.StatusCode,"bing","bing-page",epoch,"Bing 网页入口返回 HTTP "+(int)page.StatusCode+" 跳转，未能进入支持的官方翻译页面；请在同一台电脑的 Bing 网页实际试译，或手动配置其他服务");
                    uri=next!;continue;
                }
                Check(page,"bing","bing-page",epoch);html=await page.Content.ReadAsStringAsync(ct);origin=new Uri(uri.GetLeftPart(UriPartial.Authority));break;
            }
            var helper=Regex.Match(html,@"params_AbusePreventionHelper\s*=\s*(\[[^\]]+\])",RegexOptions.None,TimeSpan.FromSeconds(1));
            var ig=Regex.Match(html,"IG:\"([^\"]+)\"",RegexOptions.None,TimeSpan.FromSeconds(1));
            var iidMatch=Regex.Match(html,@"data-iid=""([A-Za-z0-9._-]+)""",RegexOptions.None,TimeSpan.FromSeconds(1));
            var iid=iidMatch.Success?iidMatch.Groups[1].Value:"translator.5028.1";
            if(!helper.Success || !ig.Success)throw Failure(HttpStatusCode.OK,"bing","bing-page",epoch,"Bing 网页未返回可用翻译凭据，可能需要验证或网页协议已变化；请在网页实际试译，或手动配置其他服务",LogReason.InvalidData);
            try{
                using var data=JsonDocument.Parse(helper.Groups[1].Value);
                if(data.RootElement.ValueKind!=JsonValueKind.Array||data.RootElement.GetArrayLength()<2||data.RootElement[1].ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(data.RootElement[1].GetString()))throw new JsonException();
                cached=new(data.RootElement[0].ToString(),data.RootElement[1].GetString()!,ig.Groups[1].Value,iid,origin!,DateTime.UtcNow.AddMinutes(10));
            }catch(JsonException){throw Failure(HttpStatusCode.OK,"bing","bing-page",epoch,"Bing 网页翻译凭据格式已变化，请在网页实际试译，或手动配置其他服务",LogReason.InvalidData);}
            Volatile.Write(ref bing,cached);return cached;
        }finally{bingLock.Release();}
    }
    private async Task<string> Bing(string text,CancellationToken ct,string target="zh-Hans"){
        var epoch=Interlocked.Read(ref qualityEpoch);var previous=providerIssues.GetValueOrDefault("bing");
        var credentials=await BingToken(ct,epoch:epoch);
        // Only credential refresh is serialized. Independent translation POSTs run concurrently.
        for(var attempt=0;attempt<2;attempt++){
        using var request=new HttpRequestMessage(HttpMethod.Post,new Uri(credentials.Origin,"/ttranslatev3?isVertical=1&IG="+Uri.EscapeDataString(credentials.Ig)+"&IID="+Uri.EscapeDataString(credentials.Iid)));
        request.Headers.UserAgent.ParseAdd(BingUserAgent);
        request.Headers.Referrer=new Uri(credentials.Origin,"/translator");request.Headers.Add("Origin",credentials.Origin.GetLeftPart(UriPartial.Authority));
        request.Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"fromLang","auto-detect"},{"to",target},{"text",text},{"token",credentials.Token},{"key",credentials.Key}});
        using var response=await http.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode && response.StatusCode!=HttpStatusCode.TooManyRequests)Interlocked.CompareExchange(ref bing,null,credentials);
        if(IsRedirect(response.StatusCode)){
            if(attempt==0&&BingRedirect(request.RequestUri!,response.Headers.Location,true,out var next)){
                // Never replay a token/POST at Location or turn the POST into a GET.
                // Fetch fresh page credentials at the validated official origin first.
                credentials=await BingToken(ct,new Uri(next!.GetLeftPart(UriPartial.Authority)),epoch);continue;
            }
            throw Failure(response.StatusCode,"bing","bing-translate",epoch,"Bing 翻译接口返回 HTTP "+(int)response.StatusCode+" 跳转；网页可打开不代表免密钥接口可用。请在网页实际试译，检查是否要求验证，或手动配置其他服务");
        }
        Check(response,"bing","bing-translate",epoch);
        string result;
        try{
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));var root=json.RootElement;
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()==0||root[0].ValueKind!=JsonValueKind.Object||!root[0].TryGetProperty("translations",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()==0||list[0].ValueKind!=JsonValueKind.Object||!list[0].TryGetProperty("text",out var value)||value.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(value.GetString()))throw new JsonException();
            result=value.GetString()!;
        }catch(JsonException){Interlocked.CompareExchange(ref bing,null,credentials);throw Failure(response.StatusCode,"bing","bing-translate",epoch,"Bing 返回了非翻译内容，可能是验证页面、限流或网页协议变化；请在网页实际试译，或手动配置其他服务",LogReason.InvalidData);}
        Interlocked.Exchange(ref bingRejections,0);
        ClearIssue("bing",previous,epoch);return result;
        }
        throw new InvalidOperationException("Bing 跳转重试未完成");
    }
    public static bool IsRedirect(HttpStatusCode code)=>(int)code is 301 or 302 or 303 or 307 or 308;
    public static bool BingRedirect(Uri source,Uri? location,bool translation,out Uri? destination){
        destination=null;if(location==null)return false;
        try{var uri=location.IsAbsoluteUri?location:new Uri(source,location);var path=uri.AbsolutePath.TrimEnd('/');
            if(uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0||uri.Fragment.Length!=0||uri.Host is not ("www.bing.com" or "cn.bing.com" or "bing.com")||!(path.Equals("/translator",StringComparison.OrdinalIgnoreCase)||translation&&path.Equals("/ttranslatev3",StringComparison.OrdinalIgnoreCase)))return false;
            destination=uri;return true;
        }catch(UriFormatException){return false;}
    }
    private ProviderRequestException Failure(HttpStatusCode status,string provider,string stage,long epoch,string? message=null,LogReason? reasonOverride=null){
        var reason=reasonOverride??(IsRedirect(status)?LogReason.ServiceRedirect:status==HttpStatusCode.TooManyRequests?LogReason.RateLimit:status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden?LogReason.Unauthorized:LogReason.Network);
        if(epoch<0||epoch==Interlocked.Read(ref qualityEpoch))providerIssues[provider]=new(provider,stage,(int)status,reason.ToString(),DateTime.UtcNow);
        return new(provider,stage,message??(IsRedirect(status)?"翻译 API 返回 HTTP "+(int)status+" 跳转，请核对接口 BaseURL，不能填写登录页或控制台地址":status switch{HttpStatusCode.TooManyRequests=>"服务限流，请稍后重试",HttpStatusCode.Unauthorized=>"密钥无效或已过期",HttpStatusCode.Forbidden=>"服务拒绝访问",_=>"翻译服务 HTTP "+(int)status}),status,reason);
    }
    private void ClearIssue(string provider,ProviderIssue? previous,long epoch){if(previous!=null&&epoch==Interlocked.Read(ref qualityEpoch))providerIssues.TryRemove(new KeyValuePair<string,ProviderIssue>(provider,previous));}
    private string MemoKey(string direction,PreparedHeroChat chat,string[] context,Settings config,bool heroNameCorrection) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new{direction,config.ModelOnly,text=chat.Input.Text,chat.Prepared,context,outgoingTone=direction=="en"?config.OutgoingTone:"none",customTone=direction=="en"&&config.OutgoingTone=="custom"?config.OutgoingCustomTone:"",incomingTone=direction=="zh"?config.IncomingTone:"none",incomingCustomTone=direction=="zh"&&config.IncomingTone=="custom"?config.IncomingCustomTone:"",config.LlmBaseUrl,effectiveModel=LlmProfiles.Effective(config,direction=="en").Model,effectiveThinking=LlmProfiles.Effective(config,direction=="en").LlmThinkingEnabled,config.Model,config.LlmMaxTokens,config.LlmThinkingEnabled,config.LlmThinkingApi,config.LlmStreaming,config.BilingualNames,config.ChineseNameStyle,config.LlmTimeoutSeconds,incoming=TranslationLanguages.Incoming(config),outgoing=TranslationLanguages.Outgoing(config),heroNameCorrection,epoch=Interlocked.Read(ref qualityEpoch)}))));
    public Task<string> Quality(string text,string[] context,Settings config,CancellationToken ct) =>
        Quality(text,context,config,ct,"incoming");
    public Task<string> Quality(string text,string[] context,Settings config,CancellationToken ct,PreparedHeroChat? prepared) =>
        Quality(text,context,config,ct,"incoming",packetChat:prepared);
    internal async Task<string> Quality(string text,string[] context,Settings config,CancellationToken ct,string category,
        Action<string>? onPartial=null,PreparedHeroChat? packetChat=null) {
        if (category != "voice" && TranslationLanguages.SkipChineseIncoming(text, config)) return text;
        using var receipt=Spend.Begin(category);
        var language=TranslationLanguages.Incoming(config);
        var exact=store.UseModelOnly(config)?null:ExactIncoming(text,config,language);
        if(exact!=null){receipt.CompletedWithoutCharge();return exact;}
        var correct=category=="incoming"&&config.HeroNameCorrection;
        var prepareStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var chat=CurrentChat(text,config,language.ChineseGlossary,namesOnly:true,correct,packetChat);
        if(!store.UseModelOnly(config) && LocalCorrectedName(chat,config,language) is string local){receipt.CompletedWithoutCharge();return local;}
        // Last check for aliases resolved only by a personal or roster-specific term.
        // Keep pure English names eligible for a Chinese translation.
        if(category=="incoming" && config.IncomingSkipChinese && language.ChineseGlossary &&
           chat.Prepared.Map.Count>0 && text.EnumerateRunes().Any(TranslationLanguages.Han)){
            var localized=Terms.Restore(chat.Prepared.Text,chat.Prepared.Map.ToDictionary(p=>p.Key,p=>p.Value.Split('（')[0]));
            if(TranslationLanguages.SkipChineseIncoming(localized,config)){
                receipt.CompletedWithoutCharge();return text;
            }
        }
        if(store.UseModelOnly(config) && category=="incoming")chat=WithMessageHints(AddModelHint(chat,text,false,config),config,false);
        if(store.LlmSecretFor(config).Length==0)throw new InvalidOperationException("未配置大模型密钥");
        var result=await qualityMemo.Get(MemoKey("zh",chat,context,config,correct),TimeSpan.FromSeconds(config.LlmTimeoutSeconds),
            (token,publish)=>QualityUncached(chat.Input.Text,context,config,language,chat.Prepared,prepareStarted,token,config.LlmStreaming?publish:null),ct,onPartial);
        receipt.CompletedWithoutCharge();
        return result;
    }
    private async Task<string> QualityUncached(string text, string[] context, Settings config,
        TranslationLanguage language,PreparedTermText protectedText,long prepareStarted,CancellationToken ct,Action<string>? onPartial) {
        var epoch=Interlocked.Read(ref qualityEpoch);var previous=providerIssues.GetValueOrDefault("llm");
        var key = store.LlmSecretFor(config); if(key.Length == 0) throw new InvalidOperationException("未配置大模型密钥");
        var names=protectedText.Map.ToDictionary(x=>x.Key,x=>x.Value.Split('（')[0]);
        var current=Terms.Restore(protectedText.Text,names);
        // Preserve the distinction between starting an objective and delivering its final hit.
        current=Regex.Replace(current,@"\bfinish(?: off)? (?:the )?(?:mid )?boss\b","land the killing blow on the boss",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(50));
        var endpoint = ApiConfigurationDiagnostics.ChatEndpoint(config.LlmBaseUrl);
        using var req = new HttpRequestMessage(HttpMethod.Post,endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer",key);
        // This JSON is text seen by the model. Keep Chinese readable, rather than asking the model to decode \u escapes.
        var modelInput=TranslationPrompt.Build(current,names.Values,protectedText.Hints,language,context,IncomingStyle.Preference(config),config.DisabledTermSources);
        var effective=LlmProfiles.Effective(config,false);
        var trace=Telemetry.Begin(effective,false,context.Length);Timing("term-prepare",prepareStarted,modelInput.Length,false,trace.Id);
        try{using var admission=await EnterQualityTimed(ct,modelInput.Length,false,trace.Id,effective.Model);
            req.Content=LlmRequestOptions.Create(effective,IncomingStyle.SystemPrompt(config,language.ChineseGlossary),modelInput);
            var textResult=await ReadCompletion(req,epoch,trace,ct,modelInput.Length,onPartial:onPartial);
            var result=RenderIncoming(NormalizeNames(textResult,protectedText.Map,language.ServiceCode),text,config,language);trace.Finish("done");ClearIssue("llm",previous,epoch);return result;
        }catch(OperationCanceledException){trace.Finish("cancelled");throw;}catch{trace.Finish("failed");throw;}
    }
    private static string NormalizeNames(string text,Dictionary<string,string> names,string? targetCode=null){try{return Terms.NormalizeQualityNames(text,names,targetCode);}catch(InvalidDataException){throw new TranslationOutputException(TranslationOutputFailure.NamesMissing);}}
    public Task<string> TranslateOutgoing(string text,Settings config,bool forceFast,CancellationToken ct)=>TranslateOutgoing(text,[],config,forceFast,ct);
    public Task<string> TranslateOutgoing(string text,string[] context,Settings config,bool forceFast,CancellationToken ct) =>
        TranslateOutgoing(text,context,config,forceFast,ct,null);
    internal async Task<string> TranslateOutgoing(string text,string[] context,Settings config,bool forceFast,CancellationToken ct,
        PreparedHeroChat? packetChat,TermSelection? selection=null) {
        ct.ThrowIfCancellationRequested();
        if(store.UseModelOnly(config)){
            if(forceFast)throw new InvalidOperationException(ConfigStore.DisabledTranslator);
            config=store.Routes(config);
        }
        if (!store.UseModelOnly(config) && terms.ExactChatPhrase(text, TranslationLanguages.Outgoing(config)) is string local && selection?.Disabled(local)!=true)
            return OutgoingStyle.ApplyCase(local, config);
        ct.ThrowIfCancellationRequested();
        if(config.Mode=="smart" && forceFast && selection==null && terms.Tactical(text,true,config) is string command){
            log?.Record("translation",LogKind.TacticalRoute,new(Stage:"tactic-out"));
            return OutgoingStyle.ApplyCase(command,config);
        }
        using var receipt=Spend.Begin("outgoing");
        var result=await TranslateOutgoingRaw(text,context,config,forceFast,ct,packetChat,selection);
        if(!forceFast&&(config.OutgoingMode=="quality"||config.OutgoingMode=="auto"&&store.Secret("llm").Length>0))receipt.CompletedWithoutCharge();
        return OutgoingStyle.ApplyCase(result,config);
    }
    private Task<string> TranslateOutgoingRaw(string text,string[] context,Settings config,bool forceFast,CancellationToken ct,
        PreparedHeroChat? packetChat,TermSelection? selection) {
        context=config.OutgoingUseContext?context.TakeLast(config.OutgoingContextCount).Where(x=>x.Length<=1024).ToArray():[];
        ct.ThrowIfCancellationRequested();
        var prepareStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var timingToken=TimingToken();
        var chat=selection==null ? CurrentChat(text,config,chinese:false,namesOnly:true,correct:config.HeroNameCorrection,packetChat)
            : terms.PrepareSelected(text,config.HeroNameCorrection,packetChat,selection);
        if(store.UseModelOnly(config)){
            if(selection==null)chat=AddModelHint(chat,text,true,config);
            chat=WithMessageHints(chat,config,true,selection);
        }
        var prepared=chat.Prepared;
        var namesOnly=TranslationPrompt.NameList(prepared,TranslationLanguages.Outgoing(config).Id=="en");
        if(!store.UseModelOnly(config) && namesOnly!=null){Timing("names-local",prepareStarted,prepared.Map.Count,true,timingToken);return Task.FromResult(namesOnly);}
        var quality=!forceFast&&(config.OutgoingMode=="quality"||(config.OutgoingMode=="auto"&&store.Secret("llm").Length>0));
        if(!quality && config.ChatProvider=="mymemory"){
            if(selection==null && terms.Tactical(text,true,config,hintOnly:true) is string localCall)
                return Task.FromResult(localCall);
            if(TranslationLanguages.Outgoing(config).Id=="en" && LocalEngageCall(prepared,config) is string engage)
                return Task.FromResult(engage);
        }
        if(!quality && selection==null && ((config.Mode=="smart" && forceFast) || config.ChatProvider=="mymemory")) {
            var key="fast-send/"+config.ChatProvider+"/"+terms.Revision+"/"+MemoKey("en",chat,[],config,config.HeroNameCorrection);
            return sendMemo.Get(key,TimeSpan.FromSeconds(config.FastTimeoutSeconds),
                token=>TranslateOutgoingUncached(text,[],config,true,token,prepared,prepareStarted,timingToken),ct);
        }
        if(!quality)return TranslateOutgoingUncached(text,context,config,true,ct,prepared,prepareStarted,timingToken);
        if(store.LlmSecretFor(config).Length==0)throw new InvalidOperationException("未配置大模型密钥");
        return qualityMemo.Get(MemoKey("en",chat,context,config,config.HeroNameCorrection),TimeSpan.FromSeconds(config.LlmTimeoutSeconds),token=>TranslateOutgoingUncached(text,context,config,false,token,prepared,prepareStarted,timingToken),ct);
    }
    private async Task<string> TranslateOutgoingUncached(string text,string[] context,Settings config,bool forceFast,CancellationToken ct,PreparedTermText protectedText,long prepareStarted,string? timingToken) {
        var epoch=Interlocked.Read(ref qualityEpoch);var previous=providerIssues.GetValueOrDefault("llm");
        var language=TranslationLanguages.Outgoing(config);
        var source=Terms.Restore(protectedText.Text,protectedText.Map);
        var quality=!forceFast && (config.OutgoingMode=="quality" || (config.OutgoingMode=="auto" && store.Secret("llm").Length>0));
        if(!quality){
            using var fastAdmission=await EnterProvider(config.ChatProvider,ct,true);
            var target=TranslationLanguages.RequireServiceCode(language);
            var translated=await FastRequest(config.ChatProvider,protectedText.Text,config,ct,target);
            return Terms.Restore(translated,protectedText.Map);
        }
        var key=store.LlmSecretFor(config);if(key.Length==0)throw new InvalidOperationException("未配置大模型密钥");
        var endpoint=ApiConfigurationDiagnostics.ChatEndpoint(config.LlmBaseUrl);
        var body=TranslationPrompt.Build(source,protectedText.Map.Values,protectedText.Hints,language,context.Length>0?context:null,config.OutgoingTone=="custom"?config.OutgoingCustomTone:null,config.DisabledTermSources);
        var effective=LlmProfiles.Effective(config,true);
        // Share the existing single retry budget with missing-name repair.
        var echo=false;
        for(var attempt=0;attempt<2;attempt++){
            var trace=Telemetry.Begin(effective,true,context.Length);
            if(attempt==0)Timing("term-prepare",prepareStarted,body.Length,true,trace.Id);
            else log?.Record("translation",LogKind.TranslationTiming,new(Token:trace.Id,Stage:echo?"provider-retry":"names-repair",Provider:"quality",Count:1,Flag:true));
            using var req=new HttpRequestMessage(HttpMethod.Post,endpoint);req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
            try{using var admission=await EnterQualityTimed(ct,body.Length,true,trace.Id,effective.Model);
                var system=OutgoingStyle.SystemPrompt(config)+
                    TacticalIntent.Instructions(protectedText.Hints)+(attempt==0?"":echo?" The prior reply copied the Chinese input. Translate the entire call into English. Keep requiredNames verbatim.":" A prior attempt omitted a required name. Translate the original current again and include every requiredNames entry verbatim. Do not replace names with pronouns, synonyms, or a different item. Do not add facts.");
                req.Content=LlmRequestOptions.Create(effective,system,body);
                var reply=await ReadCompletion(req,epoch,trace,ct,body.Length);
                string result;
                try{result=terms.NormalizeOutgoingQualityNames(reply,protectedText.Map,language.ServiceCode);}
                catch(InvalidDataException){throw new TranslationOutputException(TranslationOutputFailure.NamesMissing);}
                if(ChatOutput.EnglishTarget(language) && !ChatOutput.LooksEnglish(text,result)){
                    // Only the original verbatim-copy case may consume a repair request.
                    // Do not retry arbitrary bad output, or let it enter TranslationMemo.
                    if(attempt!=0 || reply.Trim()!=source.Trim() || !source.Any(c=>c is >= '\u3400' and <= '\u9fff'))
                        throw new TranslationOutputException(TranslationOutputFailure.Untranslated);
                    ct.ThrowIfCancellationRequested();
                    echo=true;
                    trace.Finish("failed");
                    continue;
                }
                trace.Finish("done");ClearIssue("llm",previous,epoch);return result;
            }catch(TranslationOutputException ex) when(ex.Reason==LogReason.NameMismatch&&attempt==0&&!ct.IsCancellationRequested){trace.Finish("failed");}
            catch(OperationCanceledException){trace.Finish("cancelled");throw;}catch{trace.Finish("failed");throw;}
        }
        throw new TranslationOutputException(TranslationOutputFailure.NamesMissing);
    }
    private void Check(HttpResponseMessage response,string provider,string stage="provider-request",long epoch=-1) {
        var currentEpoch=epoch<0||epoch==Interlocked.Read(ref qualityEpoch);
        if(provider=="bing" && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden){
            // Do not replay denied submissions. Pause after repeated refusals, then let the next normal request test recovery.
            if(currentEpoch && Interlocked.Increment(ref bingRejections)>=2)
                cooldowns["bing"]=new(clock()+30000,stage,BingCooldownPaused,response.StatusCode,LogReason.Unauthorized);
            throw Failure(response.StatusCode,provider,stage,epoch,BingUnavailable);
        }
        if(response.StatusCode==HttpStatusCode.TooManyRequests){
            if(currentEpoch){
                var retry=response.Headers.RetryAfter;var delay=retry?.Delta??(retry?.Date-DateTimeOffset.UtcNow)??TimeSpan.FromSeconds(30);
                var until=clock()+(long)Math.Max(1000,delay.TotalMilliseconds);
                var next=new ProviderCooldown(until,stage,RateLimitCooldown,HttpStatusCode.TooManyRequests,LogReason.RateLimit);
                cooldowns.AddOrUpdate(provider,next,(_,old)=>old.Until>until?old:next);
            }
        }
        if(response.IsSuccessStatusCode) return;
        throw Failure(response.StatusCode,provider,stage,epoch);
    }
}
