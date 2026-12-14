using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeadlockTranslate.Setup;

internal sealed class FirstSetupConflictException() :
    IOException("另一个设置窗口已保存更改。请重新读取配置，核对后再保存。");

// Let the installed backend own validation, encrypted keys, versioned writes and live updates.
// This client never reads the credentials file or sends provider requests of its own.
internal sealed class FirstSetupClient : IFirstSetupClient
{
    private readonly HttpClient http;
    private readonly string sessionId;

    private FirstSetupClient(HttpClient http, string sessionId)
    {
        this.http = http;
        this.sessionId = sessionId;
    }

    internal static async Task<FirstSetupClient> ConnectAsync(string state, string id, CancellationToken cancellation)
    {
        string? runtime = null;
        await InstalledSettingsLauncher.OpenAsync(state, info =>
        {
            runtime = info.WorkingDirectory;
            FirstSetupDesktopLauncher.Start(info);
        }, id, cancellation);
        return await AttachAsync(state, runtime!, Package.SafePath(runtime!, "pairing.key"), id, 17866, cancellation);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string Scope(string path) => Digest(Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant());

    internal static async Task<FirstSetupClient> AttachAsync(string state, string runtime, string pairingPath, string id, int port, CancellationToken cancellation)
    {
        var certPath = Package.SafePath(state, "localhost-certificate.cer");
        Package.NoLinks(pairingPath);
        Package.NoLinks(certPath);
        if (!File.Exists(certPath) || new FileInfo(certPath).Length is 0 or > 65536 ||
            !File.Exists(pairingPath) || new FileInfo(pairingPath).Length > 256)
            throw new IOException("本机证书或配对文件不完整。请检查安装结果。");
        var pairing = (await File.ReadAllTextAsync(pairingPath, cancellation)).Trim();
        if (pairing.Length != 48 || !pairing.All(Uri.IsHexDigit))
            throw new IOException("配对文件无效，请检查安装结果。");
        var pin = SHA256.HashData(await File.ReadAllBytesAsync(certPath, cancellation));
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                cert != null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                DateTime.Now >= cert.NotBefore && DateTime.Now < cert.NotAfter &&
                CryptographicOperations.FixedTimeEquals(pin, cert.GetCertHash(HashAlgorithmName.SHA256))
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://localhost:{port}/"),
            Timeout = TimeSpan.FromSeconds(100),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        client.DefaultRequestHeaders.Add("X-DLT-Request", "1");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value ?? throw new IOException("无法确认当前用户。");
            var scope = new { owner = Digest(sid), data = Scope(state), runtime = Scope(runtime) };
            while (true)
            {
                try
                {
                    using var response = await client.PostAsJsonAsync($"control/{pairing}/first-setup", new { id, scope }, deadline.Token);
                    if (!response.IsSuccessStatusCode)
                        throw new IOException("后台与本次安装不匹配或引导已结束。请检查是否有旧后台运行。");
                    var reply = await response.Content.ReadFromJsonAsync<JsonObject>(deadline.Token);
                    if (reply?["active"]?.GetValue<bool>() != true || reply["buildId"]?.GetValue<string>() != BuildInfo.Id ||
                        reply["lite"]?.GetValue<bool>() != BuildInfo.IsLite)
                        throw new IOException("当前后台版本不匹配。请关闭旧后台后重试。");
                    client.DefaultRequestHeaders.Add("Origin",client.BaseAddress.GetLeftPart(UriPartial.Authority));
                    client.DefaultRequestHeaders.Add("X-DLT-First-Setup", id);
                    return new FirstSetupClient(client, id);
                }
                catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConnectionError)
                {
                    await Task.Delay(250, deadline.Token);
                }
            }
        }
        catch (Exception e)
        {
            client.Dispose();
            cancellation.ThrowIfCancellationRequested();
            if (e is IOException) throw;
            throw new IOException("连接本机翻译后台失败，请重试。也可以跳过，稍后在翻译设置中配置。");
        }
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string route, object? body, string? revision,
        CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(route == "test" ? 95 : 12));
        try
        {
            using var request = new HttpRequestMessage(method,"api/" + route);
            if (body != null) request.Content = JsonContent.Create(body);
            if (revision != null) request.Headers.IfMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue("\""+revision+"\""));
            using var response = await http.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Conflict) throw new FirstSetupConflictException();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Gone)
                throw new IOException("本次设置连接已经失效，请重新连接。");
            if (!response.IsSuccessStatusCode)
                throw new IOException(route switch
                {
                    "test" => "试译失败，请检查服务地址、模型、密钥和网络后重试。",
                    "config" when response.StatusCode == HttpStatusCode.BadRequest => "设置无效，请检查语言、快捷键冲突和服务地址。",
                    "config" when method == HttpMethod.Put => "保存未确认，请查看本机目录写入权限并重新读取配置。",
                    _ => "本机后台暂时无法处理请求，请重试。"
                });
            return await response.Content.ReadFromJsonAsync<JsonNode>(timeout.Token) ?? throw new IOException("后台返回了空结果。");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { throw new IOException("连接超时，请检查后台并重试。"); }
        catch (Exception e) when (e is HttpRequestException or JsonException or FormatException)
        {
            throw new IOException("未能取得后台结果，请重新读取配置。");
        }
    }

    public async Task<JsonObject> GetConfigAsync(CancellationToken cancellation) =>
        (await SendAsync(HttpMethod.Get, "config", null, null, cancellation)).AsObject();

    public async Task<JsonArray> GetLanguagesAsync(CancellationToken cancellation) =>
        (await SendAsync(HttpMethod.Get, "languages", null, null, cancellation)).AsArray();

    public async Task<JsonObject> SaveAsync(JsonObject settings, string revision, CancellationToken cancellation) =>
        (await SendAsync(HttpMethod.Put, "config", settings, revision, cancellation)).AsObject();

    public async Task<string> TestAsync(string provider, string text, string direction, string revision, CancellationToken cancellation) =>
        (await SendAsync(HttpMethod.Post, "test", new { provider, text, direction }, revision, cancellation))["translation"]?.GetValue<string>()
        ?? throw new IOException("试译未返回结果。");

    public async Task OpenTourAsync(CancellationToken cancellation)
    {
        var result = await SendAsync(HttpMethod.Post, $"first-setup/{sessionId}/completed", new { }, null, cancellation);
        if (result["opened"]?.GetValue<bool>() != true) throw new IOException("已保存设置，但未能打开浏览器教学。");
    }

    public void Dispose() => http.Dispose();
}
