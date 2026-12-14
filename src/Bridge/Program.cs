using DeadlockTranslate;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var initialArgs=args;
var steamMarker=Array.IndexOf(initialArgs,"--steam-game");
var loggingArgs=steamMarker>=0?initialArgs[..steamMarker]:initialArgs;
var dirIndex=Array.IndexOf(loggingArgs,"--data-dir");
var dataDir=dirIndex>=0&&dirIndex+1<loggingArgs.Length?loggingArgs[dirIndex+1]:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeadlockTranslate");
if(steamMarker<0 && loggingArgs.Contains("--game-log-export")){
    await GameLogExportWindow.RunAsync(dataDir,loggingArgs);
    return;
}
var adminRequested=loggingArgs.Contains("--admin-compatible");
var ownerIndex=Array.IndexOf(loggingArgs,"--elevation-owner");
var noShell=loggingArgs.Contains("--no-shell");
var settingsRequested=loggingArgs.Contains("--settings");
string? firstSetupId=null;
var guidedOption=Array.IndexOf(loggingArgs,"--first-setup");
if(guidedOption>=0 && steamMarker<0 && !loggingArgs.Contains("--launch") && !loggingArgs.Contains("--follow-game")){
    if(!settingsRequested || guidedOption+1>=loggingArgs.Length ||
        Array.IndexOf(loggingArgs,"--first-setup",guidedOption+1)>=0 ||
        !FirstSetupSession.HasPendingInstaller(loggingArgs[guidedOption+1]))return;
    firstSetupId=loggingArgs[guidedOption+1];
}
var backendElevated=StartupCompatibility.Elevated();
var adminCompatible=ownerIndex>=0||StartupCompatibility.UseLegacyExplicitMode(adminRequested,steamMarker>=0,loggingArgs.Contains("--launch"));
string owner;
try {
    owner=StartupCompatibility.Owner();
    if(ownerIndex>=0&&ownerIndex+1>=loggingArgs.Length)throw new StartupFault("identity","管理员兼容启动参数不完整。");
    StartupCompatibility.ValidateOwner(ownerIndex>=0?loggingArgs[ownerIndex+1]:null,owner);
    if(ownerIndex>=0){
        if(!backendElevated)throw new StartupFault("elevation-loop","后台未获得 Windows 授权，已停止重试。");
        StartupCompatibility.RestoreSteamEnvironment(loggingArgs);
    }
    if(StartupCompatibility.RequiresElevation(adminCompatible,backendElevated)){
        StartupCompatibility.RequestElevation(initialArgs,dataDir,owner,noShell);
        return;
    }
} catch(Exception ex){
    // Never write into the original user's directory when UAC switched identities.
    if(ex is not StartupFault {Code:"different-user"}){
        await using var startupLog=new DiagnosticLog(dataDir);
        startupLog.Record("backend",LogKind.StartupFailed,new(Reason:StartupCompatibility.Reason(ex),Stage:"elevation",FailureType:ex.GetType().Name,Win32Error:ex is System.ComponentModel.Win32Exception w?w.NativeErrorCode:null));await startupLog.FlushAsync();
    }
    StartupCompatibility.Notify(ex,noShell);Environment.ExitCode=1;return;
}
await using var audit=new DiagnosticLog(dataDir);
audit.Record("backend",LogKind.Started,new(Version:BuildInfo.Version,BuildId:BuildInfo.Id,Stage:steamMarker>=0?"steam":loggingArgs.Contains("--settings")?"settings":"standalone"));
try {
if(loggingArgs.Contains("--export-diagnostics")){
    var path=await DiagnosticExport.Create(dataDir,audit,new{phase="offline-export"},null);
    if(!loggingArgs.Contains("--no-shell"))try{Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+path+"\""){UseShellExecute=true});}catch{}
    return;
}
var launch=SteamGameLaunch.Split(args);
args=launch.Backend;
var steamGame=launch.Game;
var port = 17865;
string Arg(string name,string fallback) { var i=Array.IndexOf(args,name); return i>=0 && i+1<args.Length ? args[i+1] : fallback; }

port=int.Parse(Arg("--port","17865"));
var httpsPort=int.Parse(Arg("--https-port",(port+1).ToString()));
if(port is <1 or >65535 || httpsPort is <1 or >65535 || port==httpsPort)throw new ArgumentException("Invalid local HTTP/HTTPS ports");
var followGame=args.Contains("--launch") || args.Contains("--follow-game") || steamGame!=null;
var gameExecutable=Arg("--game-exe","");
if(followGame && gameExecutable.Length==0)gameExecutable=GameProcess.ResolveGame(dataDir);
if(args.Contains("--prepare-https")||args.Contains("--renew-https")){using var prepared=LocalHttps.Load(dataDir,args.Contains("--renew-https"));Console.WriteLine(JsonSerializer.Serialize(new { thumbprint=prepared.Thumbprint,expires=prepared.NotAfter.ToUniversalTime(),publicCertificate=Path.Combine(dataDir,"localhost-certificate.cer") }));return;}
var pairingPath=Arg("--pairing-file",Path.Combine(AppContext.BaseDirectory,"pairing.key"));
if(!File.Exists(pairingPath))throw new StartupFault("pairing-missing","缺少 pairing.key，不能生成与游戏 VPK 不匹配的新密钥。请成套覆盖更新或重新安装完整包，保留个人配置与证书。");
var pairing=File.ReadAllText(pairingPath).Trim();
if(pairing.Length != 48 || !pairing.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid pairing key");
var instanceScope=new InstanceScope(owner,StartupCompatibility.Scope(dataDir),StartupCompatibility.Scope(AppContext.BaseDirectory));
var installedGame=SafeGamePath();
var followElevatedGame=Array.IndexOf(args,"--follow-elevated-game");
if(followElevatedGame>=0){
    // Recheck the exact process after Windows consent, before replacing the existing listener.
    if(!backendElevated || installedGame.Length==0 || followElevatedGame+2>=args.Length ||
        !int.TryParse(args[followElevatedGame+1],out var expectedPid) ||
        !long.TryParse(args[followElevatedGame+2],out var expectedStart) ||
        new GamePrivilegeDiagnostics(expectedExecutable:installedGame).Inspect().Process!=new GameProcessIdentity(expectedPid,expectedStart))
        return;
}
var existingGame=false;
bool? requiredElevation=steamGame!=null || adminCompatible ? backendElevated : null;
if(steamGame==null && (followGame || args.Contains("--settings"))){
    if(installedGame.Length>0 && (gameExecutable.Length==0 || string.Equals(gameExecutable,installedGame,StringComparison.OrdinalIgnoreCase))){
        var privilege=new GamePrivilegeDiagnostics(expectedExecutable:installedGame).Inspect();
        existingGame=privilege.Detected==true;
        var gameElevation=StartupCompatibility.MatchRunningGame(privilege,backendElevated);
        // The ordinary listener owns the prompt, including when another Settings.cmd opens.
        if(gameElevation==backendElevated)requiredElevation=gameElevation;
        if(existingGame){followGame=true;gameExecutable=installedGame;}
    }
}
using var localControl=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(2),MaxResponseContentBufferSize=16*1024};
var controlOrigin=$"http://localhost:{port}";
if(steamGame!=null){
    steamGame.Validate(gameExecutable);
    var verified=StartupCompatibility.CheckSteamContext(adminCompatible);
    if(!verified)
        audit.Record("backend",LogKind.PrivilegeMismatch,new(Reason:adminCompatible?LogReason.SteamAdminCompatibility:LogReason.SteamContextUnknown,Stage:"steam"));
}
async Task ReuseInstance(){
    if(followGame){using var follow=await localControl.PostAsync(controlOrigin+"/control/"+pairing+"/follow-game",null);follow.EnsureSuccessStatusCode();}
    if(firstSetupId is { } id){
        using var request=new HttpRequestMessage(HttpMethod.Post,controlOrigin+"/control/"+pairing+"/first-setup"){
            Content=JsonContent.Create(new FirstSetupControlRequest(id,instanceScope))
        };
        request.Headers.Add("X-DLT-Request","1");
        using var response=await localControl.SendAsync(request);
        if(response.StatusCode is HttpStatusCode.Gone or HttpStatusCode.Conflict)return;
        if(!response.IsSuccessStatusCode)throw new StartupFault("first-setup-unavailable","当前后台无法打开首次设置。请返回安装器，或稍后通过翻译设置配置。");
    }else if(settingsRequested && !noShell){
        using var settings=await localControl.PostAsync(controlOrigin+"/control/"+pairing+"/settings",null);
        settings.EnsureSuccessStatusCode();
    }
    LaunchRequestedGame();
}
var existingInstance=await InstanceCoordinator.Prepare(localControl,controlOrigin,pairing,instanceScope,requiredElevation,backendElevated);
if(existingInstance!=null){
    await ReuseInstance();
    return;
}
var profileDir = BuildInfo.IsLite ? LiteProfile.Open(dataDir) : dataDir;
var config = new ConfigStore(profileDir);
var settingsToken=Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
var firstSetup=new FirstSetupSession();
var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args=[], ContentRootPath=AppContext.BaseDirectory, WebRootPath=Path.Combine(AppContext.BaseDirectory,"wwwroot") });
System.Security.Cryptography.X509Certificates.X509Certificate2? loadedCertificate=null;
string? certificateError=null;
try {loadedCertificate=LocalHttps.Load(dataDir);} catch(Exception e) when(e is IOException or CryptographicException or UnauthorizedAccessException){certificateError="本机证书无法读取。浏览器设置仍可用，请退出后台后修复或续期证书。";}
using var localCertificate=loadedCertificate;
var certificateDiagnostics=new CertificateDiagnostics(localCertificate,certificateError);
builder.WebHost.ConfigureKestrel(options=>{options.ListenLocalhost(port);if(certificateDiagnostics.CanServe)options.ListenLocalhost(httpsPort,listen=>listen.UseHttps(localCertificate!));});
builder.WebHost.ConfigureKestrel(options=>{options.Limits.MaxRequestBodySize=2*1024*1024;options.Limits.MaxRequestLineSize=32768;});
builder.Logging.ClearProviders();
var staticRoot=Path.Combine(AppContext.BaseDirectory,"wwwroot");
var terms=new Terms(profileDir,Path.Combine(AppContext.BaseDirectory,"data","terms.json"));
// Warmup and translation must share the same pool; keep idle connections across the
// configurable warmup interval, while periodically refreshing DNS/network bindings.
using var handler=new SocketsHttpHandler { AutomaticDecompression=System.Net.DecompressionMethods.All,AllowAutoRedirect=false,PooledConnectionIdleTimeout=TimeSpan.FromMinutes(31),PooledConnectionLifetime=TimeSpan.FromMinutes(30) };
using var http=new HttpClient(handler) {Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=2*1024*1024};
using var translators=new Translators(config,terms,http,audit);
if(!BuildInfo.IsLite){
    _ = translators.Spend.RefreshAsync(false);
    config.Changed+=()=>{_ = translators.Spend.RefreshAsync(false);};
}
OutgoingService? outgoingSource=null;
await using var engine=new JobEngine(config,translators,audit,reuseIncoming:(session,input,settings)=>outgoingSource?.ReuseIncoming(session,input,settings));
var displayPreview=new DisplayPreviewService();
using var nativeEditor=new NativeSettingsEditor();
await using var outgoing=new OutgoingService(config,translators.TranslateOutgoing,log:audit,context:engine.OutgoingContext,translateContext:translators.TranslateOutgoing);
outgoingSource=outgoing;
using var hotkey=args.Contains("--no-hotkey")?null:new NativeHotkey(config,audit);
await using var app=builder.Build();
using var releaseUpdates=new ReleaseUpdates(profileDir,BuildInfo.Version,lite:BuildInfo.IsLite,exitReminderRoot:dataDir);
using var buildTextSlot=new SemaphoreSlim(BuildTextJobs.MaxParallelBatches,BuildTextJobs.MaxParallelBatches);
var buildTextCache=BuildInfo.IsLite?null:new BuildTextCache(dataDir);
var buildTextJobs=BuildInfo.IsLite?null:new BuildTextJobs(app.Lifetime.ApplicationStopping);
using var buildSourceCapture=BuildInfo.IsLite?null:new BuildSourceCapture(dataDir);
var localBuilds=BuildInfo.IsLite?null:new LocalBuildCatalog();
var maintenance=new MaintenanceInspection(dataDir,AppContext.BaseDirectory,port);
if(!noShell)app.Lifetime.ApplicationStarted.Register(()=>_ = releaseUpdates.RunDaily(app.Lifetime.ApplicationStopping));
await using var llmKeepAlive=new LlmKeepAlive(config,translators,()=>engine.Connected,audit,app.Lifetime.ApplicationStopping);
if(gameExecutable.Length==0)gameExecutable=installedGame;
async Task StopAfterManualUpdateHandoff()
{
    await releaseUpdates.WaitForQueuedHandoff();
    if(releaseUpdates.QueuedInstallerLaunched)app.Lifetime.StopApplication();
}
async Task FinishGameSession(GameEndReason reason)
{
    var stopping=app.Lifetime.ApplicationStopping;
    try {
        await releaseUpdates.WaitForQueuedHandoff();
        if(reason==GameEndReason.Exited && CanOpenDesktop() && !stopping.IsCancellationRequested &&
            string.Equals(gameExecutable,installedGame,StringComparison.OrdinalIgnoreCase) && releaseUpdates.Status().Queue==null &&
            GameProcess.IsRunning(gameExecutable)==false)
            await ExitUpdatePrompt.Run(releaseUpdates,dataDir,stopping,
                gameRunning:()=>GameProcess.IsRunning(gameExecutable)!=false,manualOnly:backendElevated);
    } catch(OperationCanceledException) when(stopping.IsCancellationRequested) { }
    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or HttpRequestException or OperationCanceledException) {
        audit.Record("backend",LogKind.RequestRejected,new(Stage:"exit-update",FailureType:ex.GetType().Name));
    } finally {
        if(reason==GameEndReason.LaunchTimeout || releaseUpdates.QueuedInstallerLaunched || GameProcess.IsRunning(gameExecutable)!=true)
            app.Lifetime.StopApplication();
    }
}
await using var gameLifecycle=new GameLifecycle(gameExecutable,FinishGameSession);
await using var voice=BuildInfo.IsLite?null:new VoiceService(dataDir,AppContext.BaseDirectory,gameExecutable,config,translators,audit,hotkey,terms);
string SafeGamePath(){try{return GameProcess.ResolveGame(dataDir);}catch{return "";}}
var gameLogs=new GameLogCollector(audit);
var gameMetrics=new GameMetricCollector(audit);
var backupMaintenance=new BackupMaintenance(dataDir,Path.Combine(AppContext.BaseDirectory,"Backup-Maintenance.ps1"));
var clientWasConnected=0;
using var connectionWatch=new Timer(_=>{if(!engine.Connected&&Interlocked.Exchange(ref clientWasConnected,0)==1)audit.Record("backend",LogKind.ClientLost);},null,5000,5000);
config.Changed+=()=>audit.Record("backend",LogKind.ConfigSaved,new(Binding:config.Current.OutgoingHotkey));
var bridgeTraffic=new System.Collections.Concurrent.ConcurrentDictionary<string,int>();
EvidenceSnapshot? gameEvidence=null;string? clientVersion=null;string? clientBuildId=null;int previewClientReady=0;
BuildTextEvidence? buildTextEvidence=null;
var gamePrivileges=new GamePrivilegeDiagnostics(expectedExecutable:gameExecutable);
int settingsBackgroundClientReady=0;
bool storeHasLlm()=>config.Secret("llm").Length>0;
object Diagnostics(bool force=false){
    var certificate=certificateDiagnostics.Inspect(force);
    var phase=certificate.State is "unavailable" or "expired" or "not-yet-valid"?"https-unavailable":certificate.State=="untrusted"?"certificate-untrusted":engine.Connected?"connected":bridgeTraffic.GetValueOrDefault("gamePost")>0?"game-stale":bridgeTraffic.GetValueOrDefault("bridgePage")>0?"bridge-no-reply":"waiting-for-game";
    return new{settingsBackgroundNativeAvailable=engine.Connected&&Volatile.Read(ref settingsBackgroundClientReady)==1&&Volatile.Read(ref clientBuildId)==BuildInfo.Id,version=BuildInfo.Version,buildId=BuildInfo.Id,clientBuildId=Volatile.Read(ref clientBuildId),featureRevision="optional-llm-keepalive-priority-warmup-installer-first-open-community",backendElevated,adminCompatible,clientVersion=Volatile.Read(ref clientVersion),port,httpsPort,certificate,phase,llmRequests=translators.Telemetry.Recent,providers=translators.Issues,configuredLlm=storeHasLlm(),gamePrivileges=gamePrivileges.Inspect(force),sending=outgoing.Diagnostics,receiving=engine.Scheduling,keepAlive=llmKeepAlive.Status,hotkeyAvailable=hotkey?.Available??false,bridgeTraffic,metrics=Volatile.Read(ref gameEvidence)?.Metrics,hotkey=hotkey?.Status,buildText=Volatile.Read(ref buildTextEvidence),logs=audit.Status};
}
string Origin(HttpContext? ctx=null)=>ctx==null?$"http://localhost:{port}":(ctx.Request.IsHttps?"https://":"http://")+ctx.Request.Host.ToUriComponent();
string SessionCookie(HttpContext ctx)=>ctx.Request.IsHttps?"dlt-session-tls":"dlt-session";
void SetSessionCookie(HttpContext ctx)=>ctx.Response.Cookies.Append(SessionCookie(ctx),settingsToken,new CookieOptions{Secure=ctx.Request.IsHttps,HttpOnly=true,SameSite=SameSiteMode.Strict,IsEssential=true,Path="/"});
void OpenExport(string path){if(!args.Contains("--no-shell"))try{Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+path+"\""){UseShellExecute=true});}catch{}}
string SettingsUrl()=>Origin()+"/settings/"+settingsToken;
string FirstSetupUrl(string id)=>SettingsUrl()+"/first-setup/"+id;
bool Same(string? a,string b)=>a!=null && a.Length==b.Length && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a),Encoding.UTF8.GetBytes(b));
bool HasSettingsSession(HttpContext ctx)=>Same(ctx.Request.Cookies[SessionCookie(ctx)],settingsToken);
bool CanOpenDesktop()=>!noShell && Environment.UserInteractive;
void OpenSettings(){using var browser=Process.Start(new ProcessStartInfo(SettingsUrl()){UseShellExecute=true});}
bool OpenFirstSetup(string url){
    if(!CanOpenDesktop() || backendElevated)return false;
    try{using var browser=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});return true;}
    catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException){
        audit.Record("backend",LogKind.RequestRejected,new(Stage:"first-setup-browser",FailureType:ex.GetType().Name));
        return false;
    }
}
void LaunchRequestedGame(){
    if(steamGame!=null){
        try{using var child=steamGame.Start(gameExecutable);}
        catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==740&&!backendElevated&&!noShell){
            if(!string.Equals(gameExecutable,SafeGamePath(),StringComparison.OrdinalIgnoreCase))throw;
            audit.Record("backend",LogKind.PrivilegeMismatch,new(Reason:LogReason.ElevationRequired,Stage:"steam",Win32Error:740));
            StartupCompatibility.RequestElevation(initialArgs,dataDir,owner,noShell);
        }
    }
    else if(args.Contains("--launch")&&!existingGame)Process.Start(new ProcessStartInfo("steam://rungameid/1422450"){UseShellExecute=true});
}
app.Use(async(ctx,next)=>{
    ctx.Response.Headers["Cache-Control"]="no-store";
    ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'";
    if(ctx.Request.Host.Host!="localhost" && ctx.Request.Host.Host!="127.0.0.1" && ctx.Request.Host.Host!="[::1]") {ctx.Response.StatusCode=403; return;}
    var path=ctx.Request.Path.Value ?? "/";
    var trafficKind=path.StartsWith("/in-game/")?"inGamePage":path=="/app.js"?"settingsScript":path=="/"&&ctx.Request.Query["inGame"]=="1"?"inGameDocument":path.StartsWith("/bridge/")?"bridgePage":path.StartsWith("/menu/")?"menuPage":path.StartsWith("/game/")?"gamePost":path.StartsWith("/control/")&&path.EndsWith("/settings")?"openSettings":null;
    if(trafficKind!=null)bridgeTraffic.AddOrUpdate(trafficKind,1,(_,count)=>count+1);
    if(path.StartsWith("/build-text/",StringComparison.Ordinal))
        bridgeTraffic.AddOrUpdate(ctx.Request.Method=="POST"?"buildTextPost":"buildTextPage",1,(_,count)=>count+1);
    if(path.StartsWith("/bridge/",StringComparison.Ordinal) || path.StartsWith("/menu/",StringComparison.Ordinal))
        ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self' 'unsafe-inline'; connect-src 'self'";
    if(path.StartsWith("/api/",StringComparison.OrdinalIgnoreCase)) {
        if(!HasSettingsSession(ctx)) {ctx.Response.StatusCode=401; return;}
        if(ctx.Request.Method!="GET" && (ctx.Request.Headers.Origin!=Origin(ctx) || ctx.Request.Headers["X-DLT-Request"]!="1")) {ctx.Response.StatusCode=403;return;}
        if(ctx.Request.Headers.TryGetValue(FirstSetupSession.Header,out var guided) && !firstSetup.IsActive(guided.ToString())){
            ctx.Response.StatusCode=StatusCodes.Status410Gone;return;
        }
    }
    try { await next(); }
    catch(ArgumentException ex) {audit.Record("backend",LogKind.RequestRejected,new(Reason:LogReason.InvalidData));ctx.Response.StatusCode=400; await ctx.Response.WriteAsJsonAsync(new {error=ex.Message});}
    catch(JsonException) {audit.Record("backend",LogKind.RequestRejected,new(Reason:LogReason.InvalidData));ctx.Response.StatusCode=400; await ctx.Response.WriteAsJsonAsync(new {error="JSON 格式无效"});}
    catch(Exception ex){audit.Record("backend",LogKind.RequestRejected,new(FailureType:ex.GetType().Name,HttpStatus:500));ctx.Response.StatusCode=500;await ctx.Response.WriteAsJsonAsync(new{error="后台请求失败，请导出诊断日志"});}
});
app.MapGet("/health",()=>new {app="DeadlockTranslate",version=BuildInfo.Version,buildId=BuildInfo.Id,clientBuildId=Volatile.Read(ref clientBuildId),featureRevision="optional-llm-keepalive-priority-warmup-installer-first-open-community",port,httpsPort,httpsReady=certificateDiagnostics.CanServe,certificateThumbprint=localCertificate?.Thumbprint,followingGame=gameLifecycle.Active,features=new[]{"auto-save-settings","full-screen-settings-navigation","settings-background-modes","native-settings-editor","optional-llm-keepalive","build-identity","native-nudge-telemetry","direction-profiles","bounded-discovery","term-preview","multipart-send","preset-messages","incoming-style","own-translation-display-filter","independent-feed-recovery","feed-layout-diagnostics","native-root-reflow","native-owned-birth","native-plain-text","native-layout-controller","native-direct-binding","bounded-hud-ancestry","native-prebuilt-bubble-template","native-roster-hero-identity","dual-incoming-display","hero-display-identity","game-display-preview","ten-incoming-lines","native-display-retry","independent-incoming-feed","typed-display-diagnostics","bridge-self-heal","receive-burst-threshold-2","bounded-hud-discovery","fair-incoming-polling","retired-session-protection","persisted-game-metrics","hotkey-noise-summary","outgoing-tone","outgoing-case-postprocess","stream-progress","send-context","thinking-controls","llm-usage-diagnostics","configurable-output-budget","typed-output-errors","compact-name-prompts","local-name-lists","translation-stage-timings","native-hotkey-recording","game-settings-focus","legacy-chinese-name-style","hero-aliases","api-config-diagnostics","escape-settings","outgoing-alt-space","native-chat-submit","independent-hud-intake","native-chat-target-restore","outgoing-display-mode","incoming-scope-all-players","strict-channel-wait-echo","game-linked-exit","steam-command-launch","game-permission-watch","native-chat-target-classes","multilingual-targets","persistent-diagnostics","custom-outgoing-hotkey"}});
app.MapGet("/settings/{token}",(string token,HttpContext ctx)=>{
    if(!Same(token,settingsToken)) return Results.NotFound();
    SetSessionCookie(ctx);
    return Results.Redirect("/");
});
app.MapGet("/settings/{token}/first-setup/{id}",(string token,string id,HttpContext ctx)=>{
    if(!Same(token,settingsToken))return Results.NotFound();
    if(!firstSetup.TakeTour(id))return FirstSetupSession.Gone();
    SetSessionCookie(ctx);
    return Results.Redirect("/#first-setup");
});
app.MapGet("/first-setup.js",()=>Results.File(Path.Combine(staticRoot,"first-setup.js"),"text/javascript; charset=utf-8"));
app.MapGet("/first-setup.css",()=>Results.File(Path.Combine(staticRoot,"first-setup.css"),"text/css; charset=utf-8"));
app.MapGet("/api/first-setup/{id}",(string id)=>firstSetup.IsActive(id)?Results.Ok(new{active=true,lite=BuildInfo.IsLite}):FirstSetupSession.Gone());
app.MapPost("/api/first-setup/{id}/completed",(string id,HttpContext ctx)=>{
    if(ctx.Request.Headers[FirstSetupSession.Header]!=id || !firstSetup.Signal(id,completed:true))return FirstSetupSession.Gone();
    return Results.Ok(new{ok=true,opened=OpenFirstSetup(FirstSetupUrl(id))});
});
app.MapPost("/api/first-setup/{id}/skipped",(string id)=>firstSetup.Signal(id,completed:false)?Results.Ok(new{ok=true}):FirstSetupSession.Gone());
app.MapGet("/in-game/{key}",(string key,HttpContext ctx)=>{
    if(!Same(key,pairing))return Results.NotFound();
    SetSessionCookie(ctx);
    return Results.File(Path.Combine(staticRoot,"index.html"),"text/html; charset=utf-8");
});
app.MapGet("/",(HttpContext ctx)=> Same(ctx.Request.Cookies[SessionCookie(ctx)],settingsToken) ? Results.File(Path.Combine(staticRoot,"index.html"),"text/html; charset=utf-8") : Results.Content("请通过游戏内“翻译设置”按钮或 Settings.cmd 打开此页面。","text/plain; charset=utf-8"));
app.MapGet("/app.js",()=>Results.File(Path.Combine(staticRoot,"app.js"),"text/javascript; charset=utf-8"));
app.MapGet("/voice-settings.js",()=>Results.File(Path.Combine(staticRoot,"voice-settings.js"),"text/javascript; charset=utf-8"));
app.MapGet("/voice-benchmark.json",()=>Results.File(Path.Combine(staticRoot,"voice-benchmark.json"),"application/json; charset=utf-8"));
app.MapGet("/style.css",()=>Results.File(Path.Combine(staticRoot,"style.css"),"text/css; charset=utf-8"));
app.MapGet("/settings-navigation.js",()=>Results.File(Path.Combine(staticRoot,"settings-navigation.js"),"text/javascript; charset=utf-8"));
app.MapGet("/settings-background.css",()=>Results.File(Path.Combine(staticRoot,"settings-background.css"),"text/css; charset=utf-8"));
app.MapGet("/settings-background.js",()=>Results.File(Path.Combine(staticRoot,"settings-background.js"),"text/javascript; charset=utf-8"));
app.MapGet("/settings-background-v3-flat.png",()=>Results.File(Path.Combine(staticRoot,"settings-background-v3-flat.png"),"image/png"));
app.MapPost("/api/native-editor",(NativeEditorDraft request)=>{
    try{return Results.Ok(nativeEditor.Create(request));}
    catch(InvalidOperationException ex){return Results.Conflict(new{error=ex.Message});}
});
app.MapGet("/api/native-editor/{id}",(string id,string owner)=>nativeEditor.Read(id,owner) is {} value?Results.Ok(value):Results.NotFound(new{error="原生编辑已过期，请重新点击输入框。"}));
app.MapDelete("/api/native-editor/{id}",(string id,string owner)=>{nativeEditor.Cancel(id,owner);return Results.Ok();});
app.MapGet("/community-qq.png",()=>Results.File(Path.Combine(staticRoot,"community-qq.png"),"image/png"));
IResult OpenCommunityLink(string url, string linkName, bool showAddress = false)
{
    var address = showAddress ? $" {url}" : "";
    if(noShell)return Results.Conflict(new{error=$"本次后台禁止打开外部窗口，请复制{linkName}后手动打开。{address}"});
    try{
        // Fixed destination, user-initiated, with the existing session and Origin checks.
        // Do not navigate the game's embedded settings panel to an external website.
        using var browser=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
        return Results.Ok(new{opened=true});
    }catch(Exception ex)when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException){
        return Results.Json(new{error=$"无法打开系统默认浏览器，请复制{linkName}后手动打开。{address}"},statusCode:502);
    }
}
app.MapPost("/api/community/bilibili",()=>OpenCommunityLink("https://space.bilibili.com/332089385", "主页链接"));
app.MapPost("/api/community/github",()=>OpenCommunityLink(CommunityLinks.GitHubProject, "项目地址"));
app.MapPost("/api/providers/deepseek/key",()=>OpenCommunityLink("https://platform.deepseek.com/usage","DeepSeek 密钥平台链接",true));
app.MapGet("/api/config",()=>config.Public());
if(voice is not null){
app.MapGet("/api/voice",(bool? checkCuda)=>voice.Status(checkCuda==true));
app.MapGet("/api/voice/microphones",async (HttpContext context)=>{
    try { return Results.Ok(await voice.Microphones(context.RequestAborted)); }
    catch (Exception) { return Results.Json(new { error = "无法读取麦克风列表，请检查 Windows 音频设备。" }, statusCode: 503); }
});
app.MapPut("/api/voice",(VoiceOptions options)=>{voice.Save(options);return Results.Ok(voice.Status());});
app.MapPatch("/api/voice",(VoiceOptionsUpdate update)=>Results.Ok(voice.Update(update)));
app.MapPost("/api/voice/download",(VoiceModelRequest request)=>{voice.Models.Start(request.Model,request.Mirror);return Results.Accepted();});
app.MapPost("/api/voice/cancel-download",()=>{voice.Models.Cancel();return Results.Ok();});
app.MapPost("/api/voice/cuda/download",()=>{voice.Cuda.Start();return Results.Accepted();});
app.MapPost("/api/voice/cuda/cancel",()=>{voice.Cuda.Cancel();return Results.NoContent();});
}
async Task<IResult> MaintenanceResult(Func<Task<object?>> work){
    try{return Results.Ok(await work());}
    catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
        return Results.Conflict(new{error=e.Message});
    }
}
app.MapPost("/api/maintenance/health",(HttpContext ctx,CancellationToken cancellation)=>MaintenanceResult(async()=>await maintenance.Inspect(ctx.RequestAborted)));
app.MapPost("/api/maintenance/steam/accounts",(CancellationToken ct)=>MaintenanceResult(async()=>await maintenance.SteamAccounts(ct)));
app.MapPost("/api/maintenance/steam/preview",(SteamAccountSelection selection,CancellationToken ct)=>MaintenanceResult(async()=>{
    var result=await maintenance.SteamPreview(MaintenanceInspection.ValidateSteamSelection(selection.AccountIds),ct);
    return new{accounts=result.GetProperty("accounts"),blocked=result.GetProperty("blocked")};
}));
app.MapPost("/api/maintenance/steam/open",(SteamAccountSelection selection,CancellationToken ct)=>MaintenanceResult(async()=>{
    var ids=MaintenanceInspection.ValidateSteamSelection(selection.AccountIds);
    if(noShell||backendElevated)throw new IOException("请从资源管理器打开安装器，在安装位置页勾选要配置的账号。");
    await maintenance.OpenInstaller(ct,ids);return new{opened=true};
}));
app.MapPost("/api/maintenance/open",(HttpContext ctx,CancellationToken cancellation)=>MaintenanceResult(async()=>{
    if(noShell||backendElevated)throw new IOException("请从资源管理器打开已验证的安装器，再选择一键体检。");
    await maintenance.OpenInstaller(ctx.RequestAborted);return new{opened=true};
}));
app.MapGet("/api/updates",()=>releaseUpdates.Status());
IResult OpenUpdatePage(string url){
    if(CanOpenDesktop() && ExitUpdatePrompt.OpenManualPage(url,unelevated:backendElevated))return Results.Ok(new{opened=true});
    return Results.Conflict(new{error="无法打开普通权限的浏览器，请复制以下地址手动打开。"+url});
}
app.MapPost("/api/updates/open/github",()=>OpenUpdatePage(releaseUpdates.GitHubDownloadPage));
app.MapPost("/api/updates/open/cnb",()=>OpenUpdatePage(releaseUpdates.CnbDownloadPage));
app.MapPost("/api/updates/open/quark",()=>OpenUpdatePage(releaseUpdates.QuarkDownloadUrl));
app.MapPost("/api/updates/open/baidu",()=>OpenUpdatePage(releaseUpdates.BaiduDownloadUrl));
if(!BuildInfo.IsLite){
    app.MapPost("/api/updates/open/legacy-quark",()=>OpenUpdatePage(ReleaseUpdates.LegacyQuarkShare));
    app.MapPost("/api/updates/open/legacy-baidu",()=>OpenUpdatePage(ReleaseUpdates.LegacyBaiduShare));
}
app.MapPost("/api/updates/check",(HttpContext ctx,CancellationToken cancellation)=>MaintenanceResult(async()=>await releaseUpdates.Check(false,ctx.RequestAborted)));
app.MapPost("/api/updates/dismiss",()=>MaintenanceResult(()=>{releaseUpdates.Dismiss();return Task.FromResult<object?>(releaseUpdates.Status());}));
app.MapPost("/api/updates/automatic",(UpdatePreference value)=>MaintenanceResult(()=>{releaseUpdates.SetAutomatic(value.Enabled);return Task.FromResult<object?>(releaseUpdates.Status());}));
app.MapPost("/api/updates/exit-reminder",(UpdatePreference value)=>MaintenanceResult(()=>{releaseUpdates.SetExitReminder(value.Enabled);return Task.FromResult<object?>(releaseUpdates.Status());}));
app.MapPost("/api/updates/download",(CancellationToken ct)=>MaintenanceResult(async()=>{
    await releaseUpdates.StartDownloadAfterCheck(ct);
    return releaseUpdates.Status();
}));
app.MapPost("/api/updates/queue",()=>MaintenanceResult(()=>{
    if(noShell||backendElevated)throw new IOException("当前后台无法自动打开安装器。请使用本页的手动下载渠道，或退出游戏后以普通权限打开安装器检查更新。");
    if(releaseUpdates.QueueUpdate(dataDir,app.Lifetime.ApplicationStopping))_ = StopAfterManualUpdateHandoff();
    return Task.FromResult<object?>(releaseUpdates.Status());
}));
app.MapPost("/api/updates/cancel",()=>{releaseUpdates.CancelDownload();return Results.Ok(releaseUpdates.Status());});
app.MapPost("/api/updates/install",(HttpContext ctx,CancellationToken cancellation)=>MaintenanceResult(async()=>{
    if(noShell||backendElevated)throw new IOException("请退出游戏后从本机更新缓存手动打开已下载的安装器。");
    await releaseUpdates.StartInstaller(ctx.RequestAborted);return new{opened=true};
}));
app.MapPost("/api/settings/paste-secret",(SecretPasteRequest request)=>{
    if(!SecretClipboard.ValidField(request.Field))return Results.BadRequest(new{error="只允许粘贴大模型或 Azure 密钥。",code="clipboard-field"});
    try{return Results.Ok(new{value=SecretClipboard.ReadKey()});}
    catch(SecretClipboardException ex){return Results.Json(new{error=ex.Message,code=ex.Code},statusCode:409);}
});
app.MapGet("/api/languages",()=>TranslationLanguages.Presets);
app.MapPost("/api/display-preview",(DisplayPreviewOptions value)=>!engine.Connected ? Results.Conflict(new{error="游戏聊天尚未连接，无法显示游戏内测试。请启动游戏并确认翻译已连接后再试。"}) : Volatile.Read(ref previewClientReady)==0 ? Results.Conflict(new{error="游戏内 VPK 尚不支持显示测试，请成套覆盖本次完整包并重启游戏；只替换后台不会更新游戏脚本。"}) : Results.Ok(displayPreview.Start(value)));
app.MapDelete("/api/display-preview",()=>Results.Ok(displayPreview.Stop()));
app.MapPut("/api/config",(Settings value,HttpContext ctx)=>{
    var expected=ctx.Request.Headers.IfMatch.ToString().Trim('"');
    IResult Save(){
        try{if(config.Save(BuildInfo.IsLite?LiteProfile.Constrain(value):value,expected.Length==0?null:expected))engine.ClearCache();return Results.Json(config.Public());}
        catch(ConfigConflictException){return Results.Json(new{error="另一个设置窗口已修改配置，请处理冲突后保存；当前输入已保留。",current=config.Public()},statusCode:409);}
    }
    if(!ctx.Request.Headers.TryGetValue(FirstSetupSession.Header,out var guided))return Save();
    if(expected.Length==0)return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
    return firstSetup.WhileActive(guided.ToString(),Save);
});
app.MapPost("/api/provider-config/check",(ApiConfigurationInput input)=>Results.Json(ApiConfigurationDiagnostics.Inspect(config,input)));
app.MapPost("/api/provider-config/test",async(ApiConfigurationInput input,HttpContext ctx)=>Results.Json(await translators.TestApiConfiguration(input,audit,ctx.RequestAborted)));
app.MapGet("/api/terms",(HttpContext ctx)=>{
    var version=terms.ReadVersioned();ctx.Response.Headers.ETag=version.Tag;
    return Results.Ok(version.Items);
});
app.MapPost("/api/terms/preview",(TermPreviewInput input)=>Results.Json(terms.Preview(input,config.Current)));
app.MapPost("/api/outgoing/language/reset",()=>Results.Ok(hotkey?.Languages.Reset()));
app.MapPost("/api/outgoing/retry",(OutgoingPartAck part)=>{
    if(!engine.Connected)return Results.Conflict(new{error="游戏聊天尚未连接"});
    if(part.Part == -1 && hotkey?.Dictation?.CanSend != true)return Results.Conflict(new{error="请在游戏对局中打开设置后重试。"});
    try{return Results.Ok(new{id=part.Part == -1 ? outgoing.RetryVoice(part.Id) : outgoing.RetryUnobserved(part.Id,part.Part)});}
    catch(InvalidOperationException ex){return Results.Conflict(new{error=ex.Message});}
});
app.MapGet("/api/outgoing",()=>new{language=hotkey?.Languages.Current,hotkeyAvailable=hotkey?.Available??false,hotkey=hotkey?.Status,items=outgoing.Recent,stats=outgoing.Stats});
app.MapGet("/api/deepseek/usage",()=>Results.Ok(translators.Spend.Status()));
app.MapPost("/api/deepseek/balance",async()=>{await translators.Spend.RefreshAsync(true);return Results.Ok(translators.Spend.Status());});
app.MapGet("/api/llm/keep-alive",()=>llmKeepAlive.Status);
app.MapPost("/api/llm/keep-alive",async(HttpContext ctx)=>Results.Ok(await llmKeepAlive.WarmOnce(ctx.RequestAborted)));
app.MapPut("/api/terms",(Term[] value,HttpContext ctx)=>{
    var tag=ctx.Request.Headers.IfMatch.ToString();
    if(tag.Length==0)return Results.Json(new{error="此设置页版本过旧，请重新打开后保存词库"},statusCode:428);
    string savedTag;
    try {
        if(!terms.TrySave(value,tag,out savedTag))return Results.Conflict(new{error="另一窗口已保存词库，请合并后重试"});
    } catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) {
        audit.Record("backend",LogKind.RequestRejected,new(FailureType:ex.GetType().Name,HttpStatus:500));
        return Results.Json(new{error="无法写入本机词库。请检查数据目录的写入权限、文件占用及磁盘空间后重试。"},statusCode:500);
    }
    ctx.Response.Headers.ETag=savedTag;engine.ClearCache();
    return Results.Ok(new{count=value.Length});
});
app.MapGet("/api/status",()=>new{engine=engine.Stats,bridgeTraffic,terms=terms.All.Length,requests=translators.Stats,sending=outgoing.Stats,uptimeSeconds=(DateTime.UtcNow-Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds,gameEvidence=Volatile.Read(ref gameEvidence),diagnostics=Diagnostics()});
app.MapGet("/api/diagnostics",()=>Diagnostics(true));
app.MapGet("/api/backups",async(bool? includeLegacy,HttpContext ctx)=>{
    try{return Results.Json(await backupMaintenance.Run(false,includeLegacy??false,null,ctx.RequestAborted));}
    catch(InvalidOperationException ex){return Results.Conflict(new{error=ex.Message});}
});
app.MapPost("/api/backups/cleanup",async(BackupCleanupRequest request,HttpContext ctx)=>{
    // Once confirmed, finish maintenance even if the settings page is closed midway.
    try{return Results.Json(await backupMaintenance.Run(true,request.IncludeLegacy,request.PlanToken,app.Lifetime.ApplicationStopping));}
    catch(InvalidOperationException ex){return Results.Conflict(new{error=ex.Message});}
});
app.MapGet("/api/launch-options",()=>{
    var command=StartupCompatibility.LaunchOption(Environment.ProcessPath!);
    return new{command,normal=command,admin=command,backendElevated,adminCompatible};
});
var gameElevationRequest=new GameElevationRequest();
var canFollowGamePermission=!noShell&&!backendElevated&&installedGame.Length>0&&
    string.Equals(gameExecutable,installedGame,StringComparison.OrdinalIgnoreCase);
bool QueueGameElevation(GameProcessIdentity game,bool manual)
{
    if(!gameElevationRequest.TryBegin(game,manual))return false;
    _=Task.Run(async()=>{
        try{
            if(app.Lifetime.ApplicationStopping.IsCancellationRequested ||
                gamePrivileges.Inspect(force:true).Process!=game)return;

            var restart=new List<string>{
                "--port",port.ToString(),"--https-port",httpsPort.ToString(),"--pairing-file",Path.GetFullPath(pairingPath),
                "--follow-game","--follow-elevated-game",game.Id.ToString(),game.Started.ToString()
            };
            if(args.Contains("--no-hotkey"))restart.Add("--no-hotkey");
            gameElevationRequest.MarkRequested(game);
            audit.Record("backend",LogKind.PrivilegeMismatch,new(Reason:LogReason.ElevationRequired,Stage:"elevation"));
            using var elevated=Process.Start(StartupCompatibility.ElevationInfo(Environment.ProcessPath!,restart.ToArray(),dataDir,owner));
            if(elevated==null)throw new StartupFault("elevation-failed","管理员兼容启动未完成。");
            await elevated.WaitForExitAsync(app.Lifetime.ApplicationStopping);
        }
        catch(OperationCanceledException) when(app.Lifetime.ApplicationStopping.IsCancellationRequested){}
        catch(Exception ex){
            audit.Record("backend",LogKind.StartupFailed,new(Reason:StartupCompatibility.Reason(ex),Stage:"elevation",
                FailureType:ex.GetType().Name,Win32Error:ex is System.ComponentModel.Win32Exception w?w.NativeErrorCode:null));
            if(manual)StartupCompatibility.Notify(ex,false);
        }
        finally{gameElevationRequest.Complete();}
    });
    return true;
}
async Task WatchGamePermission(CancellationToken stopping)
{
    using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
    try{
        do{
            if(gamePrivileges.Inspect().Process is {} game)
                QueueGameElevation(game,manual:false);
        }while(await timer.WaitForNextTickAsync(stopping));
    }
    catch(OperationCanceledException) when(stopping.IsCancellationRequested){}
}
app.MapPost("/api/admin-restart",()=>{
    if(noShell)return Results.Conflict(new{error="无交互模式不会请求管理员权限。"});
    if(backendElevated)return Results.Conflict(new{error="后台已经具有管理员权限，无需再次重启。"});
    if(!canFollowGamePermission||gamePrivileges.Inspect(true).Process is not {} game)
        return Results.Conflict(new{error="只有确认当前 Windows 用户的 Deadlock 正以管理员权限运行时，才能按游戏权限重启后台。"});
    if(!QueueGameElevation(game,manual:true))return Results.Conflict(new{error="正在等待权限确认，请勿重复点击。"});
    return Results.Ok(new{requested=true});
});
app.MapPost("/api/hotkey/reinitialize",()=>{if(hotkey==null)return Results.Conflict(new{error="快捷键监听未启用"});hotkey.Reinitialize();return Results.Ok(new{requested=true});});
app.MapPost("/api/hotkey/test",()=>{if(hotkey==null)return Results.Conflict(new{error="快捷键监听未启用"});hotkey.BeginTest();return Results.Ok(new{seconds=15,count=hotkey.Status.TestDetected});});
app.MapPost("/api/hotkey/recording",(RecordingRequest request)=>{
    if(hotkey==null)return Results.Conflict(new{error="快捷键监听未启用，可使用按键选项设置组合。"});
    try{return Results.Ok(hotkey.BeginRecording(request.InGame));}catch(InvalidOperationException ex){return Results.Conflict(new{error=ex.Message});}
});
app.MapGet("/api/hotkey/recording/{id}",(string id)=>hotkey?.Recording(id) is {} record?Results.Ok(record):Results.NotFound(new{error="录制已结束或被另一窗口替换，请重新开始。"}));
app.MapDelete("/api/hotkey/recording/{id}",(string id)=>{hotkey?.CancelRecording(id);return Results.Ok();});
app.MapPost("/api/diagnostics/export",async()=>{
    try{var path=await DiagnosticExport.Create(dataDir,audit,Diagnostics(true),config.Current);OpenExport(path);return Results.Ok(new{file=path});}
    catch(Exception ex){audit.Record("export",LogKind.ExportFailed,new(FailureType:ex.GetType().Name));return Results.Json(new{error="诊断包导出失败，请检查日志目录写入权限。"},statusCode:500);}
});
app.MapPost("/api/test",async(TestRequest req,HttpContext ctx)=>{
    if(req.Text.Length is <1 or >1024 || (req.Provider!="fast" && req.Provider!="quality") || req.Direction is not ("incoming" or "outgoing")) return Results.BadRequest(new{error="测试输入无效"});
    var (c,revision)=config.Snapshot();
    if(ctx.Request.Headers.TryGetValue(FirstSetupSession.Header,out var guided)){
        if(!firstSetup.IsActive(guided.ToString()))return FirstSetupSession.Gone();
        var expected=ctx.Request.Headers.IfMatch.ToString().Trim('"');
        if(expected.Length==0)return Results.Json(new{error="请先保存翻译配置，再进行试译。"},statusCode:StatusCodes.Status428PreconditionRequired);
        if(expected!=revision)return Results.Conflict(new{error="另一窗口已修改设置，请检查配置后再试译。"});
    }
    var timer=Stopwatch.StartNew();using var expense=translators.Spend.Begin("probe");
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(req.Provider=="quality"?c.LlmTimeoutSeconds:c.FastTimeoutSeconds));
    try { var result=req.Direction=="outgoing"?await translators.TranslateOutgoing(req.Text,c with{OutgoingMode=req.Provider},req.Provider=="fast",timeout.Token):req.Provider=="quality"?await translators.Quality(req.Text,[],c,timeout.Token):await translators.Fast(req.Text,c,timeout.Token);if(req.Provider=="quality")expense.CompletedWithoutCharge();expense.Dispose();return Results.Ok(new{translation=result,elapsedMs=timer.ElapsedMilliseconds,expense=c.DeepSeekCostPopup&&DeepSeekUsage.IsOfficial(c.LlmBaseUrl)?expense.Receipt:null}); }
    catch(OperationCanceledException) {audit.Record("translation",LogKind.TranslationFailed,new(Reason:LogReason.Timeout,Provider:req.Provider=="quality"?"quality":c.FastProvider,Stage:"provider-test",FailureType:"OperationCanceledException",ElapsedMs:timer.ElapsedMilliseconds));return Results.Json(new{error="请求超时",elapsedMs=timer.ElapsedMilliseconds},statusCode:504);}
    catch(Exception ex) {var failure=ex as ProviderRequestException;var h=ex as HttpRequestException;var reason=failure?.Reason??(h?.StatusCode==System.Net.HttpStatusCode.TooManyRequests?LogReason.RateLimit:h?.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden?LogReason.Unauthorized:h!=null?LogReason.Network:LogReason.Other);audit.Record("translation",LogKind.TranslationFailed,new(Reason:reason,Provider:req.Provider=="quality"?"quality":c.FastProvider,Stage:failure?.Stage??"provider-test",HttpStatus:(int?)h?.StatusCode,FailureType:ex.GetType().Name,ElapsedMs:timer.ElapsedMilliseconds));return Results.Json(new{error=failure?.Message??(ex is InvalidOperationException || (ex is InvalidDataException && ex.Message.StartsWith("大模型翻译"))?ex.Message:h?.StatusCode!=null?"翻译服务 HTTP "+(int)h.StatusCode:"网络或服务返回异常，请检查服务配置"),provider=req.Provider=="quality"?"quality":c.FastProvider,stage=failure?.Stage??"provider-test",httpStatus=(int?)h?.StatusCode,failureType=ex.GetType().Name,elapsedMs=timer.ElapsedMilliseconds},statusCode:502);}
});
app.MapPost("/api/stop",(IHostApplicationLifetime life)=>{_ = Task.Run(async()=>{await Task.Delay(300);life.StopApplication();});return Results.Ok();});
var lastOpen=0L;
var gameExchangeGate=new object();
app.MapPost("/game/{key}",(string key,GameRequest req,HttpContext ctx)=>{
    if(!Same(key,pairing) || ctx.Request.Headers.Origin!=Origin(ctx)) return Results.Unauthorized();
    // Keep the receive engine, outgoing queue, focus and diagnostics on one owner.
    // The route is synchronous and never awaits provider requests under this gate.
    lock(gameExchangeGate) {
    if(req.ClientVersion!=null&&(req.ClientVersion.Length>32||!req.ClientVersion.All(c=>char.IsAsciiDigit(c)||c=='.')))throw new ArgumentException("客户端版本字段过长");
    if(req.ClientBuildId!=null&&(req.ClientBuildId.Length>40||req.ClientBuildId.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='.'&&c!='-')))throw new ArgumentException("无效的构建编号");
    var result=engine.Exchange(req.Session,req.Messages??[],req.Poll??[]);
    if(req.BuildText is { } buildState){
        var priorBuildState=Volatile.Read(ref buildTextEvidence);
        if(buildState.ClickToCollectMs.HasValue&&(priorBuildState?.Clicks!=buildState.Clicks||priorBuildState?.ClickToCollectMs==null))
            audit.Record("game",LogKind.TranslationTiming,new(Stage:"build-collect",Count:buildState.Total,ElapsedMs:buildState.ClickToCollectMs,FirstContentMs:buildState.CollectionMs));
        if(buildState.ClickToDispatchMs.HasValue&&(priorBuildState?.Clicks!=buildState.Clicks||priorBuildState?.ClickToDispatchMs==null))
            audit.Record("game",LogKind.TranslationTiming,new(Stage:"build-dispatch",Count:buildState.Total,ElapsedMs:buildState.ClickToDispatchMs));
        if(buildState.Timeouts+buildState.DecodeErrors>(priorBuildState?.Timeouts??0)+(priorBuildState?.DecodeErrors??0))
            audit.Record("game",LogKind.GameEvent,new(Stage:"build-transport",Count:buildState.DecodeErrors,Reason:buildState.Timeouts>(priorBuildState?.Timeouts??0)?LogReason.Timeout:LogReason.InvalidData));
        Volatile.Write(ref buildTextEvidence,buildState);
    }
    if(!engine.IsCurrentSession(req.Session))return Results.Conflict(new{error="stale-session"});
    if(req.OpenSettings && Environment.TickCount64-lastOpen>2000) {lastOpen=Environment.TickCount64;OpenSettings();}
    if(req.Metrics!=null) {
        // Current-process counters only; no synchronous disk I/O on the game bridge.
        Volatile.Write(ref gameEvidence,new EvidenceSnapshot(DateTime.UtcNow,req.Metrics));
        gameMetrics.Accept(req.Session,req.Metrics,Environment.TickCount64);
    }
    if(req.ClientVersion!=null){if(req.ClientVersion!=Volatile.Read(ref clientVersion)&&req.ClientVersion!=BuildInfo.Version)audit.Record("backend",LogKind.ClientVersionMismatch,new(Version:req.ClientVersion));Volatile.Write(ref clientVersion,req.ClientVersion);}
    if(req.ClientBuildId!=null&&req.ClientBuildId!=Volatile.Read(ref clientBuildId)&&req.ClientBuildId!=BuildInfo.Id)audit.Record("backend",LogKind.ClientVersionMismatch,new(Version:req.ClientVersion,BuildId:req.ClientBuildId));
    Volatile.Write(ref clientBuildId,req.ClientBuildId);
    hotkey?.UpdateQuickSession(req.Session,req.ClientBuildId==BuildInfo.Id&&req.MultipartSupported,req.ChatChannel??"");
    Volatile.Write(ref previewClientReady,req.DisplayPreviewSupported?1:0);
    Volatile.Write(ref settingsBackgroundClientReady,req.SettingsBackgroundSupported?1:0);
    if(Interlocked.Exchange(ref clientWasConnected,1)==0)audit.Record("backend",LogKind.ClientConnected,new(Version:req.ClientVersion));
    var logAck=gameLogs.Accept(req.Session,req.Logs??[]);
    hotkey?.UpdateFocus((req.ServerId==null||req.ServerId==audit.RunId)&&req.ChatOpen);
    hotkey?.UpdateSettings((req.ServerId==null||req.ServerId==audit.RunId)&&req.SettingsOpen==true);
    var staleServer=!string.IsNullOrEmpty(req.ServerId)&&req.ServerId!=audit.RunId;
    if(staleServer&&req.Outgoing is {Length:>0})audit.Record("sending",LogKind.SendFailed,new(Reason:LogReason.ServerChanged,Stage:"rejected",Count:req.Outgoing.Length));
    var nativeEditorResult=req.NativeEditor==null?null:nativeEditor.Dispatch(req.NativeEditor,!staleServer&&req.ClientBuildId==BuildInfo.Id&&req.SettingsOpen==true);
    var voiceState=voice?.Exchange(req.Session,req.ClientBuildId==BuildInfo.Id&&!staleServer,req.TeammateSpeaking,req.VoiceInputMatch,req.VoiceShown);
    var dictation=BuildInfo.IsLite?null:hotkey?.Dictation;
    var outgoingResults=outgoing.Exchange(req.Session,staleServer?[]:req.Outgoing??[],staleServer?[]:req.OutgoingSent??[],staleServer?[]:req.OutgoingWaiting??[],staleServer?[]:req.OutgoingRefused??[],staleServer?[]:req.OutgoingPartAcks??[],staleServer?[]:hotkey?.TakeQuickMessages(req.Session)??[],req.MultipartSupported,staleServer?[]:req.OutgoingStatus??[],dictation?.Take(req.Session),dictation?.CanSend==true);
    var (buildSettings,buildRevision)=config.Snapshot();
    var buildTextConfig=new{revision=buildRevision+":"+terms.Revision,enabled=buildSettings.Enabled,autoEnabled=buildSettings.BuildTextAutoEnabled,fastTimeout=buildSettings.FastTimeoutSeconds,qualityTimeout=buildSettings.LlmTimeoutSeconds,contextChars=buildSettings.BuildTextContextChars,backgroundJobs=true,sourceExports=true};
    return Results.Json(new{seq=req.Seq,session=req.Session,serverId=audit.RunId,buildTextConfig=BuildInfo.IsLite?null:buildTextConfig,voice=voiceState,dictation=dictation?.View(req.Session),logAck,nativeEditor=nativeEditorResult,displayPreview=displayPreview.Snapshot(),results=result,outgoing=outgoingResults,translationProgress=translators.Telemetry.Summary,sendHotkeys=req.ClientBuildId==BuildInfo.Id?(req.ServerId==audit.RunId?hotkey?.Languages.Pending(req.Session,req.HotkeySeen,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())??[]:[]):null,sendLanguage=hotkey?.Languages.Current,deepSeekNotice=!BuildInfo.IsLite&&req.ServerId==audit.RunId&&req.ClientBuildId==BuildInfo.Id?translators.Spend.GameNotice(req.DeepSeekNoticeSeen):null,hotkey=hotkey?.PendingSequence(req.ServerId==audit.RunId?req.HotkeySeen:0)??0,hotkeyAvailable=hotkey?.Available??false,capabilities=new[]{"outgoing-status-v1","native-settings-editor","multipart-send","preset-messages","outgoing-display-mode","incoming-scope-all-players","outgoing-party-channel","multilingual-targets","diagnostic-logs","custom-hotkey"},config=new{quickMessagesEnabled=config.Current.OutgoingEnabled&&config.Current.QuickMessages.Any(q=>q.Enabled)&&req.ClientBuildId==BuildInfo.Id,config.Current.Enabled,config.Current.TranslateOwn,config.Current.IncomingScope,config.Current.IncomingShowOwnTranslations,config.Current.IncomingDisplayMode,config.Current.IncomingFeedSeconds,config.Current.IncomingFeedLines,config.Current.IncomingShowHeroName,config.Current.IncomingShowAccountName,config.Current.IncomingHeroNamePosition,config.Current.IncomingOpacity,config.Current.IncomingFeedWidth,config.Current.IncomingFeedPosition,config.Current.IncomingFeedOffsetX,config.Current.IncomingFeedOffsetY,config.Current.FontSize,config.Current.SettingsBackgroundMode,config.Current.Transport,config.Current.ScanIntervalMs,config.Current.OutgoingEnabled,config.Current.OutgoingHotkey,outgoingHotkeyLabel=HotkeyChord.Parse(config.Current.OutgoingHotkey).Label,config.Current.OutgoingTimeoutSeconds,config.Current.OutgoingDisplayMode,config.Current.OutgoingSeparateBilingual,config.Current.OutgoingSplitLong,config.Current.OutgoingQueueLimit,config.Current.OutgoingUseContext,config.Current.IncomingTargetLanguage,config.Current.IncomingCustomLanguage,config.Current.IncomingCustomLanguageCode,config.Current.OutgoingTargetLanguage,config.Current.OutgoingCustomLanguage,config.Current.OutgoingCustomLanguageCode},configuredLlm=config.Secret("llm").Length>0});
    }
});
// Separate from the chat queue so a build description cannot delay chat polling.
if(!BuildInfo.IsLite){
app.MapGet("/build-text/{key}",(string key)=>{
    if(!Same(key,pairing)) return Results.NotFound();
    return Results.Content(BuildTextBridge.Page,"text/html; charset=utf-8");
});
app.MapPost("/build-text/{key}",async(string key,BuildTextRequest input,HttpContext ctx)=>{
    if(!Same(key,pairing)||ctx.Request.Headers.Origin!=Origin(ctx))return Results.Unauthorized();
    if(input.Job is not null && (input.Job.Length!=32||!input.Job.All(Uri.IsHexDigit)))return Results.BadRequest();
    var revision=config.Snapshot().Revision+":"+terms.Revision;
    if(input.Action=="source-prepare"){
        if(!config.Current.Enabled||input.Build is not {Length:>0 and <=1000})return Results.BadRequest();
        if(input.Groups is {Length:>96} || input.Groups?.Any(group=>group?.Name is null or {Length:>6000}||group.Note is null or {Length:>6000})==true ||
            input.Groups?.Sum(group=>group.Name.Length+group.Note.Length)>48000 || input.Description?.Length>6000)return Results.BadRequest();
        if(!string.IsNullOrEmpty(input.Revision)&&input.Revision!=revision)return Results.Json(new{id=input.Id,revision,error="settings-changed"});
        try {
            if(input.BuildId is >0&&input.BuildVersion is >0){
                var found=await localBuilds!.Find(input.Build,input.BuildId,input.Groups??[],ctx.RequestAborted,input.Description??"");
                if(found.Build is LocalHeroBuild cached&&cached.Version==input.BuildVersion&&cached.Name.Trim().Equals(input.Build.Trim(),StringComparison.Ordinal))
                    return Results.Json(new{id=input.Id,revision,capture=buildSourceCapture!.AcceptLocal(cached)});
            }
            var capture=await buildSourceCapture!.Prepare(input.Build,input.BuildId,input.BuildVersion);
            return Results.Json(new{id=input.Id,revision,capture});
        }catch(InvalidOperationException){return Results.Json(new{id=input.Id,revision,error="clipboard-busy"});}
    }
    if(input.Action=="source-read"&&input.Source is {Length:32} token&&token.All(Uri.IsHexDigit))
        return Results.Json(new{id=input.Id,revision,capture=await buildSourceCapture!.Read(token)});
    if(input.Job is string jobKey && input.Action is "poll" or "cancel"){
        if(!string.IsNullOrEmpty(input.Revision)&&input.Revision!=revision)
            return Results.Json(new{id=input.Id,revision,error="settings-changed"});
        var job=buildTextJobs!.Find(jobKey,revision);
        if(input.Action=="cancel")job?.Cancel();
        return Results.Json(job?.Snapshot(input.Cursor,input.Id)??new{id=input.Id,revision,error="job-missing"});
    }
    var completeSourceStart=input.Action=="start"&&input.LoadPlan&&input.Source is {Length:64};
    if(input.Texts is not {Length: <=512} || input.Texts.Length==0&&!completeSourceStart || (input.Action!="list"&&input.Texts.Length>96) ||
        (!input.CacheOnly&&!input.LoadPlan&&input.Action!="list"&&input.Texts.Length>12) ||
        input.Texts.Any(text=>text==null||text.Length>6000) ||
        input.Texts.Sum(text=>text.Length)>(input.Action=="list"?512000:input.CacheOnly||input.LoadPlan?48000:6000) || input.Context?.Length>12000 || input.Build?.Length>1000 ||
        input.Fingerprint is not null and not {Length:64} || input.Fingerprint?.All(Uri.IsHexDigit)==false ||
        input.Groups is {Length:>96} || input.Groups?.Any(group=>group?.Name is null or {Length:>6000}||group.Note is null or {Length:>6000})==true ||
        input.Groups?.Sum(group=>group.Name.Length+group.Note.Length)>48000 || input.Description?.Length>6000)
        return Results.BadRequest();
    if(input.Action=="start"&&input.Job is string newKey&&input.LoadPlan){
        if(string.IsNullOrWhiteSpace(input.Build))return Results.BadRequest();
        if(!config.Current.Enabled||!string.IsNullOrEmpty(input.Revision)&&input.Revision!=revision)
            return Results.Json(new{id=input.Id,revision,error="settings-changed"});
        var source=input.Source!=null?buildSourceCapture!.Find(input.Source):null;
        if(input.Source!=null&&source==null)return Results.Json(new{id=input.Id,revision,error="source-expired"});
        if(input.Automatic&&source!=null&&BuildTextJobs.IsChinesePlan(source))return Results.Json(new{id=input.Id,revision,error="chinese-plan"});
        var accepted=buildTextJobs!.Start(newKey,revision,job=>RunBuildJob(input,job,source),
            source==null?null:source.Fingerprint+":"+revision);
        return Results.Json(new{id=input.Id,revision,accepted,error=accepted?null:"busy"});
    }
    if(input.Action=="list"&&input.Job is string listKey){
        if(!config.Current.Enabled||input.Revision!=revision)return Results.Json(new{id=input.Id,revision,error="settings-changed"});
        var identity=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input.Texts)))+":"+revision;
        return Results.Json(new{id=input.Id,revision,accepted=buildTextJobs!.Start(listKey,revision,job=>RunBuildJob(input,job),identity,1)});
    }
    if(input.Action=="note"&&input.Job is string noteKey&&input.ParentJob is string parentKey&&input.Texts.Length==1){
        if(!config.Current.Enabled||input.Revision!=revision)return Results.Json(new{id=input.Id,revision,error="settings-changed"});
        var parent=buildTextJobs!.Find(parentKey,revision)?.Plan;
        if(parent==null)return Results.Json(new{id=input.Id,revision,error="job-missing"});
        var accepted=buildTextJobs!.Start(noteKey,revision,job=>RunBuildJob(input,job,null,parent));
        return Results.Json(new{id=input.Id,revision,accepted,error=accepted?null:"busy"});
    }
    return await RunBuildRequest(input,ctx.RequestAborted);
});

async Task RunBuildJob(BuildTextRequest input,BuildTextJobs.Job job,LocalHeroBuild? source=null,BuildJobPlan? parent=null){
    using var expense=translators.Spend.Begin("build");
    var token=job.WorkToken;
    async Task<JsonElement> Execute(BuildTextRequest request,BuildSourceField[]? fields=null,bool protectNames=false){
        for(var attempt=0;;attempt++){
            token.ThrowIfCancellationRequested();
            var result=await RunBuildRequest(request with{Revision=job.Revision},token,fields,protectNames);
            var json=JsonSerializer.SerializeToElement((result as IValueHttpResult)?.Value,ConfigStore.Json);
            if(json.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid build response");
            if(!json.TryGetProperty("error",out var error)||error.GetString()!="busy"||attempt==79)return json;
            await Task.Delay(TimeSpan.FromMilliseconds(750),token);
        }
    }
    BuildJobPlan? plan=null;
    if(parent!=null) plan=parent with{Texts=input.Texts,Groups=null};
    else if(source!=null)plan=new(source.Name,BuildTextJobs.PrioritizeSource(source,input.Texts),source.Groups,source.Fingerprint,false,source.Fields,true);
    else if(input.Action=="list"){
        var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input.Texts)));
        plan=new("Build browser list",input.Texts.Distinct(StringComparer.Ordinal).ToArray(),null,fingerprint,true);
    }
    else {
        var lookup=await Execute(input);
        if(lookup.TryGetProperty("planStatus",out var status)&&status.GetString() is "not-found" or "mismatch" or "cache-changing"){
            await Task.Delay(600,token);
            lookup=await Execute(input);
        }
        if(lookup.TryGetProperty("error",out var lookupError)){job.Fail(lookupError.GetString()??"unavailable");return;}
        if(lookup.TryGetProperty("plan",out var stored)&&stored.ValueKind==JsonValueKind.Object){
            var title=stored.GetProperty("name").GetString()!;
            var full=stored.GetProperty("texts").Deserialize<string[]>(ConfigStore.Json)!;
            var visible=new HashSet<string>(input.Texts,StringComparer.Ordinal);
            var extra=input.Texts.Where(text=>!full.Contains(text,StringComparer.Ordinal)&&LocalBuildCatalog.Canonical(text)!=LocalBuildCatalog.Canonical(title));
            var ordered=full.Where(visible.Contains).Concat(extra).Concat(full.Where(text=>!visible.Contains(text))).Prepend(title).Distinct(StringComparer.Ordinal).ToArray();
            plan=new(title,ordered,stored.GetProperty("groups").Deserialize<BuildVisibleGroup[]>(ConfigStore.Json),stored.GetProperty("fingerprint").GetString()!,false);
        }else if(lookup.TryGetProperty("fallback",out var fallback)&&fallback.GetString() is string fingerprint){
            plan=new(input.Build!,input.Texts.Distinct(StringComparer.Ordinal).ToArray(),null,fingerprint,true);
        }
    }
    if(plan==null){job.Fail("unavailable");return;}
    job.SetPlan(plan);
    var context=string.Join('\n',parent?.Texts??plan.Texts);
    var contextChars=config.Current.BuildTextContextChars;
    if(context.Length>contextChars)context=context[..contextChars];
    var request=input with{LoadPlan=false,Build=plan.Name[..Math.Min(1000,plan.Name.Length)],Fingerprint=plan.Fingerprint,
        Groups=null,Description=null,Context=null,IncludeSnapshot=false};
    if(source!=null)request=request with{Fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("source-v2:"+LocalBuildCatalog.LocateCurrentCache()+":"+source.Id+":"+source.Hero+(buildSourceCapture!.NeedsCacheRefresh(source)?":title-checked-v3":""))))};
    else if(input.Action=="list")request=request with{Fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("browser-titles-v2")))};
    var missing=new List<string>();
    var refine=new System.Collections.Concurrent.ConcurrentDictionary<string,byte>(StringComparer.Ordinal);
    foreach(var batch in BuildTextJobs.Batches(plan.Texts,48,10000)){
        var cached=await Execute(request with{Texts=batch,CacheOnly=true},plan.Fields);
        if(cached.TryGetProperty("error",out var error)){job.Fail(error.GetString()??"unavailable");return;}
        job.Apply(batch,cached,false);
        var values=cached.GetProperty("translations");
        for(var i=0;i<batch.Length;i++)if(values[i].ValueKind==JsonValueKind.Null)missing.Add(batch[i]);
        foreach(var index in cached.GetProperty("refineIndices").EnumerateArray())refine.TryAdd(batch[index.GetInt32()],0);
    }
    async Task TranslateBatch(string[] batch,bool refining,int attempt=0){
        await buildTextJobs!.WaitTurn(job,token);
        var translated=await Execute(request with{Texts=batch,CacheOnly=false,Refine=refining,Context=context},plan.Fields,protectNames:attempt>0);
        token.ThrowIfCancellationRequested();
        if(translated.TryGetProperty("error",out var error)){
            var code=error.GetString();
            if(code is "settings-changed" or "disabled" or "busy"){job.Fail(code);job.Cancel();return;}
            if(code is "batch-incomplete" or "timeout" && batch.Length>1 && attempt<2){
                var middle=batch.Length/2;
                await TranslateBatch(batch[..middle],refining,attempt+1);
                if(!job.HasError)await TranslateBatch(batch[middle..],refining,attempt+1);
            }else job.FailedFields(batch.Length);
            return;
        }
        job.Apply(batch,translated,refining);
        var missingFields=batch.Where((_,index)=>translated.GetProperty("translations")[index].ValueKind==JsonValueKind.Null).ToArray();
        if(missingFields.Length>0){
            if(attempt<2)await TranslateBatch(missingFields,refining,attempt+1);
            else job.FailedFields(missingFields.Length);
        }
        if(!refining&&translated.GetProperty("refine").GetBoolean())foreach(var text in batch)refine.TryAdd(text,0);
    }
    if(missing.Count>0||refine.Count>0)job.BeginTranslation();
    await BuildTextJobs.RunBatches(BuildTextJobs.Batches(missing,12,3500),batch=>TranslateBatch(batch,false),()=>job.HasError,token);
    if(job.HasError)return;
    await BuildTextJobs.RunBatches(BuildTextJobs.Batches(refine.Keys,12,3500),batch=>TranslateBatch(batch,true),()=>job.HasError,token);
    if(!job.HasError&&missing.Count==0&&refine.Count==0&&config.Current.BuildTextMode is "quality" or "hybrid")expense.CompletedWithoutCharge();
}

async Task<IResult> RunBuildRequest(BuildTextRequest input,CancellationToken requestAborted,BuildSourceField[]? promptFields=null,bool protectNames=false){
    var (settings,configRevision)=config.Snapshot();
    var termRevision=terms.Revision;
    var glossary=terms.Fingerprint;
    var revision=configRevision+":"+termRevision;
    IResult ReplyError(string error)=>Results.Json(new{id=input.Id,revision,error});
    if(!settings.Enabled)return ReplyError("disabled");
    if(!string.IsNullOrEmpty(input.Revision)&&input.Revision!=revision)return ReplyError("settings-changed");
    var holdsSlot=!input.LoadPlan&&!input.CacheOnly;
    if(holdsSlot&&!buildTextSlot.Wait(0))return ReplyError("busy");
    var batchTimer=Stopwatch.StartNew();
    var completedBatch=false;
    var localFields=0;
    try{
        if(input.LoadPlan){
            if(string.IsNullOrWhiteSpace(input.Build))return Results.BadRequest();
            var selection=await localBuilds!.Find(input.Build,input.BuildId,input.Groups??[],requestAborted,input.Description??"");
            completedBatch=selection.Build!=null;
            localFields=selection.Build?.Texts.Length??0;
            var fallback=input.Groups!=null
                ?Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{input.Build,input.BuildId,input.Description,input.Groups,input.Texts})))
                :null;
            var plan=selection.Build;
            return Results.Json(new{id=input.Id,revision,planStatus=selection.Status,fallback,plan=plan==null?null:new{
                id=plan.Id,hero=plan.Hero,version=plan.Version,name=plan.Name,texts=plan.Texts,groups=plan.Groups,fingerprint=plan.Fingerprint}});
        }
        var profile=BuildTextProfile.Resolve(settings);
        var useChineseRanks=TranslationLanguages.Incoming(profile.Fast).ChineseGlossary;
        var quality=profile.Mode=="quality"||(profile.Mode=="hybrid"&&input.Refine);
        var context=input.Context??"";
        if(context.Length>settings.BuildTextContextChars)context=context[..settings.BuildTextContextChars];
        var scope=(input.Fingerprint is string fingerprint?"scheme:"+fingerprint.ToUpperInvariant():BuildTextCache.Scope(input.Build??"",context))+":"+settings.BuildTextContextChars;
        var fastPlan=BuildTextCache.PlanKey(scope,profile,false,glossary);
        var qualityPlan=BuildTextCache.PlanKey(scope,profile,true,glossary);
        var legacyContext=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context)));
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(quality?settings.LlmTimeoutSeconds:settings.FastTimeoutSeconds));
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        var misses=new List<(string Text,string Key)>();
        var refineTexts=new HashSet<string>(StringComparer.Ordinal);
        var cacheHits=0;
        var localHits=0;
        var migrated=false;
        bool NormalizeCachedRank(string text,string key,ref string? value){
            if(!useChineseRanks||value is null)return true;
            if(!BuildRankNames.TryNormalize(text,value,out var localized))return false;
            if(localized!=value){value=localized;buildTextCache!.Store(key,localized);migrated=true;}
            return true;
        }
        bool ReadCached(string text,bool refined,out string? value){
            var isTitle=BuildTextLanguage.FieldKind(text,input.Build,promptFields,input.Action=="list")=="title";
            var key=BuildTextCache.Key(text,profile,refined,glossary,refined?scope:null,isTitle);
            if(buildTextCache!.TryGet(key,out value)){
                if(!NormalizeCachedRank(text,key,ref value))return false;
                migrated|=buildTextCache!.Remember(refined?qualityPlan:fastPlan,text,key);return true;
            }
            // Old cache entries have no source metadata. Reuse them when the
            // original context still matches, then add the stable namespace.
            if(isTitle||!refined||input.Fingerprint!=null||!buildTextCache!.TryGet(BuildTextCache.Key(text,profile,true,glossary,legacyContext),out value)||
                !NormalizeCachedRank(text,key,ref value))return false;
            buildTextCache!.Store(key,value!);
            buildTextCache!.Remember(qualityPlan,text,key);migrated=true;return true;
        }
        foreach(var text in input.Texts.Select(text=>text.Trim()).Distinct(StringComparer.Ordinal)){
            if(!text.Any(char.IsLetter)){values[text]="";continue;}
            var kind=BuildTextLanguage.FieldKind(text,input.Build,promptFields,input.Action=="list");
            if(useChineseRanks){
                if(BuildRankNames.TryExact(text,out var rank)){
                    values[text]=rank;localHits++;continue;
                }
                if(kind=="item-note"&&BuildTextLanguage.TryItemStats(text,out var stats)){
                    values[text]=stats;localHits++;continue;
                }
                if((kind is "group-name" or "text")&&BuildTextLanguage.TryLabel(text,out var label)){
                    var prepared=terms.Prepare(text,profile.Fast.BilingualNames);
                    if(prepared.Map.Count==0&&!prepared.Hints.Any(hint=>hint.Source.Equals(text,StringComparison.OrdinalIgnoreCase))){
                        values[text]=label;localHits++;continue;
                    }
                }
            }
            var isTitle=kind=="title";
            var cacheKey=BuildTextCache.Key(text,profile,quality,glossary,quality?scope:null,isTitle);
            if(profile.Mode=="hybrid"&&!quality){
                if(ReadCached(text,true,out var refined)){values[text]=refined!;cacheHits++;continue;}
                refineTexts.Add(text);
            }
            if(ReadCached(text,quality,out var cached)){values[text]=cached!;cacheHits++;}
            else misses.Add((text,cacheKey));
        }
        var hasLlm=config.Secret("llm").Length>0;
        if(input.CacheOnly){
            if(migrated)buildTextCache!.Flush();
            completedBatch=true;
            var snapshot=new Dictionary<string,BuildTextCached>(StringComparer.Ordinal);
            void AddSnapshot(string plan,bool refine){
                foreach(var (text,value) in buildTextCache!.Snapshot(plan)){
                    if(!useChineseRanks)snapshot[text]=new(value,refine);
                    else if(BuildRankNames.TryNormalize(text,value,out var localized))snapshot[text]=new(localized,refine);
                }
            }
            if(input.IncludeSnapshot&&profile.Mode!="quality")
                AddSnapshot(fastPlan,profile.Mode=="hybrid"&&hasLlm);
            if(input.IncludeSnapshot&&profile.Mode!="fast")
                AddSnapshot(qualityPlan,false);
            return Results.Json(new{id=input.Id,revision,
                translations=input.Texts.Select(text=>values.TryGetValue(text.Trim(),out var value)?value:null).ToArray(),
                cacheHits,localHits,translated=0,refine=false,snapshot,
                refineIndices=input.Texts.Select((text,index)=>(text,index))
                    .Where(item=>hasLlm&&values.ContainsKey(item.text.Trim())&&refineTexts.Contains(item.text.Trim())).Select(item=>item.index).ToArray()});
        }
        if(misses.Count!=0){
            var source=misses.Select(item=>item.Text).ToArray();
            var partial=quality&&(input.Action is "start" or "list" or "note");
            var results=quality?await translators.TranslateBuildQuality(source,context,profile,timeout.Token,partial,input.Build,promptFields,input.Action=="list",protectNames)
                :await translators.TranslateBuildFast(source,profile.Fast,timeout.Token);
            var latest=config.Snapshot().Revision+":"+terms.Revision;
            if(latest!=revision)return Results.Json(new{id=input.Id,revision=latest,error="settings-changed"});
            if(results.Length!=source.Length||!partial&&results.Any(string.IsNullOrWhiteSpace))
                return ReplyError(input.Action is "start" or "note"?"batch-incomplete":"unavailable");
            for(var i=0;i<results.Length;i++){
                if(string.IsNullOrWhiteSpace(results[i]))continue;
                var value=results[i].Trim();
                if(useChineseRanks){
                    if(!BuildRankNames.TryNormalize(source[i],value,out var localized))continue;
                    value=localized;
                }
                values[source[i]]=value==source[i]?"":value;
                buildTextCache!.Store(misses[i].Key,values[source[i]]);
                buildTextCache!.Remember(quality?qualityPlan:fastPlan,source[i],misses[i].Key);
            }
            buildTextCache!.Flush();
        }else if(migrated){
            buildTextCache!.Flush();
        }
        completedBatch=true;
        return Results.Json(new{id=input.Id,revision,translations=input.Texts.Select(text=>values.GetValueOrDefault(text.Trim())).ToArray(),
            cacheHits,localHits,translated=misses.Count(item=>values.ContainsKey(item.Text)),refine=refineTexts.Count>0&&hasLlm});
    }catch(FastProviderBusyException){return ReplyError("busy");}
    catch(OperationCanceledException) when(requestAborted.IsCancellationRequested){throw;}
    catch(Exception ex) when(ex is not OutOfMemoryException){
        var reason=ex switch{OperationCanceledException=>LogReason.Timeout,TranslationOutputException output=>output.Reason,
            ProviderRequestException provider=>provider.Reason,HttpRequestException=>LogReason.Network,JsonException or InvalidDataException=>LogReason.InvalidData,_=>LogReason.Other};
        audit.Record("translation",LogKind.TranslationFailed,new(Reason:reason,Stage:"build-translate",Count:input.Texts.Length));
        return ReplyError(ex is OperationCanceledException?"timeout":input.Action is "start" or "list" or "note" && ex is (InvalidDataException or JsonException or TranslationOutputException)?"batch-incomplete":"unavailable");
    }
    finally{
        audit.Record("translation",LogKind.TranslationTiming,new(Stage:input.LoadPlan?"build-local":input.CacheOnly?"build-cache":"build-translate",
            Count:input.LoadPlan?localFields:input.Texts.Length,ElapsedMs:batchTimer.Elapsed.TotalMilliseconds,Flag:completedBatch));
        if(holdsSlot)buildTextSlot.Release();
    }
}
}
app.MapGet("/bridge/{key}",(string key)=>{
    if(!Same(key,pairing)) return Results.NotFound();
    // Fragment navigation reuses one document; navigation mode remains available for engine compatibility.
    var script="""
<!doctype html><meta charset="utf-8"><title>DLT:ready</title><script>
let busy=false, last='';
async function dispatch(){
 const raw=location.hash ? decodeURIComponent(location.hash.slice(1)) : new URLSearchParams(location.search).get('d');
 if(!raw||raw===last||busy)return; busy=true;last=raw;
 try{const data=JSON.parse(raw);
 const res=await fetch('/game/PAIRING',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});
 if(!res.ok)throw new Error('HTTP '+res.status);
 document.title='DLT:'+JSON.stringify(await res.json());
 }catch(e){document.title='DLT:'+JSON.stringify({error:'bridge-request-failed'});}finally{busy=false;dispatch();}
}
addEventListener('hashchange',dispatch);dispatch();
</script>
""".Replace("PAIRING",pairing);
    return Results.Content(script,"text/html; charset=utf-8");
});
app.MapPost("/control/{key}/settings",(string key,HttpContext ctx)=>{if(!Same(key,pairing) || (ctx.Request.Headers.Origin.Count>0 && ctx.Request.Headers.Origin!=Origin(ctx)))return Results.NotFound();if(!CanOpenDesktop())return Results.Conflict();OpenSettings();return Results.Ok();});
app.MapGet("/menu/{key}",(string key)=>{
    if(!Same(key,pairing)) return Results.NotFound();
    return Results.Content("<!doctype html><meta charset=\"utf-8\"><title>DLTMENU:loading</title><script>fetch('/control/"+pairing+"/settings',{method:'POST'}).then(r=>{document.title=r.ok?'DLTMENU:opened':'DLTMENU:error';}).catch(()=>document.title='DLTMENU:error');</script>","text/html; charset=utf-8");
});
app.MapPost("/control/{key}/session",(string key,HttpContext ctx)=>{if(!Same(key,pairing) || (ctx.Request.Headers.Origin.Count>0 && ctx.Request.Headers.Origin!=Origin(ctx)))return Results.NotFound();return Results.Ok(new{url=SettingsUrl()});});
app.MapPost("/control/{key}/first-setup",(string key,FirstSetupControlRequest request,HttpContext ctx)=>{
    if(!Same(key,pairing) || ctx.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
        ctx.Request.Headers.ContainsKey("Origin") || ctx.Request.Headers.ContainsKey("Sec-Fetch-Site") || ctx.Request.Headers["X-DLT-Request"]!="1")return Results.NotFound();
    if(!InstanceCoordinator.Matches(request.Scope,instanceScope))return Results.Conflict();
    if(!FirstSetupSession.IsId(request.Id))return FirstSetupSession.Gone();
    var admission=firstSetup.Admit(request.Id);
    if(admission==FirstSetupSession.Admission.Gone)return FirstSetupSession.Gone();
    if(admission==FirstSetupSession.Admission.Busy)return Results.Conflict();
    // Only the installation's pinned HTTPS connection may acquire the setup cookie here.
    if(ctx.Request.IsHttps)SetSessionCookie(ctx);
    return Results.Ok(new{active=true,alreadyActive=admission==FirstSetupSession.Admission.AlreadyActive,
        lite=BuildInfo.IsLite, buildId=BuildInfo.Id});
});
app.MapPost("/control/{key}/instance",(string key,InstanceScope requested,HttpContext ctx)=>{
    if(!Same(key,pairing)||(ctx.Request.Headers.Origin.Count>0&&ctx.Request.Headers.Origin!=Origin(ctx)))return Results.NotFound();
    return InstanceCoordinator.Matches(requested,instanceScope)?Results.Ok(new InstanceInfo(BuildInfo.Version,backendElevated,!backendElevated,true)):Results.Conflict();
});
app.MapPost("/control/{key}/admin-handoff",(string key,InstanceScope requested,HttpContext ctx)=>{
    if(!Same(key,pairing)||(ctx.Request.Headers.Origin.Count>0&&ctx.Request.Headers.Origin!=Origin(ctx)))return Results.NotFound();
    if(backendElevated||!InstanceCoordinator.Matches(requested,instanceScope))return Results.Conflict();
    audit.Record("backend",LogKind.AdminHandoff,new(Stage:"handoff"));
    _=Task.Run(async()=>{await Task.Delay(300);app.Lifetime.StopApplication();});return Results.Ok();
});
app.MapPost("/control/{key}/permission-handoff",(string key,InstanceScope requested,HttpContext ctx)=>{
    if(!Same(key,pairing)||(ctx.Request.Headers.Origin.Count>0&&ctx.Request.Headers.Origin!=Origin(ctx)))return Results.NotFound();
    if(!InstanceCoordinator.Matches(requested,instanceScope))return Results.Conflict();
    audit.Record("backend",LogKind.AdminHandoff,new(Stage:"handoff"));
    _=Task.Run(async()=>{await Task.Delay(300);app.Lifetime.StopApplication();});return Results.Ok();
});
app.MapPost("/control/{key}/follow-game",(string key,HttpContext ctx)=>{
    if(!Same(key,pairing) || (ctx.Request.Headers.Origin.Count>0 && ctx.Request.Headers.Origin!=Origin(ctx)))return Results.NotFound();
    if(gameExecutable.Length==0)return Results.Conflict();
    gameLifecycle.Arm();return Results.Ok();
});
try {
    await app.StartAsync();
} catch(IOException){
    // A startup race may remain. Never attach to an unverified listener.
    _=await InstanceCoordinator.Prepare(localControl,controlOrigin,pairing,instanceScope,requiredElevation,backendElevated)
        ??throw new StartupFault("port-busy","本地 HTTP 或 HTTPS 端口已被占用。请导出日志检查，不会关闭其他程序。");
    await ReuseInstance();
    return;
}
if(followGame)gameLifecycle.Arm();else gameLifecycle.Observe();
if(firstSetupId is { } id){
    firstSetup.Admit(id);
}else if(settingsRequested && CanOpenDesktop())OpenSettings();
LaunchRequestedGame();
try { Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal; }catch { }
var permissionWatch=canFollowGamePermission?WatchGamePermission(app.Lifetime.ApplicationStopping):Task.CompletedTask;
await app.WaitForShutdownAsync();
await permissionWatch;
gameMetrics.Stop();audit.Record("backend",LogKind.Stopped);

} catch(Exception ex){audit.Record("backend",LogKind.StartupFailed,new(Reason:StartupCompatibility.Reason(ex),Stage:steamMarker>=0?"steam":ex is StartupFault?"instance":"startup",FailureType:ex.GetType().Name,Win32Error:ex is System.ComponentModel.Win32Exception w?w.NativeErrorCode:null));await audit.FlushAsync();StartupCompatibility.Notify(ex,noShell);Environment.ExitCode=1;}
public record BuildTextEvidence(int Controls,int Readers,int Clicks,bool Enabled,bool Error,int Total,int Done,int Failed,bool Pending,int CacheHits=0,int Translated=0,double CollectionMs=0,int Collections=0,double? ClickToCollectMs=null,double? ClickToDispatchMs=null,int SentParts=0,int ReceivedParts=0,int MaxReplyChars=0,int DecodeErrors=0,int Timeouts=0);
public record BuildTextRequest(int Id,string[] Texts,string? Context,string? Revision,bool Refine=false,string? Build=null,bool CacheOnly=false,bool LoadPlan=false,uint? BuildId=null,bool IncludeSnapshot=true,BuildVisibleGroup[]? Groups=null,string? Description=null,string? Fingerprint=null,string? Job=null,string? Action=null,int Cursor=0,string? ParentJob=null,string? Source=null,uint? BuildVersion=null,bool Automatic=false);
public record TestRequest(string Provider,string Text,string Direction="incoming");
public record RecordingRequest(bool InGame=false);
public record Metrics(int Scans,int Rows,int Submitted,int Rendered,int Bridges,int Errors,double MaxScanMs,int RegularRows=0,int HudRows=0,int LobbyRows=0,int SkippedSelf=0,int SkippedUnknown=0,int SendAttempts=0,int SendErrors=0,int ChannelWaits=0,int ChannelRetargets=0,int ChannelFaults=0,int HotkeyDrops=0,int ClassChannelReads=0,int LocalEchoReused=0,int HudContainers=0,int HudRebinds=0,int HudRendered=0,int HudRecovered=0,int HudHostRepairs=0,int HudHiddenRepairs=0,int HudBindings=0,int HudExpiredResults=0,int HudDeferredScans=0,int GameLogDrops=0,int HudWaits=0,int HudRetryRecovered=0,int HudNativeExpired=0,int HudPanelGone=0,int HudRetryDropped=0,int FeedRendered=0,int FeedExpired=0,int FeedDropped=0,PerformanceSample? Performance=null);
public record GameRequest(string Session,int Seq,Incoming[]? Messages,string[]? Poll,bool OpenSettings=false,Metrics? Metrics=null,bool ChatOpen=false,long HotkeySeen=0,OutgoingInput[]? Outgoing=null,string[]? OutgoingSent=null,string[]? OutgoingWaiting=null,OutgoingRefusal[]? OutgoingRefused=null,string? ClientVersion=null,GameLogEvent[]? Logs=null,string? ServerId=null,bool? SettingsOpen=null,bool DisplayPreviewSupported=false,string? ClientBuildId=null,bool MultipartSupported=false,OutgoingPartAck[]? OutgoingPartAcks=null,string? ChatChannel=null,NativeEditorCommand? NativeEditor=null,OutgoingStatus[]? OutgoingStatus=null,bool SettingsBackgroundSupported=false,BuildTextEvidence? BuildText=null,long DeepSeekNoticeSeen=0,bool? TeammateSpeaking=null,bool VoiceInputMatch=false,VoiceShown[]? VoiceShown=null);

public record EvidenceSnapshot(DateTime At,Metrics Metrics);
