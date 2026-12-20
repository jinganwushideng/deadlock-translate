using System.Diagnostics;

namespace DeadlockTranslate;

internal static class PagesEndpoints
{
    internal static void MapPagesEndpoints(this WebApplication app,
        BridgeSession session,
        string staticRoot,
        NativeSettingsEditor nativeEditor)
    {
        app.MapGet("/settings/{token}", (string token, HttpContext ctx) =>
        {
            if (!session.ValidSettingsToken(token)) return Results.NotFound();
            session.SetSessionCookie(ctx);
            return Results.Redirect("/");
        });
        app.MapGet("/settings/{token}/first-setup/{id}", (string token, string id, HttpContext ctx) =>
        {
            if (!session.ValidSettingsToken(token)) return Results.NotFound();
            if (!session.FirstSetup.TakeTour(id)) return FirstSetupSession.Gone();
            session.SetSessionCookie(ctx);
            return Results.Redirect("/#first-setup");
        });
        app.MapGet("/first-setup.js", () => Results.File(Path.Combine(staticRoot, "first-setup.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/first-setup.css", () => Results.File(Path.Combine(staticRoot, "first-setup.css"), "text/css; charset=utf-8"));
        app.MapGet("/api/first-setup/{id}", (string id) => session.FirstSetup.IsActive(id) ? Results.Ok(new { active = true, lite = BuildInfo.IsLite }) : FirstSetupSession.Gone());
        app.MapPost("/api/first-setup/{id}/completed", (string id, HttpContext ctx) =>
        {
            if (ctx.Request.Headers[FirstSetupSession.Header] != id || !session.FirstSetup.Signal(id, completed: true)) return FirstSetupSession.Gone();
            return Results.Ok(new { ok = true, opened = session.OpenFirstSetup(id) });
        });
        app.MapPost("/api/first-setup/{id}/skipped", (string id) => session.FirstSetup.Signal(id, completed: false) ? Results.Ok(new { ok = true }) : FirstSetupSession.Gone());
        app.MapGet("/in-game/{key}", (string key, HttpContext ctx) =>
        {
            if (!session.ValidKey(key)) return Results.NotFound();
            session.SetSessionCookie(ctx);
            return Results.File(Path.Combine(staticRoot, "index.html"), "text/html; charset=utf-8");
        });
        app.MapGet("/", (HttpContext ctx) => session.HasSettingsSession(ctx)
            ? Results.File(Path.Combine(staticRoot, "index.html"), "text/html; charset=utf-8")
            : Results.Content("请通过游戏内“翻译设置”按钮或 Settings.cmd 打开此页面。", "text/plain; charset=utf-8"));
        app.MapGet("/app.js", () => Results.File(Path.Combine(staticRoot, "app.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/voice-settings.js", () => Results.File(Path.Combine(staticRoot, "voice-settings.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/voice-benchmark.json", () => Results.File(Path.Combine(staticRoot, "voice-benchmark.json"), "application/json; charset=utf-8"));
        app.MapGet("/style.css", () => Results.File(Path.Combine(staticRoot, "style.css"), "text/css; charset=utf-8"));
        app.MapGet("/settings-navigation.js", () => Results.File(Path.Combine(staticRoot, "settings-navigation.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/settings-background.css", () => Results.File(Path.Combine(staticRoot, "settings-background.css"), "text/css; charset=utf-8"));
        app.MapGet("/settings-background.js", () => Results.File(Path.Combine(staticRoot, "settings-background.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/settings-background-v3-flat.png", () => Results.File(Path.Combine(staticRoot, "settings-background-v3-flat.png"), "image/png"));
        app.MapPost("/api/native-editor", (NativeEditorDraft request) =>
        {
            try { return Results.Ok(nativeEditor.Create(request)); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
        app.MapGet("/api/native-editor/{id}", (string id, string owner) => nativeEditor.Read(id, owner) is { } value ? Results.Ok(value) : Results.NotFound(new { error = "原生编辑已过期，请重新点击输入框。" }));
        app.MapDelete("/api/native-editor/{id}", (string id, string owner) =>
        {
            nativeEditor.Cancel(id, owner);
            return Results.Ok();
        });
        app.MapGet("/community-qq.png", () => Results.File(Path.Combine(staticRoot, "community-qq.png"), "image/png"));
        IResult OpenCommunityLink(string url, string linkName, bool showAddress = false)
        {
            var address = showAddress ? $" {url}" : "";
            if (session.NoShell) return Results.Conflict(new { error = $"本次后台禁止打开外部窗口，请复制{linkName}后手动打开。{address}" });
            try
            {
                // Fixed destination, user-initiated, with the existing session and Origin checks.
                // Do not navigate the game's embedded settings panel to an external website.
                using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return Results.Ok(new { opened = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return Results.Json(new { error = $"无法打开系统默认浏览器，请复制{linkName}后手动打开。{address}" }, statusCode: 502);
            }
        }
        app.MapPost("/api/community/bilibili", () => OpenCommunityLink("https://space.bilibili.com/332089385", "主页链接"));
        app.MapPost("/api/community/github", () => OpenCommunityLink(CommunityLinks.GitHubProject, "项目地址"));
        app.MapPost("/api/providers/deepseek/key", () => OpenCommunityLink("https://platform.deepseek.com/usage", "DeepSeek 密钥平台链接", true));
    }
}
