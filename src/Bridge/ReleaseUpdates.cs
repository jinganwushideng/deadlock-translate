using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

internal sealed record ReleaseAsset(string Url, long Bytes, string? Digest);
internal sealed record ReleaseSource(string Name, ReleaseAsset Installer, ReleaseAsset Checksum);
internal sealed record UpdateRelease(string Version, string Summary, ReleaseAsset? Installer, ReleaseAsset? Checksum,
    ReleaseSource? Cnb = null);
internal sealed record UpdateMirrors(string? QuarkVersion, string? BaiduVersion)
{
    internal string? LatestVersion => ReleaseUpdates.NewerVersion(QuarkVersion, BaiduVersion);
}
internal sealed record UpdateCache(DateTimeOffset? LastAttempt = null, DateTimeOffset? LastSuccess = null,
    DateTimeOffset? RetryAt = null, UpdateRelease? Release = null, string? Dismissed = null, string? Error = null, bool Automatic = true,
    UpdateMirrors? Mirrors = null, DateTimeOffset? GitHubRetryAt = null, string? RejectedVersion = null);
internal sealed record UpdateStatus(string CurrentVersion, bool Available, string? Version, string? Summary, long Size,
    DateTimeOffset? LastChecked, DateTimeOffset? RetryAt, string? CheckError, string Download, long Downloaded, string? DownloadError, bool Automatic,
    UpdateMirrors? Mirrors, string? MirrorVersion, bool MirrorAvailable, string? PublishedVersion = null,
    QueuedUpdateStatus? Queue = null, string? DownloadSource = null, string? ReleaseSource = null,
    bool ExitReminderEnabled = true, string? DownloadKind = null, long TransferSize = 0);
internal sealed record QueuedUpdateStatus(string State, string? Version = null, string? Error = null);

internal sealed partial class ReleaseUpdates : IDisposable
{
    internal const long MaxInstallerBytes = 512L * 1024 * 1024;
    private const string Repository = "jinganwushideng/deadlock-translate";
    internal const string GitHubReleases = "https://github.com/" + Repository + "/releases";
    internal const string CnbReleases = "https://cnb.cool/" + Repository + "/-/releases";
    private const string CnbVersion = "https://cnb.cool/" + Repository + "/-/git/raw/main/version.json";
    private const string GitHubVersion = "https://raw.githubusercontent.com/" + Repository + "/main/version.json";
    private const string FullQuarkShareId = "c1607fa70d06";
    private const string LiteQuarkShareId = "117199cfb0ee";
    internal const string QuarkShare = "https://pan.quark.cn/s/" + FullQuarkShareId;
    private const string LiteQuarkShare = "https://pan.quark.cn/s/" + LiteQuarkShareId;
    internal const string BaiduShare = "https://pan.baidu.com/s/57AtWQ03EihtRa28UXVheCA";
    private const string LiteBaiduShare = "https://pan.baidu.com/s/5bt0tbzCMjH1QTmMHX27YUw";
    internal const string LegacyQuarkShare = "https://pan.quark.cn/s/edde8867941a";
    internal const string LegacyBaiduShare = "https://pan.baidu.com/s/5vlaAkKuSSR2eTMtVUgCWdQ";
    public string QuarkDownloadUrl => lite ? LiteQuarkShare : QuarkShare;
    public string BaiduDownloadUrl => lite ? LiteBaiduShare : BaiduShare;
    public string GitHubDownloadPage => DownloadPage(GitHubReleases);
    public string CnbDownloadPage => DownloadPage(CnbReleases);
    private const string QuarkApi = "https://drive-h.quark.cn/1/clouddrive/share/sharepage/";
    private const string QuarkQuery = "?pr=ucpro&fr=pc&uc_param_str=";
    private static readonly Regex FolderVersion = new(@"(?:最新版本|最新版)\s*[:：]?\s*(v?[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex CnbAssetPath = new(@"\A/assets/[a-zA-Z0-9_-]{1,32}/[a-zA-Z0-9_-]{1,128}\z", RegexOptions.CultureInvariant);
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private const string ReleaseList = $"https://api.github.com/repos/{Repository}/releases";
    private const string LiteTagPrefix = "lite-v";
    private readonly bool lite;
    private readonly string root;
    private readonly string reminderRoot;
    private readonly string current;
    private readonly string? buildId;
    private readonly string? installerPath;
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
    // A queued launch needs the digest obtained from a publisher in this download,
    // even if the package and its local checksum were both already on disk.
    private string? verifiedDownloadDigest;
    private string? downloadSource;
    private string? downloadKind;
    private long transferSize;
    internal const int SpeedSampleBytes = 1024 * 1024;
    internal const int DeltaSampleBytes = 16 * 1024;

    private sealed record Lookup(UpdateRelease? Release = null, string? Error = null, DateTimeOffset? RetryAt = null);
    private sealed record CheckedSource(ReleaseSource Source, string? Digest, double SampleSpeed);
    private sealed class UpdateConflict() : IOException("GitHub 与 CNB 的同版本校验信息不一致，请稍后检查更新或使用网盘。");

    public ReleaseUpdates(string stateRoot, string current, HttpMessageHandler? transport = null, Func<DateTimeOffset>? clock = null,
        bool lite = false, string? exitReminderRoot = null, string? buildId = null, string? installerPath = null)
    {
        root = Path.Combine(stateRoot, lite ? "release-updates-lite" : "release-updates");
        reminderRoot = Path.Combine(exitReminderRoot ?? stateRoot, "release-updates");
        this.current = current;
        this.buildId = buildId;
        this.installerPath = installerPath;
        now = clock ?? (() => DateTimeOffset.UtcNow);
        this.lite = lite;
        http = new HttpClient(transport ?? new SocketsHttpHandler {
            AllowAutoRedirect = false, UseCookies = false, MaxResponseDrainSize = 0
        }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeadlockTranslate/" + current);
    }

    internal static Version? ParseVersion(string? value)
    {
        if (value is null || !Regex.IsMatch(value, @"\Av?[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\z", RegexOptions.CultureInvariant)) return null;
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

    private FileStream? TryLock(string name, string? directory = null)
    {
        directory ??= root;
        var path = Path.Combine(directory, name);
        NoLinks(path);
        Directory.CreateDirectory(directory);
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

    private bool IsNew(UpdateRelease? release) => ParseVersion(release?.Version) is { } next && next > ParseVersion(current) &&
        Sources(release!).Length != 0;
    private string PackagePath(string version) => Path.Combine(root, InstallerName(version,lite));
    private string HashPath(string version) => PackagePath(version) + ".sha256";
    public UpdateStatus Status()
    {
        var cache = Read();
        var release = IsNew(cache.Release) ? cache.Release : null;
        var mirrors = cache.Error == null ? null : cache.Mirrors;
        var mirrorVersion = mirrors?.LatestVersion;
        if (!(ParseVersion(mirrorVersion) > ParseVersion(current))) mirrorVersion = null;
        var sources = cache.Release is { } published ? Sources(published) : [];
        lock (gate) {
            var sameDownload = downloadVersion != null && downloadVersion == release?.Version;
            var rejected = cache.RejectedVersion != null && cache.RejectedVersion == release?.Version;
            var state = sameDownload ? download : "idle";
            if (!rejected && release != null && state == "idle" && File.Exists(PackagePath(release.Version)) && File.Exists(HashPath(release.Version))) state = "ready";
            return new(current, !rejected && ParseVersion(release?.Version) > ParseVersion(cache.Dismissed), release?.Version, release?.Summary,
                release != null ? sources[0].Installer.Bytes : 0, cache.LastSuccess, cache.RetryAt, cache.Error,
                state, sameDownload ? downloaded : 0, sameDownload ? downloadError : null, cache.Automatic,
                mirrors, mirrorVersion, ParseVersion(mirrorVersion) > ParseVersion(cache.Dismissed) &&
                    ParseVersion(mirrorVersion) > ParseVersion(release?.Version),
                lite && sources.Length != 0 ? cache.Release?.Version : null, queued, sameDownload ? downloadSource : null,
                sources.Length == 2 ? "both" : sources.FirstOrDefault()?.Name, ExitReminderEnabled,
                sameDownload ? downloadKind : null, sameDownload ? transferSize : 0);
        }
    }

    public Task<UpdateStatus> Check(bool automatic, CancellationToken token) => Check(automatic, token, onExit: false);

    private async Task<UpdateStatus> Check(bool automatic, CancellationToken token, bool onExit)
    {
        using var held = TryLock("check.lock");
        if (held == null) return Status();
        var cache = Read();
        var utc = now();
        if (automatic && !cache.Automatic) return Status();
        var interval = onExit ? TimeSpan.FromMinutes(10) : automatic ? TimeSpan.FromHours(24) : TimeSpan.FromSeconds(30);
        if (cache.RetryAt > utc || (cache.LastAttempt is { } last && utc >= last && utc - last < interval)) return Status();
        var limit = onExit ? TimeSpan.FromMilliseconds(2750) : TimeSpan.FromSeconds(8);
        var channels = await Task.WhenAll(ReadGitHub(utc, cache.GitHubRetryAt, limit, token), ReadPublicVersion("cnb", limit, token));
        var github = channels[0];
        var cnb = channels[1];
        if (onExit && github.Error != null && cnb.Error != null) {
            if (github.RetryAt != cache.GitHubRetryAt && github.RetryAt.HasValue) Save(cache with { GitHubRetryAt = github.RetryAt });
            return Status() with { CheckError = "GitHub 和 CNB 本次均未确认更新。" };
        }
        if (github.Error != null && cnb.Release == null && github.RetryAt > utc) {
            var fallback = await ReadPublicVersion("github", limit, token);
            if (fallback.Release != null) github = fallback with { RetryAt = github.RetryAt };
        }
        var result = cache with { LastAttempt = utc, GitHubRetryAt = github.RetryAt };
        try {
            // Keep previously validated releases when their publisher is temporarily unavailable.
            var githubRelease = github.Release ?? (github.Error != null ? GitHubOnly(cache.Release) : null);
            var cnbRelease = cnb.Release ?? (cnb.Error != null ? CnbOnly(cache.Release) : null);
            var release = Combine(githubRelease, cnbRelease);
            if (release?.Version == cache.RejectedVersion && cache.RejectedVersion != null) {
                if (github.Release?.Version != release?.Version || cnb.Release?.Version != release?.Version ||
                    github.Release?.Installer?.Digest == null) throw new UpdateConflict();
                result = result with { RejectedVersion = null };
            }
            if (github.Error == null || cnb.Error == null) {
                result = result with { LastSuccess = utc, RetryAt = null, Release = release, Error = null, Mirrors = null };
            } else {
                var versions = await Task.WhenAll(TryReadMirror(ReadQuark, token), TryReadMirror(ReadBaidu, token));
                result = result with { Release = release, Error = "GitHub 和 CNB 暂时无法检查，请稍后重试或使用网盘。",
                    RetryAt = utc.AddMinutes(2), Mirrors = new(versions[0], versions[1]) };
            }
        } catch (UpdateConflict conflict) {
            result = result with { Release = null, Error = conflict.Message, RetryAt = utc.AddMinutes(2), Mirrors = null,
                RejectedVersion = github.Release?.Version ?? cnb.Release?.Version ?? cache.RejectedVersion };
        }
        token.ThrowIfCancellationRequested();
        Save(result);
        return Status();
    }

    private static bool NetworkFailure(Exception e) => e is HttpRequestException or IOException or JsonException or
        OperationCanceledException or InvalidOperationException;

    private async Task<Lookup> ReadGitHub(DateTimeOffset utc, DateTimeOffset? retryAt, TimeSpan limit, CancellationToken token)
    {
        if (retryAt > utc) return new(Error: "GitHub 暂时限制检查频率。", RetryAt: retryAt);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        try {
            UpdateRelease? release = null;
            for (var page = 1; page <= 10; page++) {
                var uri = lite ? new Uri($"{ReleaseList}?per_page=30&page={page}") : Latest;
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden) {
                    var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - utc) ?? TimeSpan.FromMinutes(30);
                    return new(Error: "GitHub 暂时限制检查频率。", RetryAt: utc.AddSeconds(Math.Clamp(retry.TotalSeconds, 60, 86400)));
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
                return new(release);
            }
            return new(release);
        } catch (Exception e) when (!token.IsCancellationRequested && NetworkFailure(e)) {
            return new(Error: "无法读取 GitHub 更新。");
        }
    }

    private async Task<Lookup> ReadPublicVersion(string name, TimeSpan limit, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        try {
            var ct = timeout.Token;
            using var response = await http.GetAsync(name == "cnb" ? CnbVersion : GitHubVersion, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await ReadLimited(response.Content, 65536, ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty(lite ? "liteVersion" : "version", out var value) ||
                value.ValueKind != JsonValueKind.String || value.GetString() is not { } version || !CanonicalVersion(version))
                throw new JsonException("Invalid edition version");
            var source = await ReadPublishedSource(version, name, ct);
            return name == "cnb" ? new(new(version, "", null, null, source))
                : new(new(version, "", source.Installer, source.Checksum));
        } catch (Exception e) when (!token.IsCancellationRequested && NetworkFailure(e)) {
            return new(Error: name == "cnb" ? "无法确认 CNB 正式发布附件。" : "无法确认 GitHub 正式发布附件。");
        }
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
            Content = new StringContent(JsonSerializer.Serialize(new { pwd_id = lite ? LiteQuarkShareId : FullQuarkShareId, passcode = "", support_visit_limit_private_share = true }),
                Encoding.UTF8, "application/json")
        };
        using var tokenResponse = await ReadQuarkResponse(tokenRequest, ct);
        if (!TryQuarkData(tokenResponse.RootElement, out var tokenData) || !tokenData.TryGetProperty("stoken", out var token) ||
            token.ValueKind != JsonValueKind.String || token.GetString() is not { Length: > 0 and <= 2048 } value) return null;
        using var detailRequest = new HttpRequestMessage(HttpMethod.Get, QuarkApi + "detail" + QuarkQuery +
            "&ver=2&pwd_id=" + (lite ? LiteQuarkShareId : FullQuarkShareId) + "&stoken=" + Uri.EscapeDataString(value) + "&pdir_fid=0&_page=1&_size=50&_fetch_share=1");
        using var detailResponse = await ReadQuarkResponse(detailRequest, ct);
        return TryQuarkData(detailResponse.RootElement, out var data) && data.TryGetProperty("list", out var list)
            ? LatestFolder(list, "dir", "file_name", JsonValueKind.True) : null;
    }

    private async Task<string?> ReadBaidu(CancellationToken ct)
    {
        using var response = await http.GetAsync(BaiduDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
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
                    url.GetString() != ReleaseAssetUrl(version, lite, name, "github") ||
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

    private static bool IsAllowedAsset(Uri uri, string original, string source)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;
        if (uri.AbsoluteUri == original) return true;
        return source == "cnb" ? uri.Host == "asset.cnb.cool" && CnbAssetPath.IsMatch(uri.AbsolutePath) :
            uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";
    }

    private async Task<HttpResponseMessage> GetAsset(ReleaseSource source, bool checksum, CancellationToken ct, long? sampleBytes = null)
    {
        var url = (checksum ? source.Checksum : source.Installer).Url;
        var uri = new Uri(url);
        for (int i = 0; i < 5; i++) {
            if (!IsAllowedAsset(uri, url, source.Name)) throw new IOException("更新文件来源不符合校验规则。");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (sampleBytes is long size) request.Headers.Range = new RangeHeaderValue(0, size - 1);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location) {
                uri = new Uri(uri, location);
                response.Dispose();
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK && (sampleBytes == null || response.StatusCode != HttpStatusCode.PartialContent)) {
                response.Dispose();
                throw new IOException("更新文件暂时无法下载。");
            }
            return response;
        }
        throw new IOException("更新文件重定向次数过多。");
    }

    private static bool CanonicalVersion(string? version) => version != null && !version.StartsWith('v') && ParseVersion(version) != null;
    private static bool ValidDigest(string? digest) => digest == null || Regex.IsMatch(digest, @"\A[0-9a-fA-F]{64}\z");

    private bool ValidSource(ReleaseSource source, string version) => CanonicalVersion(version) &&
        source.Installer != null && source.Checksum != null && source.Name is "github" or "cnb" &&
        source.Installer.Url == ReleaseAssetUrl(version, lite, InstallerName(version, lite), source.Name) &&
        source.Checksum.Url == source.Installer.Url + ".sha256" &&
        source.Installer.Bytes is >= 2 and <= MaxInstallerBytes && source.Checksum.Bytes is > 0 and <= 4096 &&
        ValidDigest(source.Installer.Digest) && ValidDigest(source.Checksum.Digest) &&
        (source.Name == "github" || source.Installer.Digest != null && source.Checksum.Digest != null);

    private ReleaseSource[] Sources(UpdateRelease release)
    {
        var sources = new List<ReleaseSource>(2);
        if (release.Installer != null && release.Checksum != null) {
            var github = new ReleaseSource("github", release.Installer, release.Checksum);
            if (ValidSource(github, release.Version)) sources.Add(github);
        }
        if (release.Cnb is { Name: "cnb" } cnb && ValidSource(cnb, release.Version)) sources.Add(cnb);
        return sources.ToArray();
    }

    private UpdateRelease? GitHubOnly(UpdateRelease? release) => release != null && Sources(release).Any(source => source.Name == "github")
        ? release with { Cnb = null } : null;

    private UpdateRelease? CnbOnly(UpdateRelease? release) => release != null && Sources(release).Any(source => source.Name == "cnb")
        ? release with { Installer = null, Checksum = null } : null;

    private static UpdateRelease? Combine(UpdateRelease? github, UpdateRelease? cnb)
    {
        if (github == null || cnb == null) return github ?? cnb;
        var difference = ParseVersion(github.Version)!.CompareTo(ParseVersion(cnb.Version));
        if (difference < 0) return cnb;
        if (difference > 0) return github;
        var cnbInstaller = cnb.Cnb!.Installer;
        if (github.Installer!.Bytes != cnbInstaller.Bytes || github.Installer.Digest is { } digest && !SameDigest(digest, cnbInstaller.Digest))
            throw new UpdateConflict();
        // Each publisher's exact tag remains part of its canonical asset URLs.
        return github.Version == cnb.Version ? github with { Cnb = cnb.Cnb } : github;
    }

    private static string ReleaseTag(string version, bool lite) => (lite ? LiteTagPrefix : "v") + version;

    private static string ReleaseAssetUrl(string version, bool lite, string name, string source) => source == "cnb"
        ? $"{CnbReleases}/download/{ReleaseTag(version, lite)}/{name}"
        : $"{GitHubReleases}/download/{ReleaseTag(version, lite)}/{name}";

    private string DownloadPage(string releases)
    {
        var release = Read().Release;
        return release != null && Sources(release).Length != 0 ? $"{releases}/tag/{ReleaseTag(release.Version, lite)}" : releases;
    }

    internal static bool IsPublicUpdatePage(string url)
    {
        if (url is QuarkShare or LiteQuarkShare or BaiduShare or LiteBaiduShare or LegacyQuarkShare or LegacyBaiduShare or
            GitHubReleases or CnbReleases) return true;
        foreach (var prefix in new[] { GitHubReleases + "/tag/", CnbReleases + "/tag/" }) {
            if (!url.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var tag = url[prefix.Length..];
            if (tag.StartsWith(LiteTagPrefix, StringComparison.Ordinal)) return CanonicalVersion(tag[LiteTagPrefix.Length..]);
            return tag.StartsWith('v') && CanonicalVersion(tag[1..]);
        }
        return false;
    }

    private ReleaseSource ExactSource(string version, string name, long expectedSize = 0, string? expectedDigest = null)
    {
        var url = ReleaseAssetUrl(version, lite, InstallerName(version, lite), name);
        return new(name, new(url, expectedSize, expectedDigest), new(url + ".sha256", 0, null));
    }

    private static bool SameDigest(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private async Task<(string Digest, byte[] Bytes)> ReadChecksum(ReleaseSource source, CancellationToken ct)
    {
        using var response = await GetAsset(source, true, ct);
        if (response.Content.Headers.ContentLength is > 4096) throw new IOException("更新校验清单超过大小限制。");
        var bytes = await ReadLimited(response.Content, 4096, ct);
        var match = Regex.Match(Encoding.ASCII.GetString(bytes).Trim(), @"\A([a-fA-F0-9]{64})(?:[ \t]+\*?([^\r\n]+))?\z");
        if (!match.Success || match.Groups[2].Success && match.Groups[2].Value != Path.GetFileName(source.Installer.Url))
            throw new IOException("更新校验清单不匹配。");
        var digest = match.Groups[1].Value.ToLowerInvariant();
        if (source.Installer.Digest != null && !SameDigest(source.Installer.Digest, digest) ||
            source.Checksum.Digest != null && !HashEquals(SHA256.HashData(bytes), source.Checksum.Digest))
            throw new UpdateConflict();
        if (source.Checksum.Bytes > 0 && bytes.Length != source.Checksum.Bytes)
            throw new IOException("更新校验清单大小不符。");
        return (digest, bytes);
    }

    private static long ProbeSize(HttpResponseMessage response, long requested, long knownSize)
    {
        var length = response.Content.Headers.ContentLength;
        if (response.StatusCode == HttpStatusCode.PartialContent) {
            var range = response.Content.Headers.ContentRange;
            if (range is not { Unit: "bytes", From: 0 } || range.To != requested - 1 ||
                length is long partialLength && partialLength != requested)
                throw new IOException("更新文件分段响应不正确。");
            length = range.Length;
        }
        var size = length ?? knownSize;
        if (size < requested || size > MaxInstallerBytes || knownSize > 0 && size != knownSize)
            throw new IOException("更新文件大小不符。");
        return size;
    }

    private async Task<(long Size, double BytesPerSecond)> Probe(ReleaseSource source, long requested, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        using var response = await GetAsset(source, false, ct, requested);
        var size = ProbeSize(response, requested, source.Installer.Bytes);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[32768];
        var read = await stream.ReadAtLeastAsync(bytes.AsMemory(0, 2), 2, false, ct);
        if (read != 2 || bytes[0] != 'M' || bytes[1] != 'Z') throw new IOException("下载响应不是安装包。");
        long received = read;
        while (received < requested) {
            var count = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, requested - received)), ct);
            if (count == 0) throw new IOException("下载测试响应不完整。");
            received += count;
        }
        return (size, received / Math.Max(0.000001, watch.Elapsed.TotalSeconds));
    }

    private async Task<ReleaseSource> ReadPublishedSource(string version, string name, CancellationToken ct)
    {
        var source = ExactSource(version, name);
        var probe = Probe(source, 2, ct);
        var checksum = ReadChecksum(source, ct);
        await Task.WhenAll(probe, checksum);
        var (digest, bytes) = await checksum;
        return source with {
            Installer = source.Installer with { Bytes = (await probe).Size, Digest = digest },
            Checksum = source.Checksum with { Bytes = bytes.Length, Digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() }
        };
    }

    internal static string InstallerStem(bool lite) => lite ? "DeadlockTranslate-Lite-Setup" : "DeadlockTranslate-Setup";
    private static string InstallerName(string version, bool lite) => $"{InstallerStem(lite)}-{version}.exe";

    public string CurrentInstallerUrl()
    {
        var release = Read().Release;
        if (!IsNew(release)) throw new IOException("请先检查可用的正式更新。");
        return Sources(release!)[0].Installer.Url;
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

    private string ExitReminderPath => Path.Combine(reminderRoot, "exit-reminder.disabled");
    internal bool ExitReminderEnabled {
        get {
            NoLinks(ExitReminderPath);
            return !File.Exists(ExitReminderPath);
        }
    }

    public void SetExitReminder(bool enabled)
    {
        var path = ExitReminderPath;
        NoLinks(path);
        if (enabled) {
            if (File.Exists(path)) File.Delete(path);
        } else {
            Directory.CreateDirectory(reminderRoot);
            using var marker = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
            marker.Flush(true);
        }
    }

    internal FileStream? TryEnterExitPrompt() => TryLock("exit-prompt.lock", reminderRoot);

    internal async Task<UpdateStatus?> CheckForExitUpdate(CancellationToken ct)
    {
        lock (gate) {
            if (downloadCancellation != null || queuedCancellation != null || queued?.State == "launched") return null;
        }
        var status = Status();
        if (!status.Automatic || !status.ExitReminderEnabled) return null;
        if (status.LastChecked is not { } last || now() < last || now() - last >= TimeSpan.FromMinutes(10)) {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try { status = await Check(true, timeout.Token, onExit: true); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
                if (status.LastChecked is not { } checkedAt || now() - checkedAt >= TimeSpan.FromHours(24)) return null;
            }
        }
        lock (gate) {
            if (downloadCancellation != null || queuedCancellation != null || queued?.State == "launched") return null;
        }
        return status.CheckError == null && status.Automatic && status.ExitReminderEnabled && status.Available ? status : null;
    }

    public async Task RunDaily(CancellationToken ct, Action<CleanupResult>? reportCleanup = null)
    {
        try {
            await Task.Delay(TimeSpan.FromSeconds(20),ct);
            var cleanup = CleanupInstalledPackages(AppContext.BaseDirectory, ct);
            if (cleanup.Removed != 0 || cleanup.Deferred != 0) reportCleanup?.Invoke(cleanup);
            while (!ct.IsCancellationRequested) {
                try { await Check(true,ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                await Task.Delay(TimeSpan.FromHours(1),ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }

    public void StartDownload()
    {
        var cache = Read();
        var release = cache.Release;
        if (!IsNew(release)) throw new IOException("没有可下载的正式更新，请稍后检查或使用本版本网盘。");
        if (cache.RejectedVersion == release!.Version) throw new UpdateConflict();
        _ = BeginDownload(release!);
    }

    public async Task StartDownloadAfterCheck(CancellationToken ct)
    {
        if (!IsNew(Read().Release)) await Check(false, ct);
        ct.ThrowIfCancellationRequested();
        StartDownload();
    }

    private Task BeginDownload(UpdateRelease release)
    {
        lock (gate) {
            if (downloadCancellation != null) {
                if (downloadVersion == release.Version) return downloadWork!;
                throw new IOException("另一版本正在下载。");
            }
            var held = TryLock("download.lock") ?? throw new IOException("另一窗口正在下载更新。");
            var operation = new CancellationTokenSource();
            downloadCancellation = operation;
            downloadVersion = release.Version;
            verifiedDownloadDigest = null;
            download = "downloading";
            downloadError = null;
            downloaded = 0;
            downloadSource = null;
            downloadKind = null;
            transferSize = 0;
            return downloadWork = Task.Run(() => Download(release, held, operation));
        }
    }

    public bool QueueUpdate(string dataRoot, CancellationToken stopping,
        Func<bool>? gameRunning = null, Action<ProcessStartInfo>? launch = null, string? confirmedVersion = null)
    {
        lock (gate) {
            if (queuedCancellation != null || queued?.State == "launched") return false;
            if (confirmedVersion != null && !CanonicalVersion(confirmedVersion))
                throw new IOException("更新版本无效，请重新检查。");
            string recordHash;
            try {
                var record = Path.Combine(dataRoot, "install-manifest.json");
                NoLinks(record);
                using var stream = File.OpenRead(record);
                if (stream.Length is < 2 or > 1024 * 1024) throw new IOException();
                recordHash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                // An explicit click is still consent if its first preflight fails.
                // Keep the failure for the exit handler instead of asking again.
                queued = new("failed", confirmedVersion, "无法确认现有安装。请通过安装器检查安装记录。");
                queuedWork = Task.CompletedTask;
                return true;
            }
            var operation = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            queuedCancellation = operation;
            queued = new("checking");
            queuedWork = Task.Run(() => DownloadAndInstall(recordHash, operation,
                gameRunning ?? StableGameCheck(GameRunning, initiallyPlaying: true), launch ?? Launch, confirmedVersion));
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

    internal QueuedUpdateStatus? QueuedStatus { get { lock (gate) return queued; } }

    private async Task DownloadAndInstall(string recordHash, CancellationTokenSource operation,
        Func<bool> gameRunning, Action<ProcessStartInfo> launch, string? confirmedVersion)
    {
        var ct = operation.Token;
        string? version = confirmedVersion;
        void Publish(string state, string? error = null) { lock (gate) queued = new(state, version, error); }
        try {
            if (confirmedVersion == null) await Check(false, ct);
            var release = Read().Release;
            if (confirmedVersion != null && release?.Version != confirmedVersion)
                throw new IOException("正式更新版本已变化，请重新检查。");
            if (!IsNew(release)) {
                var view = Status();
                if (view.CheckError != null) throw new IOException(view.CheckError);
                Publish("current");
                return;
            }
            version = release!.Version;
            Publish("downloading");
            await BeginDownload(release).WaitAsync(ct);
            string trustedDigest;
            lock (gate) {
                ct.ThrowIfCancellationRequested();
                if (download != "ready" || downloadVersion != version)
                    throw new IOException(downloadError ?? "安装包未通过校验。");
                trustedDigest = verifiedDownloadDigest ?? throw new IOException("暂时无法从发布站确认安装包校验值，已停止自动更新。");
            }
            Publish("waiting");
            var args = new[] { "--queued-update", current, recordHash, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--wait-previous" };
            while (true) {
                while (gameRunning()) await Task.Delay(500, ct);
                ct.ThrowIfCancellationRequested();
                try {
                    await LaunchInstaller(release, ct, args, gameRunning, launch, trustedDigest);
                    break;
                } catch (GameRestartedException) {
                    // The game came back during hashing. Drop all locks, then
                    // verify the package again after the next stable exit.
                }
            }
            Publish("launched");
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
            Publish("cancelled");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
            InvalidOperationException or HttpRequestException or OperationCanceledException) {
            if (ct.IsCancellationRequested) Publish("cancelled");
            else Publish("failed", e.Message);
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
        var finished = "failed";
        string? publisherDigest = null;
        string? failure = null;
        try {
            ct.ThrowIfCancellationRequested();
            NoLinks(path);NoLinks(part);NoLinks(HashPath(release.Version));
            CleanupPartials(ct);
            var sources = Sources(release);
            var known = sources[0];
            if (sources.Length == 1) {
                var alternate = ExactSource(release.Version, known.Name == "github" ? "cnb" : "github", known.Installer.Bytes);
                sources = alternate.Name == "github" ? [alternate, known] : [known, alternate];
            }
            var basis = FindDeltaBase();
            var sampleSize = basis == null ? SpeedSampleBytes : DeltaSampleBytes;
            var checks = await Task.WhenAll(sources.Select(source => CheckDownloadSource(source, sampleSize, ct)));
            var expected = known.Installer.Digest;
            foreach (var check in checks) {
                if (check.Digest == null) continue;
                if (expected != null && !SameDigest(expected, check.Digest)) throw new UpdateConflict();
                publisherDigest = expected = check.Digest;
            }
            if (expected == null) throw new IOException("无法确认安装包 SHA-256。");

            if (Read().RejectedVersion == release.Version) throw new UpdateConflict();
            if (await VerifiedPackage(release, expected, ct)) {
                File.WriteAllText(HashPath(release.Version), expected);
                Transfer("cached", null, 0);
                finished = "ready";
                return;
            }
            async Task CommitVerifiedInstaller()
            {
                for (int attempt = 0; ; attempt++) {
                    ct.ThrowIfCancellationRequested();
                    if (Read().RejectedVersion == release.Version) throw new UpdateConflict();
                    NoLinks(part); NoLinks(path); NoLinks(HashPath(release.Version));
                    try { File.Move(part, path, true); break; }
                    catch (IOException error) when (attempt < SharingRetries && (error.HResult & 0xffff) is 32 or 33) {
                        await WaitForFile(attempt, ct);
                    }
                }
                File.WriteAllText(HashPath(release.Version), expected);
                finished = "ready";
            }
            if (basis != null && await TryDelta(basis, release, checks, expected, part, ct)) {
                await CommitVerifiedInstaller();
                return;
            }
            ct.ThrowIfCancellationRequested();
            var kind = downloadKind == "delta" ? "fallback" : "full";
            foreach (var check in checks.OrderByDescending(item => item.SampleSpeed)) {
                if (check.Digest == null) continue;
                Transfer(kind, check.Source.Name, known.Installer.Bytes);
                try {
                    await DownloadOne(check.Source, expected, part, ct);
                    await CommitVerifiedInstaller();
                    return;
                } catch (Exception e) when (!ct.IsCancellationRequested && e is not UpdateConflict && NetworkFailure(e)) {
                    File.Delete(part);
                }
            }
            throw new IOException("两个下载源暂时无法完成下载。");
        } catch (UpdateConflict conflict) {
            Reject(release.Version);
            try { NoLinks(HashPath(release.Version)); File.Delete(HashPath(release.Version)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            failure = conflict.Message;
        } catch (Exception e) when (ct.IsCancellationRequested && NetworkFailure(e)) {
            finished = "cancelled";
            failure = "下载已取消，可以重试。";
        } catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException or ArgumentException) {
            failure = "在线下载或校验未完成，请重试或使用本版本的夸克、百度网盘。";
        } finally {
            try { NoLinks(part);File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            lock (gate) {
                held.Dispose();
                downloadCancellation = null;
                operation.Dispose();
                download = finished;
                verifiedDownloadDigest = finished == "ready" ? publisherDigest : null;
                downloadError = failure;
            }
        }
    }

    private void Reject(string version)
    {
        try {
            using var held = TryLock("check.lock");
            if (held == null) return;
            var state = Read();
            if (state.Release?.Version == version)
                Save(state with { RejectedVersion = version, Error = new UpdateConflict().Message });
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task<CheckedSource> CheckDownloadSource(ReleaseSource source, int sampleSize, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        var sample = MeasureSpeed(source, sampleSize, timeout.Token, ct);
        var checksum = ReadChecksum(source, timeout.Token);
        try { await Task.WhenAll(sample, checksum); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not UpdateConflict && NetworkFailure(e)) {
            return new(source, null, await sample);
        }
        return new(source, (await checksum).Digest, await sample);
    }

    private async Task<double> MeasureSpeed(ReleaseSource source, int sampleSize, CancellationToken timeout, CancellationToken ct)
    {
        try { return (await Probe(source, Math.Min(source.Installer.Bytes, sampleSize), timeout)).BytesPerSecond; }
        catch (Exception e) when (!ct.IsCancellationRequested && NetworkFailure(e)) { return 0; }
    }

    private async Task DownloadOne(ReleaseSource source, string expected, string part, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        idle.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await GetAsset(source, false, idle.Token);
        idle.CancelAfter(Timeout.InfiniteTimeSpan);
        if (response.Content.Headers.ContentLength is long length && length != source.Installer.Bytes)
            throw new IOException("更新文件大小不符。");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        var bytes = new byte[65536];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var bodyIdle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        bodyIdle.CancelAfter(TimeSpan.FromSeconds(30));
        var count = await stream.ReadAtLeastAsync(bytes, 2, false, bodyIdle.Token);
        if (count < 2 || bytes[0] != 'M' || bytes[1] != 'Z') throw new IOException("下载响应不是安装包。");
        long total = 0;
        while (count != 0) {
            total += count;
            if (total > source.Installer.Bytes || total > MaxInstallerBytes) throw new IOException("更新文件超过预期大小。");
            hash.AppendData(bytes, 0, count);
            await file.WriteAsync(bytes.AsMemory(0, count), timeout.Token);
            lock (gate) downloaded = total;
            bodyIdle.CancelAfter(TimeSpan.FromSeconds(30));
            count = await stream.ReadAsync(bytes, bodyIdle.Token);
        }
        if (total != source.Installer.Bytes || !HashEquals(hash.GetHashAndReset(), expected))
            throw new IOException("安装包 SHA-256 或大小校验失败。");
        file.Flush(true);
    }

    private async Task<bool> VerifiedPackage(UpdateRelease release, string expected, CancellationToken ct)
    {
        var path = PackagePath(release.Version);
        if (!File.Exists(path)) return false;
        await using var file = await OpenInstallerForVerification(path, ct);
        return file.Length == Sources(release)[0].Installer.Bytes && HashEquals(await SHA256.HashDataAsync(file, ct), expected);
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

    private sealed class GameRestartedException() : IOException("请先正常退出 Deadlock，再打开已下载的安装器。");

    // A process can disappear briefly when Steam restarts the game. Match the
    // lifecycle observer's grace period, without delaying an already confirmed exit.
    internal static Func<bool> StableGameCheck(Func<bool> running, bool initiallyPlaying = false, Func<long>? clock = null)
    {
        clock ??= () => Environment.TickCount64;
        bool seen = initiallyPlaying;
        long? absent = null;
        return () => {
            if (running()) { seen = true; absent = null; return true; }
            if (!seen) return false;
            var time = clock();
            absent ??= time;
            return time - absent.Value < 10_000;
        };
    }

    public async Task StartInstaller(CancellationToken ct, bool waitPrevious = false)
    {
        var release = Read().Release;
        if (!IsNew(release)) throw new IOException("请先下载可用的正式更新。");
        await LaunchInstaller(release!, ct, waitPrevious ? ["--wait-previous"] : [], GameRunning, Launch);
    }

    // Ten bounded waits total just under 24 seconds. Only sharing and lock
    // violations are eligible. Cancellation always interrupts a pending retry.
    private const int SharingRetries = 10;
    private static Task WaitForFile(int attempt, CancellationToken ct) => Task.Delay(Math.Min(4000, 125 << attempt), ct);

    internal static async Task<FileStream> OpenInstallerForVerification(string path, CancellationToken ct)
    {
        // Windows may briefly hold a newly published EXE. Keep the read lock
        // through verification and launch. Never retry a changed digest.
        for (int attempt = 0; ; attempt++) {
            ct.ThrowIfCancellationRequested();
            NoLinks(path);
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true); }
            catch (IOException error) when (attempt < SharingRetries && (error.HResult & 0xffff) is 32 or 33) {
                await WaitForFile(attempt, ct);
            }
        }
    }

    private async Task LaunchInstaller(UpdateRelease release, CancellationToken ct, string[] arguments,
        Func<bool> gameRunning, Action<ProcessStartInfo> launch, string? trustedDigest = null)
    {
        if (gameRunning()) throw new GameRestartedException();
        using var held = TryLock("download.lock") ?? throw new IOException("下载仍在进行。");
        var path = PackagePath(release.Version);
        var checksum = HashPath(release.Version);
        NoLinks(path);NoLinks(checksum);
        if (Read().RejectedVersion == release.Version) throw new UpdateConflict();
        if (!File.Exists(checksum) || new FileInfo(checksum).Length != 64) throw new IOException("请重新下载并校验安装器。");
        var expected = await File.ReadAllTextAsync(checksum, ct);
        var sources = Sources(release);
        if (trustedDigest != null && !SameDigest(trustedDigest, expected) ||
            sources.Any(source => source.Installer.Digest is { } digest && !SameDigest(digest, expected)))
            throw new IOException("已下载的安装器与正式发布不一致。");
        await using var file = await OpenInstallerForVerification(path, ct);
        if (file.Length != sources[0].Installer.Bytes || !HashEquals(await SHA256.HashDataAsync(file, ct), expected))
            throw new IOException("已下载的安装器校验失败，请重新下载。");
        // The verified queued EXE is a WinExe. Its background entry point creates
        // no wizard on success. Keep the interactive launch for manual installs.
        var start = new ProcessStartInfo(path) {
            UseShellExecute = trustedDigest == null, CreateNoWindow = trustedDigest != null,
            WorkingDirectory = Path.GetDirectoryName(path)!
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        for (int attempt = 0; ; attempt++) {
            if (gameRunning()) throw new GameRestartedException();
            ct.ThrowIfCancellationRequested();
            try { launch(start); break; }
            catch (System.ComponentModel.Win32Exception e) when (attempt < SharingRetries && e.NativeErrorCode is 32 or 33) {
                // Process creation itself can fail with a transient sharing
                // violation. No process was created and the verified file is held.
                await WaitForFile(attempt, ct);
            }
        }
    }

    private static void Launch(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new IOException("无法启动已校验的安装器。");
        if (start.CreateNoWindow && process.WaitForExit(1000) && process.ExitCode != 0)
            throw new IOException("后台安装进程启动失败，请在安装器中重试。");
    }

    public void Dispose() { CancelDownload();http.Dispose(); }
}

internal sealed record UpdatePreference(bool Enabled);
internal sealed record QueuedUpdateRequest(string? Version);
