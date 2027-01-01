using System.Diagnostics;

namespace DeadlockTranslate;

internal static class TranslationEndpoints
{
    internal static void MapTranslationEndpoints(
        this WebApplication app,
        BridgeSession session,
        ConfigStore config,
        JobEngine engine,
        OutgoingService outgoing,
        Translators translators,
        NativeHotkey? hotkey,
        LlmKeepAlive llmKeepAlive,
        DiagnosticLog audit)
    {
        app.MapPost("/api/outgoing/language/reset", () => Results.Ok(hotkey?.Languages.Reset()));
        app.MapPost("/api/outgoing/retry", (OutgoingPartAck part) =>
        {
            if (!engine.Connected) return Results.Conflict(new { error = "游戏聊天尚未连接" });
            if (part.Part == -1 && hotkey?.Dictation?.CanSend != true) return Results.Conflict(new { error = "请在游戏对局中打开设置后重试。" });
            try
            {
                return Results.Ok(new { id = part.Part == -1 ? outgoing.RetryVoice(part.Id) : outgoing.RetryUnobserved(part.Id, part.Part) });
            }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
        app.MapGet("/api/outgoing", () => new { language = hotkey?.Languages.Current, hotkeyAvailable = hotkey?.Available ?? false, hotkey = hotkey?.Status, items = outgoing.Recent, stats = outgoing.Stats });
        app.MapGet("/api/deepseek/usage", () => Results.Ok(translators.Spend.Status()));
        app.MapPost("/api/deepseek/balance", async () =>
        {
            await translators.Spend.RefreshAsync(true);
            return Results.Ok(translators.Spend.Status());
        });
        app.MapGet("/api/llm/keep-alive", () => llmKeepAlive.Status);
        app.MapPost("/api/llm/keep-alive", async (HttpContext ctx) => Results.Ok(await llmKeepAlive.WarmOnce(ctx.RequestAborted)));
        app.MapPost("/api/test", async (TestRequest req, HttpContext ctx) =>
        {
            if (req.Text.Length is < 1 or > 1024 || (req.Provider != "fast" && req.Provider != "quality") || req.Direction is not ("incoming" or "outgoing"))
                return Results.BadRequest(new { error = "测试输入无效" });
            if (config.ApiOnly && req.Provider=="fast")
                return Results.Conflict(new { error=ConfigStore.DisabledTranslator });
            var (c, revision) = config.Snapshot();
            if (req.ExpectedChatProvider != null && (req.Provider != "fast" || c.ChatProvider != req.ExpectedChatProvider || config.ApiOnly))
                return Results.Conflict(new { error = "免费聊天服务已变更，请确认保存后重新试译。" });
            if (ctx.Request.Headers.TryGetValue(FirstSetupSession.Header, out var guided))
            {
                if (!session.FirstSetup.IsActive(guided.ToString())) return FirstSetupSession.Gone();
                var expected = ctx.Request.Headers.IfMatch.ToString().Trim('"');
                if (expected.Length == 0) return Results.Json(new { error = "请先保存翻译配置，再进行试译。" }, statusCode: StatusCodes.Status428PreconditionRequired);
                if (expected != revision) return Results.Conflict(new { error = "另一窗口已修改设置，请检查配置后再试译。" });
            }
            var timer = Stopwatch.StartNew();
            using var expense = translators.Spend.Begin("probe");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(req.Provider == "quality" ? c.LlmTimeoutSeconds : c.FastTimeoutSeconds));
            try
            {
                var result = req.Direction == "outgoing"
                    ? await translators.TranslateOutgoing(req.Text, c with { OutgoingMode = req.Provider }, req.Provider == "fast", timeout.Token)
                    : req.Provider == "quality" ? await translators.Quality(req.Text, [], c, timeout.Token) : await translators.Fast(req.Text, c, timeout.Token);
                if (req.Provider == "quality") expense.CompletedWithoutCharge();
                expense.Dispose();
                return Results.Ok(new
                {
                    translation = result,
                    elapsedMs = timer.ElapsedMilliseconds,
                    expense = c.DeepSeekCostPopup && DeepSeekUsage.IsOfficial(c.LlmBaseUrl) ? expense.Receipt : null
                });
            }
            catch (OperationCanceledException)
            {
                audit.Record("translation", LogKind.TranslationFailed, new(Reason: LogReason.Timeout, Provider: req.Provider == "quality" ? "quality" : c.ChatProvider, Stage: "provider-test", FailureType: "OperationCanceledException", ElapsedMs: timer.ElapsedMilliseconds));
                return Results.Json(new { error = "请求超时", elapsedMs = timer.ElapsedMilliseconds }, statusCode: 504);
            }
            catch (Exception ex)
            {
                var failure = ex as ProviderRequestException;
                var h = ex as HttpRequestException;
                var reason = failure?.Reason ?? (h?.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                    ? LogReason.RateLimit
                    : h?.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ? LogReason.Unauthorized : h != null ? LogReason.Network : LogReason.Other);
                audit.Record("translation", LogKind.TranslationFailed, new(
                    Reason: reason,
                    Provider: req.Provider == "quality" ? "quality" : c.ChatProvider,
                    Stage: failure?.Stage ?? "provider-test",
                    HttpStatus: (int?)h?.StatusCode,
                    FailureType: ex.GetType().Name,
                    ElapsedMs: timer.ElapsedMilliseconds));
                return Results.Json(new
                {
                    error = failure?.Message ?? (ex is InvalidOperationException || (ex is InvalidDataException && ex.Message.StartsWith("大模型翻译"))
                        ? ex.Message
                        : h?.StatusCode != null ? "翻译服务 HTTP " + (int)h.StatusCode : "网络或服务返回异常，请检查服务配置"),
                    provider = req.Provider == "quality" ? "quality" : c.ChatProvider,
                    stage = failure?.Stage ?? "provider-test",
                    httpStatus = (int?)h?.StatusCode,
                    failureType = ex.GetType().Name,
                    elapsedMs = timer.ElapsedMilliseconds
                }, statusCode: 502);
            }
        });
    }
}
