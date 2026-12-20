using System.Text.Json;

namespace DeadlockTranslate;

internal static class AccessEndpoints
{
    internal static void UseBridgeAccess(this WebApplication app,
        BridgeSession session,
        BridgeClientState client,
        DiagnosticLog audit)
    {
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'";
            if (ctx.Request.Host.Host != "localhost" && ctx.Request.Host.Host != "127.0.0.1" && ctx.Request.Host.Host != "[::1]")
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            var path = ctx.Request.Path.Value ?? "/";
            var trafficKind = path.StartsWith("/in-game/")
                ? "inGamePage"
                : path == "/app.js"
                ? "settingsScript"
                : path == "/" && ctx.Request.Query["inGame"] == "1"
                ? "inGameDocument"
                : path.StartsWith("/bridge/")
                ? "bridgePage"
                : path.StartsWith("/menu/") ? "menuPage" : path.StartsWith("/game/") ? "gamePost" : path.StartsWith("/control/") && path.EndsWith("/settings") ? "openSettings" : null;
            if (trafficKind != null) client.Traffic.AddOrUpdate(trafficKind, 1, (_, count) => count + 1);
            if (path.StartsWith("/build-text/", StringComparison.Ordinal))
                client.Traffic.AddOrUpdate(ctx.Request.Method == "POST" ? "buildTextPost" : "buildTextPage", 1, (_, count) => count + 1);
            if (path.StartsWith("/bridge/", StringComparison.Ordinal) || path.StartsWith("/menu/", StringComparison.Ordinal))
                ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'unsafe-inline'; connect-src 'self'";
            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                if (!session.HasSettingsSession(ctx))
                {
                    ctx.Response.StatusCode = 401;
                    return;
                }
                if (ctx.Request.Method != "GET" && (ctx.Request.Headers.Origin != session.Origin(ctx) || ctx.Request.Headers["X-DLT-Request"] != "1"))
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
                if (ctx.Request.Headers.TryGetValue(FirstSetupSession.Header, out var guided) && !session.FirstSetup.IsActive(guided.ToString()))
                {
                    ctx.Response.StatusCode = StatusCodes.Status410Gone;
                    return;
                }
            }
            try { await next(); }
            catch (ArgumentException ex)
            {
                audit.Record("backend", LogKind.RequestRejected, new(Reason: LogReason.InvalidData));
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
            catch (JsonException)
            {
                audit.Record("backend", LogKind.RequestRejected, new(Reason: LogReason.InvalidData));
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = "JSON 格式无效" });
            }
            catch (Exception ex)
            {
                audit.Record("backend", LogKind.RequestRejected, new(FailureType: ex.GetType().Name, HttpStatus: 500));
                ctx.Response.StatusCode = 500;
                await ctx.Response.WriteAsJsonAsync(new { error = "后台请求失败，请导出诊断日志" });
            }
        });
    }
}
