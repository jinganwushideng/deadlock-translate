using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

internal sealed record ReleaseAsset(string Url, long Bytes, string? Digest);
internal sealed record UpdateRelease(string Version, string Summary, ReleaseAsset Installer, ReleaseAsset Checksum);
internal sealed record UpdateMirrors(string? QuarkVersion, string? BaiduVersion)
{
    internal string? LatestVersion => ReleaseUpdates.NewerVersion(QuarkVersion, BaiduVersion);
}
internal sealed record UpdateCache(DateTimeOffset? LastAttempt = null, DateTimeOffset? LastSuccess = null,
    DateTimeOffset? RetryAt = null, UpdateRelease? Release = null, string? Dismissed = null, string? Error = null, bool Automatic = true,
    UpdateMirrors? Mirrors = null);
internal sealed record UpdateStatus(string CurrentVersion, bool Available, string? Version, string? Summary, long Size,
    DateTimeOffset? LastChecked, DateTimeOffset? RetryAt, string? CheckError, string Download, long Downloaded, string? DownloadError, bool Automatic,
    UpdateMirrors? Mirrors, string? MirrorVersion, bool MirrorAvailable, string? PublishedVersion = null,
    QueuedUpdateStatus? Queue = null);
internal sealed record QueuedUpdateStatus(string State, string? Version = null, string? Error = null);
internal sealed record UpdateDownloadRoute(string Source,string Url,string Reason,double? BytesPerSecond,long SampleBytes,string Message);

internal sealed class ReleaseUpdates : IDisposable
{
    internal const long MaxInstallerBytes = 512L * 1024 * 1024;
    private const string Repository = "jinganwushideng/deadlock-translate";
    internal const string GitHubReleases = "https://github.com/" + Repository + "/releases";
    internal const string QuarkShare = "https://pan.quark.cn/s/" + QuarkShareId;
    internal const string BaiduShare = "https://pan.baidu.com/s/5vlaAkKuSSR2eTMtVUgCWdQ";
    private const string QuarkShareId = "edde8867941a";
    private const string QuarkApi = "https://drive-h.quark.cn/1/clouddrive/share/sharepage/";
    private const string QuarkQuery = "?pr=ucpro&fr=pc&uc_param_str=";
    private static readonly Regex FolderVersion = new(@"(?:最新版本|最新版)\s*[:：]?\s*(v?[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private const string ReleaseList = $"https://api.github.com/repos/{Repository}/releases";
    private const string LiteTagPrefix = "lite-v";
    private readonly bool lite;
    private readonly string root;
    private readonly string current;
    private readonly HttpClient http;
    private readonly Func<DateTimeOffset> now;
    private readonly object gate = new();
    private CancellationTokenSource? downloadCancellation;
    private Task? downloadWork;
    private CancellationTokenSource? queuedCancellation;
    private Task queuedWork = Task.CompletedTask;
    private QueuedUpdateStatus? queued;
    private string download = "idle";
    private string? downloadError;
    private long downloaded;
    private string? downloadVersion;
    private readonly SemaphoreSlim routeGate=new(1,1);
    internal const int SpeedSampleBytes=1024*1024;
    internal const int GitHubMinimumBytesPerSecond=512*1024;

    public async Task<UpdateDownloadRoute> SelectDownloadChannel(CancellationToken token){
        if(lite){
            await Check(false,token);
            return new("github",CurrentInstallerUrl(),"lite",null,0,"已选择 GitHub 上的精简版安装包。");
        }
        if(!await routeGate.WaitAsync(0,token))throw new IOException("正在检测 GitHub 下载速度，请稍候。");
        try{
            var watch=Stopwatch.StartNew();
            long received=0;
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            try{
                UpdateRelease? release=null;
                try{release=Read().Release;}catch(IOException){}catch(UnauthorizedAccessException){}
                if(release==null||!ValidReleaseUrls(release)){
                    using var metadata=await http.GetAsync(Latest,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
                    metadata.EnsureSuccessStatusCode();
                    using var document=JsonDocument.Parse(await ReadLimited(metadata.Content,65536,deadline.Token));
                    release=ReadRelease(document.RootElement,lite);
                }
                if(release==null||!ValidReleaseUrls(release)||release.Installer.Bytes<2)
                    throw new IOException("无法确认 GitHub 安装包。");
                var maximum=(int)Math.Min(SpeedSampleBytes,release.Installer.Bytes);
                using var response=await GetAsset(release.Installer.Url,deadline.Token,maximum);
                await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);
                var signature=new byte[2];
                received=await stream.ReadAtLeastAsync(signature,2,false,deadline.Token);
                if(received!=2||signature[0]!='M'||signature[1]!='Z')throw new IOException("下载响应不是安装包。");
                var buffer=new byte[32768];
                while(received<maximum){
                    var count=await stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,maximum-received)),deadline.Token);
                    if(count==0)throw new IOException("下载测试响应不完整。");
                    received+=count;
                }
                token.ThrowIfCancellationRequested();
                var speed=received/Math.Max(0.001,watch.Elapsed.TotalSeconds);
                if(speed>=GitHubMinimumBytesPerSecond)
                    return new("github",GitHubReleases+"/latest","fast",speed,received,
                        $"GitHub 下载约 {speed/1048576:F2} MB/s，已选择 GitHub 发布页。");
                return new("quark",QuarkShare,"slow",speed,received,
                    $"GitHub 下载约 {speed/1024:F0} KB/s，已选择夸克网盘。");
            }catch(OperationCanceledException)when(!token.IsCancellationRequested){
                return new("quark",QuarkShare,"timeout",null,received,"GitHub 下载检测超时，已选择夸克网盘。");
            }catch(Exception ex)when(ex is HttpRequestException or IOException or JsonException or InvalidOperationException){
                token.ThrowIfCancellationRequested();
                return new("quark",QuarkShare,"unavailable",null,received,"GitHub 下载检测未通过，已选择夸克网盘。");
            }
        }finally{routeGate.Release();}
    }

    public ReleaseUpdates(string stateRoot, string current, HttpMessageHandler? transport = null, Func<DateTimeOffset>? clock = null, bool lite = false)
    {
        root = Path.Combine(stateRoot, lite ? "release-updates-lite" : "release-updates");
        this.current = current;
        now = clock ?? (() => DateTimeOffset.UtcNow);
        this.lite = lite;
        http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeadlockTranslate/" + current);
    }

    internal static Version? ParseVersion(string? value)
    {
        if (value is null || !Regex.IsMatch(value, @"^v?\d+\.\d+\.\d+(?:\.\d+)?$", RegexOptions.CultureInvariant)) return null;
        return Version.TryParse(value.TrimStart('v'), out var version)
            ? new Version(version.Major, version.Minor, version.Build, Math.Max(0, version.Revision)) : null;
    }

    internal static string? NewerVersion(string? first, string? second)
    {
        var a = ParseVersion(first);
        var b = ParseVersion(second);
        return b > a ? second : a != null ? first : null;
    }

    private static void NoLinks(string path)
    {
        for (var full = Path.GetFullPath(path); full is not null; full = Path.GetDirectoryName(full))
            if ((File.Exists(full) || Directory.Exists(full)) && File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("更新缓存路径包含链接。");
    }

    private string CachePath => Path.Combine(root, "state.json");
    private UpdateCache Read()
    {
        NoLinks(CachePath);
        try { return File.Exists(CachePath) && new FileInfo(CachePath).Length <= 65536
            ? JsonSerializer.Deserialize<UpdateCache>(File.ReadAllBytes(CachePath)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    private FileStream? TryLock(string name)
    {
        var path = Path.Combine(root, name);
        NoLinks(path);
        Directory.CreateDirectory(root);
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    private void Save(UpdateCache state)
    {
        var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var stream = new FileStream(temp, FileMode.CreateNew)) {
                JsonSerializer.Serialize(stream, state);
                stream.Flush(true);
            }
            File.Move(temp, CachePath, true);
        } finally { File.Delete(temp); }
    }

    private bool IsNew(UpdateRelease? release) => ParseVersion(release?.Version) is { } next && next > ParseVersion(current);
    private string PackagePath(string version) => Path.Combine(root, InstallerName(version,lite));
    private string HashPath(string version) => PackagePath(version) + ".sha256";
    public UpdateStatus Status()
    {
        var cache = Read();
        var release = IsNew(cache.Release) ? cache.Release : null;
        var mirrors = cache.Error == null ? null : cache.Mirrors;
        var mirrorVersion = mirrors?.LatestVersion;
        if (!(ParseVersion(mirrorVersion) > ParseVersion(current))) mirrorVersion = null;
        lock (gate) {
            var state = downloadVersion == release?.Version ? download : "idle";
            if (release != null && state == "idle" && File.Exists(PackagePath(release.Version)) && File.Exists(HashPath(release.Version))) state = "ready";
            return new(current, ParseVersion(release?.Version) > ParseVersion(cache.Dismissed), release?.Version, release?.Summary,
                release?.Installer.Bytes ?? 0, cache.LastSuccess, cache.RetryAt, cache.Error,
                state, downloadVersion == release?.Version ? downloaded : 0, downloadVersion == release?.Version ? downloadError : null, cache.Automatic,
                mirrors, mirrorVersion, ParseVersion(mirrorVersion) > ParseVersion(cache.Dismissed) &&
                    ParseVersion(mirrorVersion) > ParseVersion(release?.Version),
                lite && cache.Release is { } published && ValidReleaseUrls(published) ? published.Version : null, queued);
        }
    }

    public async Task<UpdateStatus> Check(bool automatic, CancellationToken token)
    {
        using var held = TryLock("check.lock");
        if (held == null) return Status();
        var cache = Read();
        var utc = now();
        if (automatic && !cache.Automatic) return Status();
        if (cache.RetryAt > utc || (cache.LastAttempt is { } last && utc >= last &&
            utc - last < (automatic ? TimeSpan.FromHours(24) : TimeSpan.FromSeconds(30)))) return Status();
        Save(cache = cache with { LastAttempt = utc });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        UpdateCache result;
        try {
            UpdateRelease? release = null;
            for (var page = 1; ; page++) {
                var uri = lite ? new Uri($"{ReleaseList}?per_page=30&page={page}") : Latest;
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden) {
                    var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - utc) ?? TimeSpan.FromMinutes(30);
                    result = cache with { Error = "GitHub 暂时限制检查频率。", RetryAt = utc.AddSeconds(Math.Clamp(retry.TotalSeconds, 60, 86400)) };
                    break;
                }
                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await ReadLimited(response.Content, lite ? 2 * 1024 * 1024 : 256 * 1024, timeout.Token));
                if (lite) {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Invalid release list");
                    foreach (var entry in doc.RootElement.EnumerateArray())
                        if (ReadRelease(entry, true) is { } candidate && ParseVersion(candidate.Version) > ParseVersion(release?.Version))
                            release = candidate;
                    // Only use the relation flag, never a URL read from a response.
                    if (response.Headers.TryGetValues("Link", out var links) &&
                        links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal))) continue;
                } else {
                    release = ReadRelease(doc.RootElement);
                }
                result = cache with { LastSuccess = utc, RetryAt = null, Release = release, Error = null, Mirrors = null };
                break;
            }
        } catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or IOException or JsonException or OperationCanceledException) {
            result = cache with { Error = "无法读取 GitHub 更新，可以稍后重试。", RetryAt = utc.AddMinutes(2) };
        }
        if (result.Error != null && !lite) {
            var versions = await Task.WhenAll(TryReadMirror(ReadQuark, token), TryReadMirror(ReadBaidu, token));
            result = result with { Mirrors = new(versions[0], versions[1]) };
        }
        token.ThrowIfCancellationRequested();
        Save(result);
        return Status();
    }

    private static async Task<string?> TryReadMirror(Func<CancellationToken, Task<string?>> read, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try { return await read(timeout.Token); }
        catch (Exception e) when (!ct.IsCancellationRequested &&
            e is HttpRequestException or IOException or JsonException or OperationCanceledException or RegexMatchTimeoutException) { return null; }
    }

    private async Task<JsonDocument> ReadQuarkResponse(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Referrer = new Uri("https://pan.quark.cn/");
        request.Headers.Add("Origin", "https://pan.quark.cn");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await ReadLimited(response.Content, 256 * 1024, ct));
    }

    private static bool TryQuarkData(JsonElement root, out JsonElement data)
    {
        data = default;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) &&
            code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var status) && status == 0 &&
            root.TryGetProperty("data", out data) && data.ValueKind == JsonValueKind.Object;
    }

    private async Task<string?> ReadQuark(CancellationToken ct)
    {
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, QuarkApi + "token" + QuarkQuery) {
            Content = new StringContent(JsonSerializer.Serialize(new { pwd_id = QuarkShareId, passcode = "", support_visit_limit_private_share = true }),
                Encoding.UTF8, "application/json")
        };
        using var tokenResponse = await ReadQuarkResponse(tokenRequest, ct);
        if (!TryQuarkData(tokenResponse.RootElement, out var tokenData) || !tokenData.TryGetProperty("stoken", out var token) ||
            token.ValueKind != JsonValueKind.String || token.GetString() is not { Length: > 0 and <= 2048 } value) return null;
        using var detailRequest = new HttpRequestMessage(HttpMethod.Get, QuarkApi + "detail" + QuarkQuery +
            "&ver=2&pwd_id=" + QuarkShareId + "&stoken=" + Uri.EscapeDataString(value) + "&pdir_fid=0&_page=1&_size=50&_fetch_share=1");
        using var detailResponse = await ReadQuarkResponse(detailRequest, ct);
        return TryQuarkData(detailResponse.RootElement, out var data) && data.TryGetProperty("list", out var list)
            ? LatestFolder(list, "dir", "file_name", JsonValueKind.True) : null;
    }

    private async Task<string?> ReadBaidu(CancellationToken ct)
    {
        using var response = await http.GetAsync(BaiduShare, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        return ReadBaiduFolders(await ReadLimited(response.Content, 512 * 1024, ct));
    }

    internal static string? ReadBaiduFolders(byte[] html)
    {
        // The public share page embeds directory metadata in its first-party JSON bootstrap.
        var marker = "locals.mset("u8;
        var start = html.AsSpan().IndexOf(marker);
        if (start < 0) return null;
        var reader = new Utf8JsonReader(html.AsSpan(start + marker.Length));
        using var metadata = JsonDocument.ParseValue(ref reader);
        return metadata.RootElement.ValueKind == JsonValueKind.Object && metadata.RootElement.TryGetProperty("file_list", out var list)
            ? LatestFolder(list, "isdir", "server_filename", JsonValueKind.Number) : null;
    }

    private static string? LatestFolder(JsonElement list, string directoryKey, string nameKey, JsonValueKind directoryKind)
    {
        if (list.ValueKind != JsonValueKind.Array) return null;
        string? latest = null;
        foreach (var item in list.EnumerateArray()) {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(directoryKey, out var directory) ||
                directory.ValueKind != directoryKind || (directoryKind == JsonValueKind.Number && (!directory.TryGetInt32(out var flag) || flag != 1)) ||
                !item.TryGetProperty(nameKey, out var name) || name.ValueKind != JsonValueKind.String ||
                name.GetString() is not { Length: > 0 and <= 512 } folder) continue;
            var match = FolderVersion.Match(folder);
            if (match.Success) latest = NewerVersion(latest, match.Groups[1].Value.TrimStart('v'));
        }
        return latest;
    }

    private static async Task<byte[]> ReadLimited(HttpContent content, int limit, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        while (true) {
            int count = await stream.ReadAsync(bytes, ct);
            if (count == 0) return buffer.ToArray();
            if (buffer.Length + count > limit) throw new IOException("更新响应超过大小限制。");
            buffer.Write(bytes, 0, count);
        }
    }

    internal static UpdateRelease? ReadRelease(JsonElement root, bool lite = false)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        var prefix = lite ? LiteTagPrefix : "v";
        var tagName = tag.GetString()!;
        if (!tagName.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var version = tagName[prefix.Length..];
        if (version.StartsWith('v') || ParseVersion(version) == null) return null;
        string file = InstallerName(version,lite);
        ReleaseAsset? Pick(string name, long limit) {
            foreach (var a in assets.EnumerateArray()) {
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString() != name) continue;
                if (!a.TryGetProperty("browser_download_url", out var url) || url.ValueKind != JsonValueKind.String ||
                    url.GetString() != ReleaseAssetUrl(version, lite, name) ||
                    !a.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var count) || count <= 0 || count > limit) return null;
                var digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                if (digest != null && !Regex.IsMatch(digest, "^sha256:[a-fA-F0-9]{64}$")) return null;
                return new(url.GetString()!, count, digest?[7..].ToLowerInvariant());
            }
            return null;
        }
        var installer = Pick(file, MaxInstallerBytes);
        var checksum = Pick(file + ".sha256", 4096);
        if (installer == null || checksum == null) return null;
        var summary = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() ?? "" : "";
        return new(version, summary[..Math.Min(summary.Length, 1600)], installer, checksum);
    }

    private static bool IsAllowedAssetHost(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";
    private async Task<HttpResponseMessage> GetAsset(string url, CancellationToken ct,long? sampleBytes=null)
    {
        var uri = new Uri(url);
        for (int i = 0; i < 5; i++) {
            if (!IsAllowedAssetHost(uri)) throw new IOException("更新文件来源不符合校验规则。");
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            if(sampleBytes is long size)request.Headers.Range=new RangeHeaderValue(0,size-1);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location) {
                uri = new Uri(uri, location);response.Dispose();continue;
            }
            if (!response.IsSuccessStatusCode) { response.Dispose();throw new IOException("更新文件暂时无法下载。"); }
            return response;
        }
        throw new IOException("更新文件重定向次数过多。");
    }

    private bool ValidReleaseUrls(UpdateRelease release) => ParseVersion(release.Version) != null && release.Installer!=null && release.Checksum!=null &&
        release.Installer.Url == ReleaseAssetUrl(release.Version, lite, InstallerName(release.Version,lite)) &&
        release.Checksum.Url == release.Installer.Url + ".sha256";

    private static string ReleaseAssetUrl(string version, bool lite, string name)
        => $"https://github.com/{Repository}/releases/download/{(lite ? LiteTagPrefix : "v")}{version}/{name}";

    private static string InstallerName(string version, bool lite)
        => $"DeadlockTranslate{(lite ? "-Lite" : "")}-Setup-{version}.exe";

    public string CurrentInstallerUrl()
    {
        var release = Read().Release;
        if (release is null || !IsNew(release) || !ValidReleaseUrls(release))
            throw new IOException("请先检查可用的精简版更新。");
        return release.Installer.Url;
    }

    public void Dismiss()
    {
        using var held = TryLock("check.lock") ?? throw new IOException("正在检查更新，请稍后重试。");
        var cache = Read();
        Save(cache with { Dismissed = NewerVersion(cache.Release?.Version, cache.Error == null ? null : cache.Mirrors?.LatestVersion) });
    }

    public void SetAutomatic(bool enabled)
    {
        using var held = TryLock("check.lock") ?? throw new IOException("正在检查更新，请稍后重试。");
        Save(Read() with { Automatic = enabled });
    }

    public async Task RunDaily(CancellationToken ct)
    {
        try {
            await Task.Delay(TimeSpan.FromSeconds(20),ct);
            while (!ct.IsCancellationRequested) {
                try { await Check(true,ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                await Task.Delay(TimeSpan.FromHours(1),ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }

    public void StartDownload()
    {
        var release = Read().Release;
        if (!IsNew(release) || !ValidReleaseUrls(release!)) throw new IOException("请先检查可用的正式更新。");
        _ = BeginDownload(release!);
    }

    private Task BeginDownload(UpdateRelease release)
    {
        lock (gate) {
            if (downloadCancellation != null) {
                if (downloadVersion == release.Version) return downloadWork!;
                throw new IOException("另一版本正在下载。");
            }
            var held = TryLock("download.lock") ?? throw new IOException("另一窗口正在下载更新。");
            var operation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            downloadCancellation = operation;downloadVersion = release.Version;download = "downloading";downloadError = null;downloaded = 0;
            return downloadWork = Task.Run(() => Download(release, held, operation));
        }
    }

    public bool QueueUpdate(string dataRoot, CancellationToken stopping,
        Func<bool>? gameRunning = null, Action<ProcessStartInfo>? launch = null)
    {
        lock (gate) {
            if (queuedCancellation != null || queued?.State == "launched") return false;
            var record = Path.Combine(dataRoot, "install-manifest.json");
            NoLinks(record);
            if (!File.Exists(record) || new FileInfo(record).Length > 1024 * 1024)
                throw new IOException("无法确认现有安装。请通过安装器检查安装记录。");
            var recordHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(record))).ToLowerInvariant();
            var operation = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            queuedCancellation = operation;
            queued = new("checking");
            queuedWork = Task.Run(() => DownloadAndInstall(recordHash, operation, gameRunning ?? GameRunning, launch ?? Launch));
            return true;
        }
    }

    public Task WaitForQueuedHandoff()
    {
        lock (gate) return queuedWork;
    }

    public bool QueuedInstallerLaunched
    {
        get { lock (gate) return queued?.State == "launched"; }
    }

    private async Task DownloadAndInstall(string recordHash, CancellationTokenSource operation,
        Func<bool> gameRunning, Action<ProcessStartInfo> launch)
    {
        var ct = operation.Token;
        string? version = null;
        void Publish(string state, string? error = null) { lock (gate) queued = new(state, version, error); }
        try {
            var view = await Check(false, ct);
            var release = Read().Release;
            if (view.CheckError != null) throw new IOException(view.CheckError);
            if (!IsNew(release) || !ValidReleaseUrls(release!)) {
                Publish("current");
                return;
            }
            version = release!.Version;
            Publish("downloading");
            await BeginDownload(release).WaitAsync(ct);
            lock (gate) {
                if (download != "ready" || downloadVersion != version)
                    throw new IOException(downloadError ?? "安装包未通过校验。");
            }
            Publish("waiting");
            while (gameRunning()) await Task.Delay(500, ct);
            ct.ThrowIfCancellationRequested();
            var args = new[] { "--queued-update", current, recordHash, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--wait-previous" };
            await LaunchInstaller(release, ct, args, gameRunning, launch);
            Publish("launched");
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
            Publish("cancelled");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
            InvalidOperationException or HttpRequestException or OperationCanceledException) {
            Publish("failed", e.Message);
        } finally {
            lock (gate) {
                queuedCancellation = null;
                operation.Dispose();
            }
        }
    }

    private async Task Download(UpdateRelease release, FileStream held, CancellationTokenSource operation)
    {
        var ct = operation.Token;
        var path = PackagePath(release.Version);
        var part = path + ".part";
        try {
            NoLinks(path);NoLinks(part);NoLinks(HashPath(release.Version));
            foreach (var expired in Directory.EnumerateFiles(root, "*.part")) {
                NoLinks(expired);File.Delete(expired);
            }
            using var sum = await GetAsset(release.Checksum.Url, ct);
            var sumBytes = await ReadLimited(sum.Content, 4096, ct);
            var match = Regex.Match(System.Text.Encoding.ASCII.GetString(sumBytes).Trim(), @"^([a-fA-F0-9]{64})(?:[ \t]+\*?([^\r\n]+))?$");
            var expected = match.Groups[1].Value.ToLowerInvariant();
            if (!match.Success || (match.Groups[2].Success && match.Groups[2].Value != Path.GetFileName(path)) ||
                (release.Installer.Digest != null && release.Installer.Digest != expected) ||
                (release.Checksum.Digest != null && !HashEquals(SHA256.HashData(sumBytes), release.Checksum.Digest))) throw new IOException("更新校验清单不匹配。");
            using var response = await GetAsset(release.Installer.Url, ct);
            if (response.Content.Headers.ContentLength is long length && length != release.Installer.Bytes) throw new IOException("更新文件大小不符。");
            await using (var stream = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                var bytes = new byte[65536];
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                while (true) {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                    int count = await stream.ReadAsync(bytes, idle.Token);
                    if (count == 0) break;
                    total += count;
                    if (total > release.Installer.Bytes || total > MaxInstallerBytes) throw new IOException("更新文件超过预期大小。");
                    hash.AppendData(bytes, 0, count);await file.WriteAsync(bytes.AsMemory(0, count), ct);
                    lock (gate) downloaded = total;
                }
                if (total != release.Installer.Bytes || !HashEquals(hash.GetHashAndReset(), expected)) throw new IOException("安装包 SHA-256 或大小校验失败。");
                file.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(part, path, true);File.WriteAllText(HashPath(release.Version), expected);
            lock (gate) download = "ready";
        } catch (OperationCanceledException) {
            lock (gate) { download = "cancelled";downloadError = "下载已取消或超时，可以重试。"; }
        } catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException or ArgumentException) {
            lock (gate) { download = "failed";downloadError = "下载或校验未完成，请重试。"; }
        } finally {
            try { NoLinks(part);File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            held.Dispose();lock (gate) { downloadCancellation = null;operation.Dispose(); }
        }
    }

    internal static bool HashEquals(byte[] hash, string expected) => Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
    public void CancelDownload()
    {
        lock (gate) {
            queuedCancellation?.Cancel();
            downloadCancellation?.Cancel();
        }
    }

    public static bool GameRunning()
    {
        foreach (var name in new[] { "deadlock", "citadel" }) {
            var matches = Process.GetProcessesByName(name);
            foreach (var process in matches) process.Dispose();
            if (matches.Length > 0) return true;
        }
        return false;
    }

    public async Task StartInstaller(CancellationToken ct, bool waitPrevious = false)
    {
        var release = Read().Release;
        if (!IsNew(release) || !ValidReleaseUrls(release!)) throw new IOException("请先下载可用的正式更新。");
        await LaunchInstaller(release!, ct, waitPrevious ? ["--wait-previous"] : [], GameRunning, Launch);
    }

    private async Task LaunchInstaller(UpdateRelease release, CancellationToken ct, string[] arguments,
        Func<bool> gameRunning, Action<ProcessStartInfo> launch)
    {
        if (gameRunning()) throw new IOException("请先正常退出 Deadlock，再打开已下载的安装器。");
        using var held = TryLock("download.lock") ?? throw new IOException("下载仍在进行。");
        var path = PackagePath(release.Version);
        var checksum = HashPath(release.Version);
        NoLinks(path);NoLinks(checksum);
        if (!File.Exists(checksum) || new FileInfo(checksum).Length != 64) throw new IOException("请重新下载并校验安装器。");
        var expected = await File.ReadAllTextAsync(checksum, ct);
        if (release.Installer.Digest is { } digest && digest != expected) throw new IOException("已下载的安装器与正式发布不一致。");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != release.Installer.Bytes || !HashEquals(await SHA256.HashDataAsync(file, ct), expected)) throw new IOException("已下载的安装器校验失败，请重新下载。");
        if (gameRunning()) throw new IOException("Deadlock 仍在运行。");
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(path) { UseShellExecute = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        launch(start);
    }

    private static void Launch(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new IOException("无法启动已校验的安装器。");
    }

    public void Dispose() { CancelDownload();http.Dispose(); }
}

internal sealed record UpdatePreference(bool Enabled);
