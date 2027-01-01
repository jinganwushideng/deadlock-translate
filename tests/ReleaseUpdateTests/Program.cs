using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeadlockTranslate;

if (args.Length > 0) {
    if (args.Length != 4 || args[0] != "--replay-delta")
        throw new ArgumentException("Expected --replay-delta <base.exe> <target.exe> <patch.dltpatch>");
    await DeltaChecks.Replay(args[1], args[2], args[3]);
    return;
}

var root = Path.Combine(Path.GetTempPath(), "DLT-update-fixture-" + Guid.NewGuid().ToString("N"));
var clock = DateTimeOffset.UtcNow;
var fixture = new Fixture();
void Check(bool condition,string message){if(!condition)throw new Exception(message);Console.WriteLine("PASS "+message);}
async Task WaitDownload(ReleaseUpdates service){
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while(service.Status().Download=="downloading")await Task.Delay(20,timeout.Token);
}
async Task WaitForQueuedInstaller(ReleaseUpdates service)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while (service.Status().Queue?.State is "checking" or "downloading")
        await Task.Delay(20, timeout.Token);
    Check(service.Status().Queue?.State == "waiting", "verified queued update waits for game exit");
}
try {
    Check(ReleaseUpdates.ParseVersion("v0.7.3") == ReleaseUpdates.ParseVersion("0.7.3.0"), "normalizes three/four part versions");
    Check(ReleaseUpdates.ParseVersion("v0.7.3-beta.1") == null, "rejects prerelease tags");
    using(var service = new ReleaseUpdates(root, "0.7.2", fixture, ()=>clock)){
        var view = await service.Check(true,default);
        Check(view.Available && view.Version=="0.7.3.1", "new official release is reported");
        await service.Check(true,default);
        Check(fixture.Checks==1 && fixture.MirrorCalls==0,"successful GitHub checks do not contact mirrors");
        service.Dismiss();Check(!service.Status().Available,"dismissal hides that version reminder");
        service.StartDownload();await WaitDownload(service);
        Check(service.Status().Download=="ready","matches size, checksum and asset digest");
        File.Delete(Directory.EnumerateFiles(root, "*.exe", SearchOption.AllDirectories).Single());
        fixture.Corrupt=true;
        service.StartDownload();await WaitDownload(service);
        Check(service.Status().Download=="failed","rejects corrupted download");
        fixture.Corrupt=false;fixture.Block=true;
        service.StartDownload();service.CancelDownload();await WaitDownload(service);
        Check(service.Status().Download=="cancelled","cancellation does not leave a downloadable partial file");
    }
    var installedRoot = Path.Combine(root, "installed");
    Directory.CreateDirectory(installedRoot);
    var record = Path.Combine(installedRoot, "install-manifest.json");
    File.WriteAllText(record, """{"version":"0.7.2"}""");
    foreach (bool alterInstaller in new[] { false, true })
    {
        int playing = 1;
        var starts = new List<string[]>();
        var gameRunning = () => Volatile.Read(ref playing) == 1;
        using var launcher = new ReleaseUpdates(Path.Combine(root, "queue-" + alterInstaller), "0.7.2", new Fixture(), () => clock);
        Check(launcher.QueueUpdate(installedRoot, default, gameRunning, start => starts.Add(start.ArgumentList.ToArray())), "one in-game request queues an update");
        Check(!launcher.QueueUpdate(installedRoot, default, gameRunning), "a second click cannot enqueue another installer");
        await WaitForQueuedInstaller(launcher);
        Check(starts.Count == 0, "no installer starts during a game");
        if (alterInstaller)
        {
            var package = Directory.EnumerateFiles(root, "DeadlockTranslate-Setup-*.exe", SearchOption.AllDirectories)
                .Single(path => path.Contains("queue-True"));
            File.WriteAllText(package, "changed");
        }
        Volatile.Write(ref playing, 0);
        await launcher.WaitForQueuedHandoff().WaitAsync(TimeSpan.FromSeconds(10));
        if (alterInstaller)
            Check(starts.Count == 0 && launcher.Status().Queue?.State == "failed", "a changed cached installer cannot launch after game exit");
        else
            Check(launcher.QueuedInstallerLaunched && starts.Count == 1 && starts[0][0] == "--queued-update" &&
                starts[0][2].Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(record))), StringComparison.OrdinalIgnoreCase),
                "normal game exit hands off the exact installation snapshot");
    }
    fixture=new Fixture();
    using var next = new ReleaseUpdates(root,"0.7.2",fixture,()=>clock);
    await next.Check(true,default);
    Check(fixture.Checks==0,"daily throttle survives restarting the service");
    clock=clock.AddHours(25);fixture.Limited=true;fixture.QuarkFolder="同频，最新版 0.7.10";
    fixture.BaiduHtml=Fixture.BaiduFolder("deadlock翻译，最新版本：0.7.4.2");
    var limited=await next.Check(true,default);
    Check(limited.Version=="0.7.3.1"&&limited.RetryAt>clock,"rate limit preserves cached release and records retry time");
    Check(limited.MirrorAvailable && limited.MirrorVersion=="0.7.10" &&
        limited.Mirrors is { QuarkVersion:"0.7.10", BaiduVersion:"0.7.4.2" }, "fallback reads both mirror folder names and compares versions numerically");
    next.Dismiss();
    Check(!next.Status().MirrorAvailable && !next.Status().Available, "dismissal hides the current reminder without removing sources");
    await next.Check(false,default);
    Check(fixture.Checks==1 && fixture.MirrorCalls==3,"manual retries respect GitHub retry limit for all sources");
    next.SetAutomatic(false);clock=clock.AddDays(2);await next.Check(true,default);
    Check(fixture.Checks==1 && fixture.MirrorCalls==3,"disable preference prevents future automatic requests");
    using(var fallback = new ReleaseUpdates(Path.Combine(root,"mirror-only"),"0.7.10",fixture,()=>clock)){
        fixture.QuarkFolder="同频，最新版 9.9.9-beta.1";
        fixture.BaiduHtml=Fixture.BaiduFolder("同频，最新版 0.7.11");
        var baidu=await fallback.Check(false,default);
        Check(baidu.MirrorAvailable && baidu.MirrorVersion=="0.7.11" && baidu.Mirrors?.QuarkVersion==null && baidu.Version==null,
            "Baidu can remind on its own and prerelease folders are ignored");
        try { fallback.StartDownload();throw new InvalidOperationException("mirror incorrectly authorized automatic download"); }
        catch(IOException) { Console.WriteLine("PASS mirror folder metadata cannot authorize executable download"); }
        clock=clock.AddHours(1);fixture.QuarkFolder="同频，最新版 0.7.10.0";
        fixture.BaiduHtml="<html>locals.mset(invalid)";
        var stale=await fallback.Check(false,default);
        Check(!stale.MirrorAvailable && stale.MirrorVersion==null && stale.Mirrors is {QuarkVersion:"0.7.10.0",BaiduVersion:null},
            "a malformed mirror leaves the other readable and equivalent versions do not notify");
        clock=clock.AddHours(1);fixture.Limited=false;
        var recovered=await fallback.Check(false,default);
        Check(recovered.CheckError==null && recovered.Mirrors==null, "a successful GitHub check clears fallback results");
    }
    await DualUpdateChecks.Run(root);
    await DeltaChecks.Run(root);
    CacheChecks.Run(root);
    using var unsafeRelease=JsonDocument.Parse(Fixture.Release("https://untrusted.example/"));
    Check(ReleaseUpdates.ReadRelease(unsafeRelease.RootElement)==null,"rejects off-repository asset links");
    const string official="https://github.com/jinganwushideng/deadlock-translate/releases/download/v0.7.3.1/";
    using var patchFull=JsonDocument.Parse(Fixture.Release(official).Replace("0.7.3.1","0.7.8.1"));
    using var patchLite=JsonDocument.Parse(LiteReleases.Release("0.1.4.1"));
    Check(ReleaseUpdates.ReadRelease(patchFull.RootElement)?.Version=="0.7.8.1" &&
        ReleaseUpdates.NewerVersion("0.7.8","0.7.8.1")=="0.7.8.1", "Full accepts the fourth component as an upgrade");
    Check(ReleaseUpdates.ReadRelease(patchLite.RootElement,true)?.Version=="0.1.4.1" &&
        ReleaseUpdates.NewerVersion("0.1.4.1","0.1.4")=="0.1.4.1", "Lite accepts the fourth component as an upgrade");
    Check(ReleaseUpdates.NewerVersion("0.7.9","0.7.9.1")=="0.7.9.1" &&
        ReleaseUpdates.NewerVersion("0.1.5","0.1.5.1")=="0.1.5.1", "both test builds sort above their three-part baselines");
    using var nextFull=JsonDocument.Parse(Fixture.Release(official).Replace("0.7.3.1","0.7.9"));
    using var nextLite=JsonDocument.Parse(LiteReleases.Release("0.1.5"));
    Check(ReleaseUpdates.ReadRelease(nextFull.RootElement)?.Version=="0.7.9" &&
        ReleaseUpdates.NewerVersion("0.7.8.1","0.7.9")=="0.7.9", "Full upgrades from 0.7.8.1 to 0.7.9");
    Check(ReleaseUpdates.ReadRelease(nextLite.RootElement,true)?.Version=="0.1.5" &&
        ReleaseUpdates.NewerVersion("0.1.4.1","0.1.5")=="0.1.5", "Lite upgrades from 0.1.4.1 to 0.1.5");
    using var fullOnly=JsonDocument.Parse(Fixture.Release(official));
    var wrongTag=Fixture.Release(official).Replace("DeadlockTranslate-Setup-", "DeadlockTranslate-Lite-Setup-");
    using var liteOnly=JsonDocument.Parse(LiteReleases.Release("0.1.0"));
    using var wrongEditionTag=JsonDocument.Parse(wrongTag);
    Check(ReleaseUpdates.ReadRelease(fullOnly.RootElement,true)==null &&
          ReleaseUpdates.ReadRelease(liteOnly.RootElement)==null &&
          ReleaseUpdates.ReadRelease(wrongEditionTag.RootElement,true)==null &&
          ReleaseUpdates.ReadRelease(liteOnly.RootElement,true)?.Installer?.Url.Contains("/lite-v0.1.0/")==true,
          "each edition only accepts its own update installer and checksum");
    using var liteUpdater=new ReleaseUpdates(Path.Combine(root,"lite"),"0.1.0",
        new LiteReleases(wrongTag, LiteReleases.Release("0.1.2"), LiteReleases.Release("0.1.10")),lite:true);
    var liteUpdate=await liteUpdater.Check(false,default);
    Check(liteUpdate.Available && liteUpdate.Version=="0.1.10" && liteUpdate.PublishedVersion=="0.1.10",
        "Lite follows release pages and chooses the greatest Lite version, independent of full releases");
    Check(liteUpdater.CurrentInstallerUrl().Contains("/lite-v0.1.10/"),"download opens the selected Lite tag");
    using var noLiteUpdater=new ReleaseUpdates(Path.Combine(root,"no-lite"),"0.1.0",new LiteReleases(wrongTag),lite:true);
    var noLite=await noLiteUpdater.Check(false,default);
    Check(!noLite.Available && noLite.PublishedVersion is null && noLite.LastChecked is not null && noLite.CheckError is null,
        "success with no Lite release is distinct from being current");
}finally{await UpdateTestDirectory.Remove(root);}

internal static class UpdateTestDirectory
{
    // Windows can keep a newly written sample open after every assertion
    // has finished. Retry that cleanup only, not the entire download suite.
    internal static async Task Remove(string folder)
    {
        for (int attempt = 0; Directory.Exists(folder); attempt++) {
            try { Directory.Delete(folder, true); return; }
            catch (IOException e) when (attempt < 18 && (e.HResult & 0xffff) is 32 or 33) {
                await Task.Delay(Math.Min(5000, (attempt + 1) * 500));
            }
        }
    }
}

sealed class LiteReleases(params string[] records) : HttpMessageHandler
{
    internal static string Release(string version)
    {
        var name=$"DeadlockTranslate-Lite-Setup-{version}.exe";
        var url=$"https://github.com/jinganwushideng/deadlock-translate/releases/download/lite-v{version}/";
        return JsonSerializer.Serialize(new {tag_name="lite-v"+version,draft=false,prerelease=false,assets=
            new[]{new{name,browser_download_url=url+name,size=1024},new{name=name+".sha256",browser_download_url=url+name+".sha256",size=100}}});
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var uri=request.RequestUri!;
        if(uri.Host!="api.github.com" || !uri.AbsolutePath.EndsWith("/releases"))throw new IOException("Wrong release endpoint");
        var first=uri.Query.EndsWith("page=1");
        var page=records.Length<=1?records:first?records[..1]:records[1..];
        var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("["+string.Join(",",page)+"]")};
        if(first&&records.Length>1)response.Headers.TryAddWithoutValidation("Link","<https://not-followed.example/>; rel=\"next\"");
        return Task.FromResult(response);
    }
}

sealed class Fixture : HttpMessageHandler
{
    private const string Base = "https://github.com/jinganwushideng/deadlock-translate/releases/download/v0.7.3.1/";
    private const string Name = "DeadlockTranslate-Setup-0.7.3.1.exe";
    private static readonly byte[] Bytes = [77, 90, 42];
    private static readonly string Digest=Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
    internal int Checks;
    internal int MirrorCalls;
    internal string? QuarkFolder, BaiduHtml;
    internal bool Corrupt,Limited,Block;
    internal static string Release(string url) => JsonSerializer.Serialize(new{tag_name="v0.7.3.1",draft=false,prerelease=false,body="fixture summary",assets=new object[]{
        new{name=Name,browser_download_url=url+Name,size=Bytes.Length,digest="sha256:"+Digest},
        new{name=Name+".sha256",browser_download_url=url+Name+".sha256",size=Digest.Length+2+Name.Length+1}
    }});
    internal static string BaiduFolder(string name) => "<title>最新版 99.0.0</title><script>locals.mset(" +
        JsonSerializer.Serialize(new { file_list = new[] { new { isdir = 0, server_filename = "最新版 99.0.0" }, new { isdir = 1, server_filename = name } } }) +
        ");</script>";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.RequestUri!.Host=="api.github.com"){
            Checks++;
            return Limited?new(HttpStatusCode.TooManyRequests):new(HttpStatusCode.OK){Content=new StringContent(Release(Base))};
        }
        if(request.RequestUri.Host=="drive-h.quark.cn"){
            MirrorCalls++;
            var token=request.RequestUri.AbsolutePath.EndsWith("/token");
            return new(HttpStatusCode.OK){Content=new StringContent(token
                ? """{"code":0,"data":{"stoken":"fixture&token"}}"""
                : JsonSerializer.Serialize(new { code = 0, data = new { list = new[] {
                    new { dir = true, file_name = QuarkFolder }, new { dir = false, file_name = (string?)"最新版 99.0.0" }
                } } }))};
        }
        if(request.RequestUri.Host=="pan.baidu.com"){
            MirrorCalls++;
            return new(HttpStatusCode.OK){Content=new StringContent(BaiduHtml??"",Encoding.UTF8)};
        }
        if(request.RequestUri.Host!="github.com")return new(HttpStatusCode.NotFound);
        if(Block)await Task.Delay(Timeout.InfiniteTimeSpan,ct);
        return new(HttpStatusCode.OK){Content=request.RequestUri.AbsolutePath.EndsWith(".sha256")
            ?new StringContent(Digest+"  "+Name+"\n")
            :new ByteArrayContent(Corrupt?[77,90,41]:Bytes)};
    }
}
