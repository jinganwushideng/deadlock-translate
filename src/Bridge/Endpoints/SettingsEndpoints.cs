namespace DeadlockTranslate;

internal static class SettingsEndpoints
{
    internal static void MapSettingsEndpoints(
        this WebApplication app,
        BridgeSession session,
        BridgeClientState client,
        ConfigStore config,
        JobEngine engine,
        Translators translators,
        DisplayPreviewService displayPreview,
        DiagnosticLog audit)
    {
        app.MapGet("/api/config", () => config.Public());
        // Report availability only. The settings page cannot provide an executable or command line.
        app.MapGet("/api/codex/status", () => new { available = LocalCodex.FindExecutable() != null });
        app.MapPost("/api/settings/paste-secret", (SecretPasteRequest request) =>
        {
            if (!SecretClipboard.ValidField(request.Field)) return Results.BadRequest(new { error = "只允许粘贴大模型或 Azure 密钥。", code = "clipboard-field" });
            try { return Results.Ok(new { value = SecretClipboard.ReadKey() }); }
            catch (SecretClipboardException ex) { return Results.Json(new { error = ex.Message, code = ex.Code }, statusCode: 409); }
        });
        app.MapGet("/api/languages", () => TranslationLanguages.Presets);
        app.MapPost("/api/display-preview", (DisplayPreviewOptions value) => !engine.Connected
            ? Results.Conflict(new { error = "游戏聊天尚未连接，无法显示游戏内测试。请启动游戏并确认翻译已连接后再试。" })
            : Volatile.Read(ref client.PreviewReady) == 0
            ? Results.Conflict(new { error = "游戏内 VPK 尚不支持显示测试，请成套覆盖本次完整包并重启游戏；只替换后台不会更新游戏脚本。" })
            : Results.Ok(displayPreview.Start(value)));
        app.MapDelete("/api/display-preview", () => Results.Ok(displayPreview.Stop()));
        app.MapPut("/api/config", (Settings value, HttpContext ctx) =>
        {
            var expected = ctx.Request.Headers.IfMatch.ToString().Trim('"');
            IResult Save()
            {
                try
                {
                    if (config.Save(BuildInfo.IsLite ? LiteProfile.Constrain(value) : value, expected.Length == 0 ? null : expected)) engine.ClearCache();
                    return Results.Json(config.Public());
                }
                catch (ConfigConflictException)
                {
                    return Results.Json(new { error = "另一个设置窗口已修改配置，请处理冲突后保存；当前输入已保留。", current = config.Public() }, statusCode: 409);
                }
            }
            if (!ctx.Request.Headers.TryGetValue(FirstSetupSession.Header, out var guided)) return Save();
            if (expected.Length == 0) return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
            return session.FirstSetup.WhileActive(guided.ToString(), Save);
        });
        app.MapPost("/api/provider-config/check", (ApiConfigurationInput input) => Results.Json(ApiConfigurationDiagnostics.Inspect(config, input)));
        app.MapPost("/api/provider-config/test", async (ApiConfigurationInput input, HttpContext ctx) => Results.Json(await translators.TestApiConfiguration(input, audit, ctx.RequestAborted)));
    }
}
