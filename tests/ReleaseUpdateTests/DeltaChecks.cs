using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DeadlockTranslate;

internal static class DeltaChecks
{
    static void Expect(bool pass, string detail)
    {
        if (!pass) throw new InvalidOperationException(detail);
        Console.WriteLine("PASS " + detail);
    }

    static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    }

    static string VersionOf(string path) => Path.GetFileNameWithoutExtension(path).Split('-')[^1];

    internal static async Task Replay(string basis, string target, string patch)
    {
        string root = Path.Combine(Path.GetTempPath(), "DLT-replay-" + Guid.NewGuid().ToString("N"));
        try {
            await Test(root, "replay", Path.GetFullPath(basis), Path.GetFullPath(target), Path.GetFullPath(patch));
        } finally {
            await UpdateTestDirectory.Remove(root);
        }
    }

    internal static async Task Run(string root)
    {
        foreach (bool lite in new[] {false, true}) {
            var folder = Path.Combine(root, lite ? "lite-delta" : "full-delta");
            Directory.CreateDirectory(folder);
            var stem = ReleaseUpdates.InstallerStem(lite);
            var basis = Path.Combine(folder, stem + "-1.0.9.1.exe");
            var target = Path.Combine(folder, stem + "-1.0.10.exe");
            var patch = Path.Combine(folder, stem + "-1.0.9.1-to-1.0.10.dltpatch");
            var original = new byte[50000];
            new Random(17).NextBytes(original);
            original[0] = (byte)'M'; original[1] = (byte)'Z';
            var result = original.ToArray();
            result[137] ^= 42;
            File.WriteAllBytes(basis,original);
            File.WriteAllBytes(target,result);
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write("DLTDEL01"u8);
            writer.Write(lite ? 1 : 0);
            writer.Write(original.Length);
            writer.Write(result.Length);
            writer.Write(88 + 8 * 3 + 1);
            writer.Write(SHA256.HashData(original));
            writer.Write(SHA256.HashData(result));
            writer.Write(0); writer.Write(137);
            writer.Write(-1); writer.Write(1); writer.Write(result[137]);
            writer.Write(138); writer.Write(original.Length-138);
            foreach (var mode in new[] { "normal", "other-mirror", "missing", "disagree", "broken", "bad-basis",
                "no-base", "cancel", "manual", "self", "wrong-build", "changed", "wrong-size", "wrong-edition",
                "out-of-range", "truncated", "extra", "redirect", "conflict", "unavailable", "queued",
                "missing-github", "missing-cnb", "patch-hash", "other-base", "oversize" }) {
                var bytes = data.ToArray();
                if (mode == "wrong-size") bytes[16] ^= 2;
                if (mode == "wrong-edition") bytes[8] ^= 1;
                if (mode == "other-base") bytes[24] ^= 1;
                if (mode == "oversize") bytes = [..bytes, ..new byte[result.Length]];
                if (mode == "out-of-range") bytes[91] = 127;
                if (mode == "truncated") bytes = bytes[..^1];
                if (mode == "extra") bytes = [..bytes, 0];
                if (mode == "changed") bytes[104] ^= 1;
                File.WriteAllBytes(patch,bytes);
                await Test(Path.Combine(folder,mode),mode,basis,target,patch);
            }
        }
    }

    private static async Task Test(string state, string mode, string basis, string target, string patch)
    {
        bool lite = Path.GetFileName(target).Contains("-Lite-");
        var profile = lite ? Path.Combine(state,"lite") : state;
        var folder = Path.Combine(profile,lite ? "release-updates-lite" : "release-updates");
        Directory.CreateDirectory(folder);
        var current = VersionOf(basis);
        var next = VersionOf(target);
        var label = (lite ? "Lite " : "Full ") + mode;
        var old = Path.Combine(folder,Path.GetFileName(basis));
        var path = Path.Combine(folder,Path.GetFileName(target));
        if (mode is "manual" or "wrong-build") {
            File.WriteAllText(Path.Combine(state,"installer-source.json"),JsonSerializer.Serialize(new {
                path=basis,sha256=Hash(basis),buildId=mode=="manual"?"match":"other"
            }));
        } else if (mode is not ("no-base" or "self" or "replay")) {
            File.Copy(basis,old);
            File.WriteAllText(old+".sha256",Hash(old));
            if (mode=="bad-basis") File.AppendAllText(old,"modified");
        }
        using var fixture = new Server(lite,mode,target,patch);
        using var api = new ReleaseUpdates(profile,current,fixture,lite:lite,exitReminderRoot:state,buildId:"match",
            installerPath:mode is "self" or "replay" ? basis : null);
        using var guards = new CancellationTokenSource(TimeSpan.FromSeconds(mode=="replay"?180:10));
        var ct=guards.Token;
        var status = await api.Check(false,ct);
        if (mode=="conflict") {
            Expect(!status.Available && fixture.Attempts.IsEmpty && fixture.PatchMetadata==0,
                label + " stops when full installer digests conflict");
            return;
        }
        if (!status.Available || status.Version!=next || fixture.PatchMetadata!=0 || !fixture.Attempts.IsEmpty)
            throw new Exception(label+" unexpected download before confirmation");
        if (mode=="queued") {
            File.WriteAllText(Path.Combine(state,"install-manifest.json"),"{}");
            var starts = new List<string>();
            int playing=1;
            api.QueueUpdate(state,ct,()=>Volatile.Read(ref playing)==1,pi=>starts.Add(pi.FileName),next);
            while (api.Status().Queue?.State is "checking" or "downloading") await Task.Delay(10,ct);
            Expect(starts.Count==0 && api.Status().Queue?.State=="waiting",label+" waits for game exit after delta verification");
            Volatile.Write(ref playing,0);
            await api.WaitForQueuedHandoff().WaitAsync(ct);
            Expect(starts.SequenceEqual([path]),label+" launches exactly the verified EXE through the existing handoff");
        } else {
            api.StartDownload();
            if (mode=="cancel") {
                await fixture.Downloading.Task.WaitAsync(ct);
                api.CancelDownload();
            }
            while (api.Status().Download=="downloading") await Task.Delay(10,ct);
        }
        status=api.Status();
        if (Directory.EnumerateFiles(folder,"*.part").Any() || Directory.EnumerateFiles(folder,"*.dltpatch").Any())
            throw new Exception(label+" temporary files remain");
        if (mode is "cancel" or "unavailable") {
            Expect(status.Download==(mode=="cancel"?"cancelled":"failed") && File.Exists(old) && File.Exists(old+".sha256") && !File.Exists(path) &&
                !File.Exists(path+".sha256") && (mode!="cancel" || !fixture.Attempts.Contains("full")),
                label+" no launchable result or unintended fallback");
            return;
        }
        if (status.Download!="ready" || !File.Exists(path) || Hash(path)!=fixture.TargetHash ||
            File.ReadAllText(path+".sha256")!=fixture.TargetHash || !File.Exists(basis) ||
            fixture.Untrusted || status.Size!=new FileInfo(target).Length)
            throw new Exception(label+" invalid final installer "+status.DownloadError);
        bool delta = mode is "normal" or "other-mirror" or "self" or "manual" or "replay" or "queued"
            or "missing-github" or "missing-cnb";
        if (delta) {
            Expect(status.DownloadKind=="delta" && status.Downloaded==new FileInfo(patch).Length &&
                status.TransferSize==status.Downloaded && fixture.Attempts.All(x=>x!="full") &&
                fixture.Attempts.Count==(mode=="other-mirror"?2:1) &&
                fixture.LargestSample<=ReleaseUpdates.DeltaSampleBytes &&
                (mode!="missing-github" || status.DownloadSource=="cnb") &&
                (mode!="missing-cnb" || status.DownloadSource=="github") &&
                (mode!="other-mirror" || fixture.Attempts.Distinct().Count()==2),
                $"{label} {current} -> {next}, {status.TransferSize} patch bytes -> {status.Size} verified bytes, no full download");
            if (mode=="normal") {
                var count=fixture.PatchMetadata;
                api.StartDownload();
                while (api.Status().Download=="downloading") await Task.Delay(10,ct);
                Expect(api.Status().DownloadKind=="cached" && fixture.PatchMetadata==count &&
                    fixture.Attempts.Count==1,label+" reuses a verified reconstruction");
            }
        } else {
            Expect(status.DownloadKind==(mode is "no-base" or "wrong-build"?"full":"fallback") &&
                fixture.Attempts.Last()=="full" && fixture.Attempts.Count(x=>x=="full")==1 &&
                (mode is not ("no-base" or "wrong-build") || fixture.PatchMetadata==0) &&
                (mode is not ("disagree" or "bad-basis" or "missing") || fixture.Attempts.Count==1) &&
                status.TransferSize==status.Size && status.Downloaded==status.Size,
                label+" falls back to a verified complete installer");
        }
        if (mode is "queued" or "broken") {
            var runtime = Directory.CreateDirectory(Path.Combine(state,"runtime")).FullName;
            var record = Path.Combine(state,"install-manifest.json");
            void Install(string version) => File.WriteAllText(record, JsonSerializer.Serialize(new {
                version,edition=lite?"lite":"full",runtimeFolder=runtime
            }));
            Install(current);
            using var installed = new ReleaseUpdates(profile,next,lite:lite,exitReminderRoot:state,buildId:"installed");
            installed.CleanupInstalledPackages(runtime);
            Expect(File.Exists(old) && File.Exists(old+".sha256") && File.Exists(path), label+" download alone cannot remove the previous baseline");
            Install(next);
            File.WriteAllText(Path.Combine(state,"installer-source.json"),
                JsonSerializer.Serialize(new {path,sha256=fixture.TargetHash,buildId="installed"}));
            var cleanup = installed.CleanupInstalledPackages(runtime);
            Expect(cleanup.Removed == 1 && cleanup.Bytes == new FileInfo(basis).Length &&
                !File.Exists(old) && !File.Exists(old+".sha256") && File.Exists(path+".sha256") &&
                Hash(path)==fixture.TargetHash && File.Exists(basis), label+" only a committed upgrade rotates the cached installer");
            var recovery = new List<string>();
            Expect(await installed.TryOpenRecoveryInstaller(()=>false, pi=>recovery.Add(pi.FileName),ct) &&
                recovery.SequenceEqual([path]), label+" verified recovery can still open the new baseline");
        }
    }

    private sealed class Server(bool lite, string mode, string target, string patch) : HttpMessageHandler
    {
        internal readonly string TargetHash = Hash(target);
        private readonly string deltaHash = Hash(patch);
        internal readonly ConcurrentQueue<string> Attempts = new();
        internal readonly TaskCompletionSource Downloading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int PatchMetadata;
        internal bool Untrusted;
        internal long LargestSample;
        private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) {Content=new StringContent(body)};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri=request.RequestUri!;
            var name=Path.GetFileName(target);
            var version=VersionOf(target);
            var tag=(lite?"lite-v":"v")+version;
            var github=uri.Host=="github.com";
            var sum=TargetHash+"  "+name+"\n";
            var length=new FileInfo(target).Length;
            if (uri.Host=="api.github.com") {
                var url=ReleaseUpdates.GitHubReleases+"/download/"+tag+"/"+name;
                var body=JsonSerializer.Serialize(new {tag_name=tag,draft=false,prerelease=false,assets=new object[]{
                    new {name,browser_download_url=url,size=length,digest="sha256:"+TargetHash},
                    new {name=name+".sha256",browser_download_url=url+".sha256",size=sum.Length}
                }});
                return Text(lite?"["+body+"]":body);
            }
            if (uri.Host=="cnb.cool" && uri.AbsolutePath.EndsWith("version.json"))
                return Text(JsonSerializer.Serialize(new {version,liteVersion=version}));
            if (!github && uri.Host!="cnb.cool") { Untrusted=true; return new(HttpStatusCode.Forbidden); }
            var prefix=(github?ReleaseUpdates.GitHubReleases:ReleaseUpdates.CnbReleases)+"/download/"+tag+"/";
            var urlPath=uri.AbsoluteUri;
            if (urlPath==prefix+name+".sha256")
                return Text(!github && mode=="conflict"?new string('f',64)+"  "+name+"\n":sum);
            if (urlPath==prefix+name) {
                if (request.Headers.Range?.Ranges.FirstOrDefault()?.To is long end) {
                    LargestSample=Math.Max(LargestSample,end+1);
                    var bytes=new byte[(int)end+1];
                    using var exe=File.OpenRead(target);
                    exe.ReadExactly(bytes);
                    return new(HttpStatusCode.PartialContent) {Content=new ByteArrayContent(bytes) {
                        Headers={ContentRange=new ContentRangeHeaderValue(0,end,length)}
                    }};
                }
                Attempts.Enqueue("full");
                if (mode is "unavailable" or "replay") return new(HttpStatusCode.ServiceUnavailable);
                return new(HttpStatusCode.OK) { Content=new StreamContent(File.OpenRead(target)) };
            }
            if (urlPath==prefix+Path.GetFileName(patch)+".sha256") {
                Interlocked.Increment(ref PatchMetadata);
                if (mode=="missing" || mode=="missing-github" && github || mode=="missing-cnb" && !github)
                    return new(HttpStatusCode.NotFound);
                return Text((mode=="patch-hash" || mode=="disagree" && !github?new string('a',64):deltaHash)+"  "+Path.GetFileName(patch)+"\n");
            }
            if (urlPath==prefix+Path.GetFileName(patch)) {
                Attempts.Enqueue(github?"github":"cnb");
                if (mode=="cancel") { Downloading.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan,ct); }
                if (mode=="redirect") return new(HttpStatusCode.Redirect) {
                    Headers={Location=new Uri("https://example.invalid/wrong-patch")}};
                if (mode=="other-mirror" && Attempts.Count==1 || mode=="unavailable")
                    return new(HttpStatusCode.NotFound);
                if (mode=="broken") {
                    var bytes=File.ReadAllBytes(patch);
                    bytes[104]^=1;
                    return new(HttpStatusCode.OK) {Content=new ByteArrayContent(bytes)};
                }
                return new(HttpStatusCode.OK) {Content=new StreamContent(File.OpenRead(patch))};
            }
            throw new InvalidOperationException("Unknown fixture asset " + uri.AbsolutePath);
        }
    }
}
