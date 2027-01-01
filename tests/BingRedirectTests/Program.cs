using DeadlockTranslate;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

int passed=0;void Check(bool value,string label){if(!value)throw new Exception(label);passed++;Console.WriteLine("PASS "+label);}
var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));var folder=Path.Combine(root,"artifacts","bing-redirect-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
ConfigStore Config(string name){var config=new ConfigStore(Path.Combine(folder,name));config.Save(config.Current with{FastProvider="bing",Mode="fast",FastConcurrency=4,OutgoingMode="fast",IncomingTargetLanguage="en"});return config;}
var terms=new Terms(folder,Path.Combine(root,"src/Bridge/data/terms.json"));
if(terms.All.Length==0)terms.Save([new Term("Haze","岚梦","Haze","name",Ambiguous:false,LegacyTarget:"暗影"),new Term("нет ульты","没大招","","phrase"),new Term("отходим","撤退","","phrase")]);
var source=new Uri("https://www.bing.com/translator");
Check(Translators.BingRedirect(source,new Uri("https://cn.bing.com/translator?market=zh-CN"),false,out var selected)&&selected!.Host=="cn.bing.com","official regional HTTPS page accepted");
Check(Translators.BingRedirect(source,new Uri("/translator?market=en",UriKind.Relative),false,out _),"relative official page redirect accepted");
foreach(var bad in new[]{"http://www.bing.com/translator","https://www.bing.com:444/translator","https://user:secret@www.bing.com/translator","https://www.bing.com/translator#fragment","https://www.bing.com.evil.test/translator","https://evil.test/translator","https://www.bing.com/challenge","https://login.live.com/translator","https://www.bing.com/translator/extra","https://127.0.0.1/translator"})Check(!Translators.BingRedirect(source,new Uri(bad),false,out _),"unsafe/nontranslation redirect blocked "+new Uri(bad).Host+new Uri(bad).AbsolutePath);
Check(!Translators.BingRedirect(source,new Uri("https://www.bing.com/ttranslatev3"),false,out _),"page credential request cannot be redirected to the POST endpoint");
Check(!Translators.IsRedirect(HttpStatusCode.UseProxy),"HTTP proxy instruction is not treated as localization");
static HttpResponseMessage Redirect(string url,HttpStatusCode code=HttpStatusCode.Redirect){var result=new HttpResponseMessage(code);result.Headers.Location=new Uri(url,UriKind.RelativeOrAbsolute);return result;}
static HttpResponseMessage Token(string id)=>new(HttpStatusCode.OK){Content=new StringContent("params_AbusePreventionHelper = [\"123\",\"token-"+id+"\"]; IG:\"ig-"+id+"\"")};
static HttpResponseMessage Translation()=>new(HttpStatusCode.OK){Content=JsonContent.Create(new[]{new{translations=new[]{new{text="fixture translated text"}}}})};
async Task<ProviderRequestException> Fail(Func<Task<string>> action){try{await action();}catch(ProviderRequestException ex){return ex;}throw new Exception("Expected structured provider failure");}

var config=Config("page");var posts=0;
using(var http=new HttpClient(new Mock(async(req,ct)=>{
 if(req.Method==HttpMethod.Get)return req.RequestUri!.Host=="www.bing.com"?Redirect("https://cn.bing.com/translator?market=zh"):Token("cn");
 posts++;Check(req.RequestUri!.Host=="cn.bing.com"&&req.Headers.Referrer!.Host=="cn.bing.com"&&req.Headers.GetValues("Origin").Single()=="https://cn.bing.com","POST origin and referrer follow the actual token page");
 Check((await req.Content!.ReadAsStringAsync(ct)).Contains("token-cn"),"regional page token is used at its own origin");return Translation();
})))using(var service=new Translators(config,terms,http)){
 Check(await service.Fast("synthetic regional sentence",config.Current,CancellationToken.None)=="fixture translated text"&&posts==1,"302 page localization succeeds without duplicate translation POSTs");
}

config=Config("post");var seenPosts=new List<(string Host,string Body)>();var gets=0;
using(var http=new HttpClient(new Mock(async(req,ct)=>{
 if(req.Method==HttpMethod.Get){gets++;return Token(req.RequestUri!.Host=="www.bing.com"?"www":"cn");}
 seenPosts.Add((req.RequestUri!.Host,await req.Content!.ReadAsStringAsync(ct)));
 return seenPosts.Count==1?Redirect("https://cn.bing.com/ttranslatev3?token=DO_NOT_FORWARD"):Translation();
})))using(var service=new Translators(config,terms,http)){
 await service.TranslateOutgoing("synthetic send message",config.Current,true,CancellationToken.None);
 Check(gets==2&&seenPosts.Count==2&&seenPosts[1].Host=="cn.bing.com","POST localization gets a fresh official page before one retry");
 Check(seenPosts[1].Body.Contains("token-cn")&&!seenPosts[1].Body.Contains("token-www")&&!seenPosts[1].Body.Contains("DO_NOT_FORWARD"),"old token and redirect query are never replayed at the new origin");
 Check(service.Issues.Length==0,"successfully handled localization does not raise a service fault");
}

config=Config("blocked");var requests=0;var recovered=false;
using(var http=new HttpClient(new Mock((req,ct)=>{requests++;return Task.FromResult(req.Method==HttpMethod.Get?Token("www"):recovered?Translation():Redirect("https://evil.test/login?text=PRIVATE_CHAT"));})))using(var service=new Translators(config,terms,http)){
 var failure=await Fail(()=>service.Fast("PRIVATE_CHAT",config.Current,CancellationToken.None));
 Check(requests==2&&failure.Reason==LogReason.ServiceRedirect&&failure.Stage=="bing-translate","untrusted POST redirect stops before contacting its target");
 Check(!failure.Message.Contains("PRIVATE_CHAT")&&!JsonSerializer.Serialize(service.Issues).Contains("PRIVATE_CHAT")&&!JsonSerializer.Serialize(service.Issues).Contains("evil.test"),"service diagnostics omit chat and redirect URLs");
 Check(service.Issues.Single().HttpStatus==302&&service.Issues.Single().Stage=="bing-translate","redirect status and request phase are retained");
 recovered=true;await service.Fast("recovery synthetic sentence",config.Current,CancellationToken.None);Check(service.Issues.Length==0,"successful network translation clears the previous provider warning");
}

config=Config("loop");requests=0;
using(var http=new HttpClient(new Mock((req,ct)=>{requests++;return Task.FromResult(Redirect("https://www.bing.com/translator?hop="+requests));})))using(var service=new Translators(config,terms,http)){
 var failure=await Fail(()=>service.Fast("bounded synthetic sentence",config.Current,CancellationToken.None));Check(requests==4&&failure.Stage=="bing-page","official page redirect chain is bounded to three hops");
}

config=Config("post-loop");posts=0;
using(var http=new HttpClient(new Mock((req,ct)=>{if(req.Method==HttpMethod.Get)return Task.FromResult(Token("www"));posts++;return Task.FromResult(Redirect("https://www.bing.com/ttranslatev3"));})))using(var service=new Translators(config,terms,http)){
 await Fail(()=>service.Fast("bounded post sentence",config.Current,CancellationToken.None));Check(posts==2,"translation POST refresh/retry is limited to once");
}

config=Config("cancel");var cancelMode=true;
using(var http=new HttpClient(new Mock(async(req,ct)=>{
 if(cancelMode){if(req.RequestUri!.Host=="www.bing.com")return Redirect("https://cn.bing.com/translator");await Task.Delay(Timeout.Infinite,ct);}
 return req.Method==HttpMethod.Get?Token("www"):Translation();
})))using(var service=new Translators(config,terms,http)){
 using var cancel=new CancellationTokenSource(60);try{await service.Fast("cancelled synthetic sentence",config.Current,cancel.Token);throw new Exception("Expected cancellation");}catch(OperationCanceledException){Check(true,"redirect credential requests honor the translation cancellation deadline");}
 cancelMode=false;await service.Fast("after cancelled sentence",config.Current,CancellationToken.None);Check(true,"cancellation releases credential and concurrency locks");
}

config=Config("llm");config.Save(config.Current with{LlmBaseUrl="https://llm.example.test/v1",LlmKey="fixture-key-only",Model="fixture-model"});requests=0;
using(var http=new HttpClient(new Mock((req,ct)=>{requests++;return Task.FromResult(Redirect("https://www.bing.com/translator"));})))using(var service=new Translators(config,terms,http)){
 var failure=await Fail(()=>service.Quality("LLM synthetic sentence",[],config.Current,CancellationToken.None));Check(requests==1&&failure.Provider=="llm"&&failure.Stage=="llm-translate","LLM bearer request does not share Bing's redirect exception");
 Check(failure.Message.Contains("BaseURL")&&!failure.Message.Contains("fixture-key"),"LLM redirect gives a safe endpoint correction hint");
}

config=Config("late");var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using(var http=new HttpClient(new Mock(async(req,ct)=>{
 if(req.Method==HttpMethod.Get)return Token("www");var body=await req.Content!.ReadAsStringAsync(ct);
 if(body.Contains("slow")){started.TrySetResult();await release.Task.WaitAsync(ct);return Translation();}
 return body.Contains("fail")?Redirect("https://evil.test/login"):Translation();
})))using(var service=new Translators(config,terms,http)){
 var older=service.Fast("slow synthetic sentence",config.Current,CancellationToken.None);await started.Task;
 await Fail(()=>service.Fast("fail synthetic sentence",config.Current,CancellationToken.None));release.TrySetResult();await older;
 Check(service.Issues.Length==1,"older in-flight success cannot hide a newer provider failure");
 await service.Fast("new healthy synthetic sentence",config.Current,CancellationToken.None);Check(service.Issues.Length==0,"a later successful probe clears the matching failure");
}

config=Config("audit");await using(var log=new DiagnosticLog(Path.Combine(folder,"audit-log")))using(var http=new HttpClient(new Mock((req,ct)=>Task.FromResult(req.Method==HttpMethod.Get?Token("www"):Redirect("https://evil.test/login?token=PRIVATE_TOKEN")))))using(var service=new Translators(config,terms,http))await using(var engine=new JobEngine(config,service,log)){
 engine.Exchange("private-session",[new("private-id","PRIVATE_CHAT")],[]);for(int i=0;i<100&&!engine.Exchange("private-session",[],["private-id"])[0].Done;i++)await Task.Delay(10);
 await log.FlushAsync();var logs=string.Join('\n',(await log.SnapshotAsync()).Select(System.Text.Encoding.UTF8.GetString));
 Check(logs.Contains("bing-translate")&&logs.Contains("httpStatus\":302")&&logs.Contains("ProviderRequestException"),"real job failure log preserves service, phase and HTTP status");
 Check(!logs.Contains("PRIVATE_CHAT")&&!logs.Contains("PRIVATE_TOKEN")&&!logs.Contains("evil.test")&&!logs.Contains("token-www"),"failure log contains no body, token or location header");
}
config=Config("epoch");started=new(TaskCreationOptions.RunContinuationsAsynchronously);release=new(TaskCreationOptions.RunContinuationsAsynchronously);
using(var http=new HttpClient(new Mock(async(req,ct)=>{if(req.Method==HttpMethod.Get)return Token("www");started.TrySetResult();await release.Task.WaitAsync(ct);return Redirect("https://evil.test/login");})))using(var service=new Translators(config,terms,http)){
 var stale=service.Fast("old settings synthetic sentence",config.Current,CancellationToken.None);await started.Task;config.Save(config.Current with{FastProvider="azure"});release.TrySetResult();await Fail(()=>stale);Check(service.Issues.Length==0,"old configuration responses cannot publish a new current-service warning");
}
config=Config("html-page");using(var http=new HttpClient(new Mock((req,ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("<html>verification</html>")}))))using(var service=new Translators(config,terms,http)){
 var failure=await Fail(()=>service.Fast("html page synthetic sentence",config.Current,CancellationToken.None));Check(failure.Reason==LogReason.InvalidData&&failure.Stage=="bing-page","a browser-readable page without credentials has a clear protocol/verification diagnosis");
}
config=Config("html-post");using(var http=new HttpClient(new Mock((req,ct)=>Task.FromResult(req.Method==HttpMethod.Get?Token("www"):new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("<html>verification</html>")}))))using(var service=new Translators(config,terms,http)){
 var failure=await Fail(()=>service.Fast("html post synthetic sentence",config.Current,CancellationToken.None));Check(failure.Reason==LogReason.InvalidData&&service.Issues.Single().Stage=="bing-translate","HTTP 200 HTML is not mistaken for a successful translation");
}
config=Config("bing-denied");posts=0;
using(var http=new HttpClient(new Mock((req,ct)=>{
 if(req.Method==HttpMethod.Get)return Task.FromResult(Token("www"));
 posts++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
})))using(var service=new Translators(config,terms,http)){
 foreach(var n in Enumerable.Range(1,3)){
  var refusal=await Fail(()=>service.Fast("prueba de traduccion "+n,config.Current,CancellationToken.None));
  Check(refusal.Provider=="bing" && refusal.Stage=="bing-translate" && refusal.Reason==LogReason.Unauthorized && refusal.Message.Contains("无需填写"),"Bing rejection is not an API key prompt");
 }
 Check(posts==2 && !config.Current.MyMemoryChat,"Bing pauses after two refusals without cross-provider replay");
}

config=Config("bing-ua-iid");var seenUas=new List<string>();var seenPostUrl="";
using(var http=new HttpClient(new Mock((req,ct)=>{
 seenUas.Add(req.Headers.UserAgent.ToString());
 if(req.Method==HttpMethod.Get)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("<div data-iid=\"translator.5023\"></div>params_AbusePreventionHelper = [\"123\",\"token-iid\"]; IG:\"ig-iid\"")});
 seenPostUrl=req.RequestUri!.ToString();
 return Task.FromResult(Translation());
})))using(var service=new Translators(config,terms,http)){
 await service.Fast("ordinary synthetic sentence",config.Current,CancellationToken.None);
 Check(seenUas.Count==2 && seenUas.All(ua=>ua.Contains("(KHTML, like Gecko)")),"Bing GET and POST include (KHTML, like Gecko) in User-Agent");
 Check(seenPostUrl.Contains("IID=translator.5023"),"Bing POST uses data-iid extracted from translator page");
}

config=Config("bing-cooldown-config-change");posts=0;long fakeNow=100_000;var denyStatus=HttpStatusCode.Unauthorized;var denyBing=true;
using(var http=new HttpClient(new Mock((req,ct)=>{
 if(req.Method==HttpMethod.Get)return Task.FromResult(Token("www"));
 posts++;
 if(denyBing){
  var status=denyStatus;denyStatus=HttpStatusCode.Forbidden;
  return Task.FromResult(new HttpResponseMessage(status));
 }
 return Task.FromResult(Translation());
})))using(var service=new Translators(config,terms,http,null,()=>fakeNow)){
 var first=await Fail(()=>service.Fast("cooldown sample one",config.Current,CancellationToken.None));
 var second=await Fail(()=>service.Fast("cooldown sample two",config.Current,CancellationToken.None));
 Check(first.StatusCode==HttpStatusCode.Unauthorized && second.StatusCode==HttpStatusCode.Forbidden && posts==2,"two Bing refusals (401, 403) trigger cooldown");
 config.Save(config.Current with{FontSize=18});
 var paused=await Fail(()=>service.Fast("cooldown sample three",config.Current,CancellationToken.None));
 Check(paused.Reason==LogReason.Unauthorized && paused.StatusCode==HttpStatusCode.Forbidden && paused.Message.Contains("非限流") && !paused.Message.Contains("服务限流冷却中") && posts==2,"unrelated setting change preserves Bing rejection reason instead of misreporting rate limit");
 Check(service.Issues.Single().Provider=="bing" && service.Issues.Single().Code=="Unauthorized","Bing warning is restored during active cooldown");
 config.Save(config.Current with{MyMemoryChat=true});
 config.Save(config.Current with{MyMemoryChat=false});
 var afterSwitch=await Fail(()=>service.Fast("cooldown sample four",config.Current,CancellationToken.None));
 Check(afterSwitch.Reason==LogReason.Unauthorized && afterSwitch.Message.Contains("非限流") && posts==2,"switching to MyMemory and back respects active Bing cooldown with no extra POST");
 fakeNow+=31_000;denyBing=false;
 Check(await service.Fast("cooldown sample recovered",config.Current,CancellationToken.None)=="fixture translated text" && posts==3 && service.Issues.Length==0,"cooldown expiry lets next request succeed and clears warning");
 denyBing=true;denyStatus=HttpStatusCode.Unauthorized;
 await Fail(()=>service.Fast("cooldown post recovery one",config.Current,CancellationToken.None));
 await Fail(()=>service.Fast("cooldown post recovery two",config.Current,CancellationToken.None));
 Check(posts==5,"rejection counter resets after cooldown expiry");
}

config=Config("bing-429-config-change");posts=0;fakeNow=200_000;
using(var http=new HttpClient(new Mock((req,ct)=>{
 if(req.Method==HttpMethod.Get)return Task.FromResult(Token("www"));
 posts++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
})))using(var service=new Translators(config,terms,http,null,()=>fakeNow)){
 var rl=await Fail(()=>service.Fast("rate limit one",config.Current,CancellationToken.None));
 Check(rl.Reason==LogReason.RateLimit && rl.StatusCode==HttpStatusCode.TooManyRequests,"HTTP 429 is recorded as RateLimit");
 config.Save(config.Current with{FontSize=20});
 var rlAfter=await Fail(()=>service.Fast("rate limit two",config.Current,CancellationToken.None));
 Check(rlAfter.Reason==LogReason.RateLimit && rlAfter.StatusCode==HttpStatusCode.TooManyRequests && rlAfter.Message.Contains("服务限流冷却中") && posts==1,"unrelated setting change preserves true HTTP 429 cooldown reason");
}

config=Config("bing-stale-epoch");posts=0;fakeNow=300_000;
started=new(TaskCreationOptions.RunContinuationsAsynchronously);release=new(TaskCreationOptions.RunContinuationsAsynchronously);
using(var http=new HttpClient(new Mock(async(req,ct)=>{
 if(req.Method==HttpMethod.Get)return Token("www");
 var index=Interlocked.Increment(ref posts);
 if(index==1){started.TrySetResult();await release.Task.WaitAsync(ct);return new HttpResponseMessage(HttpStatusCode.Unauthorized);}
 return new HttpResponseMessage(HttpStatusCode.Forbidden);
})))using(var service=new Translators(config,terms,http,null,()=>fakeNow)){
 var stale1=service.Fast("stale denial one",config.Current,CancellationToken.None);await started.Task;
 config.Save(config.Current with{FontSize=22});
 release.TrySetResult();await Fail(()=>stale1);
 Check(service.Issues.Length==0,"stale epoch Bing 401 does not publish an issue for the new config");
 await Fail(()=>service.Fast("new epoch denial one",config.Current,CancellationToken.None));
 await Fail(()=>service.Fast("new epoch denial two",config.Current,CancellationToken.None));
 Check(posts==3,"stale epoch Bing refusal did not advance new epoch rejection counter");
}

config=Config("chat-only");
config.Save(config.Current with{MyMemoryChat=true,IncomingTargetLanguage="zh-Hans",OutgoingTargetLanguage="en"});
var chatSettings=config.Current;var lookups=0;
using(var http=new HttpClient(new Mock((req,ct)=>{
 var url=req.RequestUri!;
 Check(url.GetLeftPart(UriPartial.Path)=="https://api.mymemory.translated.net/get" && req.Method==HttpMethod.Get &&
   req.Headers.Authorization==null && !url.Query.Contains("key=") && !url.Query.Contains("de="),"only anonymous lookup is used");
 var query=System.Web.HttpUtility.ParseQueryString(url.Query);
 var body=query["q"]!;var pair=query["langpair"];lookups++;
 if(body.Contains("quota"))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new{responseStatus=429,quotaFinished=true,responseData=new{translatedText="PRIVATE_TEXT"}})});
 if(body.Contains("broken"))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("<html>PRIVATE_TEXT</html>")});
 Check(pair==(body.Contains("返回")?"autodetect|en":"autodetect|zh-CN") && query.Count==2,"chat direction and query escaping");
 return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new{responseStatus="200",responseData=new{translatedText=body.Contains("返回")?"Return to the blue bridge.":"到蓝色的桥边集合。"}})});
})))using(var service=new Translators(config,terms,http)){
 Check(await service.Fast("Meet by the blue bridge & wait #15",chatSettings,default)=="到蓝色的桥边集合。","receive success");
 Check(await service.TranslateOutgoing("返回蓝色的桥边。",["PRIVATE_CONTEXT"],chatSettings,true,default)=="Return to the blue bridge.","send success");
 Check(await service.TranslateOutgoing("返回蓝色的桥边。",chatSettings,true,default)=="Return to the blue bridge." && lookups==2,"repeated chat uses memo");
 Check((await service.TranslateOutgoing("开团",chatSettings,true,default)).Contains("Engage",StringComparison.OrdinalIgnoreCase) && lookups==2,"short tactics stay local");
 Check((await service.TranslateOutgoing("等岚梦回来再开团，别追。",chatSettings,true,default)).Contains("Haze to get back before engaging") && lookups==2,"engage is not group buying");
 Check((await service.Fast("Haze нет ульты, отходим!",chatSettings,default)).Contains("没大招, 撤退") && lookups==2,"Russian no ult stays local");
 try{await service.Fast(new string('я',251),chatSettings,default);throw new Exception("expected byte limit");}catch(InvalidOperationException e){Check(e.Message.Contains("500") && lookups==2,"byte ceiling applied before request");}
 var invalid=await Fail(()=>service.Fast("broken test output",chatSettings,default));
 Check(invalid.Reason==LogReason.InvalidData && !invalid.Message.Contains("PRIVATE_TEXT"),"invalid body cannot become chat or diagnostics");
 var limit=await Fail(()=>service.Fast("quota test output",chatSettings,default));
 await Fail(()=>service.Fast("quota again",chatSettings,default));
 Check(limit.Reason==LogReason.RateLimit && lookups==4 && service.Issues.Single().Provider=="mymemory" && !JsonSerializer.Serialize(service.Issues).Contains("PRIVATE_TEXT"),"wrapped quota blocked with no second request");
}
config.Save(chatSettings with{MyMemoryChat=false});
using(var http=new HttpClient(new Mock((req,ct)=>throw new Exception("queued message left device"))))
using(var service=new Translators(config,terms,http)){
 try{await service.Fast("queued text after opt out",chatSettings,default);throw new Exception("expected cancelled opt-in");}catch(InvalidOperationException){Check(true,"queued request cannot bypass opt-out");}
}
File.WriteAllText(Path.Combine(root,"artifacts","bing-redirect-tests.json"),JsonSerializer.Serialize(new{passed,realApi=false,redirectTargetsContacted=false}));Console.WriteLine("PASS TOTAL "+passed);
if(args.Contains("--public-bing")){
 var liveConfig=Config("public-smoke");using var handler=new HttpClientHandler{AllowAutoRedirect=false};using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(15)};using var live=new Translators(liveConfig,terms,http);using var token=new CancellationTokenSource(TimeSpan.FromSeconds(15));
 try{var result=await live.Fast("Public diagnostic translation check.",liveConfig.Current,token.Token);var ok=!string.IsNullOrWhiteSpace(result);File.WriteAllText(Path.Combine(root,"artifacts","bing-redirect-live-smoke.json"),JsonSerializer.Serialize(new{ok,syntheticTextOnly=true,paidApiUsed=false}));Console.WriteLine("PUBLIC BING "+(ok?"PASS":"EMPTY"));}
 catch(ProviderRequestException ex){File.WriteAllText(Path.Combine(root,"artifacts","bing-redirect-live-smoke.json"),JsonSerializer.Serialize(new{ok=false,httpStatus=(int?)ex.StatusCode,stage=ex.Stage,reason=ex.Reason.ToString(),syntheticTextOnly=true,paidApiUsed=false}));Console.WriteLine("PUBLIC BING "+(int?)ex.StatusCode+" "+ex.Stage);}
}

sealed class Mock(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> action):HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>action(request,token);}
