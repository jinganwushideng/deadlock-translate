using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace DeadlockTranslate;

internal static class GameLogExportWindow
{
    private const string Title = "同频 · 导出游戏日志";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    internal static async Task RunAsync(string stateDirectory, string[] args)
    {
        try
        {
            var cancelId = Option(args, "--game-log-cancel");
            using var cancelEvent = cancelId == null ? null : EventWaitHandle.OpenExisting(CancelEventName(cancelId));
            using var timeout = new CancellationTokenSource(Lifetime);
            var registration = cancelEvent == null ? null : ThreadPool.RegisterWaitForSingleObject(cancelEvent,
                (_, _) => timeout.Cancel(), null, Timeout.Infinite, executeOnlyOnce: true);
            try { await Show(stateDirectory, Option(args, "--game-dir"), timeout.Token); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
            finally { registration?.Unregister(null); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.ComponentModel.Win32Exception or WaitHandleCannotBeOpenedException)
        {
            Environment.ExitCode = 1;
            MessageBox(IntPtr.Zero, "无法打开游戏日志预览。请确认默认浏览器可用、同频数据目录可访问，然后重新打开此入口。", Title, 0x00000030);
        }
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0) return null;
        if (index + 1 >= args.Length || Array.IndexOf(args, name, index + 1) >= 0)
            throw new ArgumentException("游戏日志导出参数无效。");
        return args[index + 1];
    }

    private static string CancelEventName(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var value) || value.ToString("N") != id)
            throw new ArgumentException("游戏日志预览会话无效。");
        return "Local\\DLTGameLog-" + id;
    }

    internal static async Task Show(string stateDirectory, string? gameDirectory, CancellationToken stop,
        Action<string>? openBrowser = null, Action<string>? revealArchive = null)
    {
        var snapshot = await GameLogExport.Capture(stateDirectory, gameDirectory, DateTime.UtcNow, stop);
        var route = "/" + RandomToken();
        var confirmKey = RandomToken();
        var nonce = RandomToken();
        var consumed = 0;
        var seen = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var origin = "";
        var host = "";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestBodySize = 2048;
            options.Limits.MaxRequestLineSize = 1024;
            options.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
        });
        await using var app = builder.Build();
        app.Run(async context =>
        {
            var request = context.Request;
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Content-Security-Policy"] =
                $"default-src 'none'; style-src 'nonce-{nonce}'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
            response.ContentType = "text/html; charset=utf-8";
            if (stop.IsCancellationRequested || request.Host.Value != host || request.Path.Value != route || request.QueryString.HasValue)
            {
                response.StatusCode = 404;
                return;
            }

            if (HttpMethods.IsGet(request.Method) && Interlocked.CompareExchange(ref seen, 1, 0) == 0)
            {
                await response.WriteAsync(PreviewPage(snapshot, confirmKey, nonce), context.RequestAborted);
                return;
            }
            if (!HttpMethods.IsPost(request.Method) || Volatile.Read(ref seen) == 0 || request.Headers.Origin.ToString() != origin ||
                !string.Equals(request.ContentType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
                request.ContentLength is not (>= 1 and <= 2048))
            {
                response.StatusCode = 403;
                return;
            }

            IFormCollection form;
            try { form = await request.ReadFormAsync(context.RequestAborted); }
            catch (Exception e) when (e is InvalidDataException or IOException or BadHttpRequestException)
            { response.StatusCode = 400; return; }

            if (form["proof"].Count != 1 || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(form["proof"][0] ?? ""), Encoding.UTF8.GetBytes(confirmKey)) ||
                form["choice"].Count != 1 ||
                form["choice"][0] is not ("export" or "cancel") || Interlocked.Exchange(ref consumed, 1) != 0)
            {
                response.StatusCode = 403;
                return;
            }
            response.OnCompleted(() => { completed.TrySetResult(); return Task.CompletedTask; });
            if (form["choice"][0] == "cancel")
            {
                await response.WriteAsync(Page(nonce, "<h1>已取消导出</h1><p>没有生成文件。可以关闭此标签页。</p>"));
                return;
            }

            try
            {
                var path = snapshot.Export(form["gameText"].Count == 1 && form["gameText"][0] == "yes", form["dumps"].ToArray()!);
                var opening = true;
                try
                {
                    if (revealArchive != null) revealArchive(path);
                    else using (Process.Start(new ProcessStartInfo("explorer.exe")
                    {
                        UseShellExecute = true, ArgumentList = { "/select,", path }
                    })) { }
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { opening = false; }
                await response.WriteAsync(Page(nonce, "<h1>日志包已保存</h1><p>" +
                    (opening ? "已请求在资源管理器中定位 ZIP。文件保存在本机。" : "资源管理器未能打开。可使用以下路径定位 ZIP。") +
                    "</p><pre>" + Html(path) + "</pre><p>可以关闭此标签页。</p>"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                await response.WriteAsync(Page(nonce, "<h1>导出未完成</h1><p>" + (e is IOException &&
                    e.Message.StartsWith("选中的内存转储", StringComparison.Ordinal)
                        ? Html(e.Message)
                        : "无法保存日志包。请确认同频数据目录可写，或重新预览后重试。") + "</p><p>没有生成 ZIP。</p>"));
            }
        });

        await app.StartAsync(stop);
        try
        {
            origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            host = new Uri(origin).Authority;
            if (openBrowser != null) openBrowser(origin + route);
            else using (Process.Start(new ProcessStartInfo(origin + route) { UseShellExecute = true })) { }
            await completed.Task.WaitAsync(stop);
        }
        finally
        {
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await app.StopAsync(shutdown.Token);
        }
    }

    private static string PreviewPage(GameLogExport snapshot, string key, string nonce)
    {
        var html = new StringBuilder();
        html.Append("""
            <h1>导出游戏日志</h1>
            <p class="lede">下面是这次将保存到本机 ZIP 的内容。预览有效期为 5 分钟。取消或直接关闭页面不会生成文件。</p>
            <form method="post">
            """);
        html.Append("<input type=\"hidden\" name=\"proof\" value=\"").Append(Html(key)).Append("\">");
        html.Append("""
            <section><h2>同频诊断</h2>
            <p>包含已脱敏结构化日志、版本和运行状态。聊天、译文、账号、Steam 启动参数和密钥不在这部分内。</p>
            <details><summary>查看同频诊断文件</summary><ul><li>导出说明.txt</li>
            """);
        foreach (var name in snapshot.DiagnosticNames) html.Append("<li>").Append(Html(name)).Append("</li>");
        html.Append("</ul></details></section><section><h2>Deadlock 报错片段</h2><p>").Append(Html(snapshot.GameNote)).Append("</p>");
        if (snapshot.Excerpts.Count > 0 || snapshot.Supplemental.Count > 0)
        {
            html.Append("<label><input type=\"checkbox\" name=\"gameText\" value=\"yes\" checked> 随包加入以下脱敏片段</label>");
            foreach (var entry in snapshot.Excerpts)
                html.Append("<details open><summary>").Append(Html(entry.SourceName)).Append(" · ").Append(entry.Count)
                    .Append(" 条 · ").Append(Html(Date(entry.LastWriteUtc))).Append("</summary><p class=\"archive\">ZIP 内文件：")
                    .Append(Html(entry.ArchiveName)).Append("</p><pre>").Append(Html(entry.Text)).Append("</pre></details>");
            foreach (var entry in snapshot.Supplemental)
                html.Append("<details><summary>").Append(Html(entry.Key))
                    .Append("</summary><pre>").Append(Html(entry.Value)).Append("</pre></details>");
        }
        html.Append("</section>");
        if (snapshot.Dumps.Count > 0 || snapshot.DumpNote.Length > 0)
        {
            html.Append("<section><h2>原始内存转储</h2>");
            if (snapshot.DumpNote.Length > 0) html.Append("<p>").Append(Html(snapshot.DumpNote)).Append("</p>");
            if (snapshot.Dumps.Count > 0)
            {
                html.Append("""
                    <p class="warning">原始转储未经脱敏，可能含账号、聊天、凭据及其他内存数据。默认不导出。确需提供时，逐个勾选并确认，只分享给你信任的人。</p>
                    """);
                foreach (var entry in snapshot.Dumps)
                    html.Append("<label><input type=\"checkbox\" name=\"dumps\" value=\"").Append(Html(entry.ArchiveName)).Append("\"> ")
                        .Append(Html(entry.ArchiveName)).Append(" · ").Append(entry.Bytes.ToString("N0",CultureInfo.InvariantCulture))
                        .Append(" 字节 · ").Append(Html(Date(entry.LastWriteUtc))).Append("</label>");
            }
            html.Append("</section>");
        }
        html.Append("""
            <footer><button type="submit" name="choice" value="cancel">取消</button><button class="primary" type="submit" name="choice" value="export">确认导出 ZIP</button></footer>
            </form>
            """);
        return Page(nonce, html.ToString());
    }

    private static string Page(string nonce, string body) => $$"""
        <!doctype html>
        <html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{Title}}</title>
        <style nonce="{{nonce}}">
        :root{font:16px/1.6 "Microsoft YaHei UI",system-ui,sans-serif;color-scheme:dark;color:#f1e7d2;background:#181815}
        *{box-sizing:border-box}body{margin:0}main{max-width:54rem;padding:2rem 1.25rem;margin:0 auto}h1{margin:0;font-size:1.85rem}
        h2{font-size:1.12rem;margin:0 0 .45rem;color:#f4dfb4}p{margin:.45rem 0 .75rem}.lede,.archive{color:#cebea1}
        section{background:#23221d;border:1px solid #584a35;margin:1rem 0;padding:1rem 1.25rem;border-radius:.55rem}
        .warning{border-left:3px solid #d8a75a;padding-left:.8rem;color:#f7d9a9}
        label{display:block;margin:.65rem 0;overflow-wrap:anywhere}input{accent-color:#d6ac6b}summary{cursor:pointer;color:#f1d39f}
        details{margin:.75rem 0}pre{max-height:19rem;overflow:auto;white-space:pre-wrap;overflow-wrap:anywhere;padding:.8rem;background:#181815;border-radius:.3rem}
        footer{display:flex;gap:.75rem;justify-content:flex-end;flex-wrap:wrap;margin-top:1.2rem}
        button{font:inherit;color:inherit;background:#343029;border:1px solid #786447;padding:.5rem 1rem;border-radius:.35rem;cursor:pointer}
        button:focus-visible,summary:focus-visible,input:focus-visible{outline:2px solid #fae4b7;outline-offset:3px}
        button.primary{background:#d6ac6b;color:#1d150c;border-color:#d6ac6b;font-weight:bold}
        </style><main>{{body}}</main></html>
        """;

    private static string Date(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static string Html(string text) => WebUtility.HtmlEncode(text);
    private static string RandomToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);
}
