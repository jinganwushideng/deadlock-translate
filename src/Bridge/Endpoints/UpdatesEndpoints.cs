namespace DeadlockTranslate;

internal static class UpdatesEndpoints
{
    internal static void MapUpdatesEndpoints(this WebApplication app,
        BridgeSession session,
        ReleaseUpdates releaseUpdates,
        string dataDir)
    {
        async Task StopAfterManualUpdateHandoff()
        {
            await releaseUpdates.WaitForQueuedHandoff();
            if (releaseUpdates.QueuedInstallerLaunched) app.Lifetime.StopApplication();
        }
        app.MapGet("/api/updates", () => releaseUpdates.Status());
        IResult OpenUpdatePage(string url)
        {
            if (session.CanOpenDesktop() && ExitUpdatePrompt.OpenManualPage(url, unelevated: session.BackendElevated)) return Results.Ok(new { opened = true });
            return Results.Conflict(new { error = "无法打开普通权限的浏览器，请复制以下地址手动打开。" + url });
        }
        app.MapPost("/api/updates/open/github", () => OpenUpdatePage(releaseUpdates.GitHubDownloadPage));
        app.MapPost("/api/updates/open/cnb", () => OpenUpdatePage(releaseUpdates.CnbDownloadPage));
        app.MapPost("/api/updates/open/quark", () => OpenUpdatePage(releaseUpdates.QuarkDownloadUrl));
        app.MapPost("/api/updates/open/baidu", () => OpenUpdatePage(releaseUpdates.BaiduDownloadUrl));
        if (!BuildInfo.IsLite)
        {
            app.MapPost("/api/updates/open/legacy-quark", () => OpenUpdatePage(ReleaseUpdates.LegacyQuarkShare));
            app.MapPost("/api/updates/open/legacy-baidu", () => OpenUpdatePage(ReleaseUpdates.LegacyBaiduShare));
        }
        app.MapPost("/api/updates/check", (HttpContext ctx, CancellationToken cancellation) => MaintenanceEndpoints.MaintenanceResult(async () => await releaseUpdates.Check(false, ctx.RequestAborted)));
        app.MapPost("/api/updates/dismiss", () => MaintenanceEndpoints.MaintenanceResult(() =>
        {
            releaseUpdates.Dismiss();
            return Task.FromResult<object?>(releaseUpdates.Status());
        }));
        app.MapPost("/api/updates/automatic", (UpdatePreference value) => MaintenanceEndpoints.MaintenanceResult(() =>
        {
            releaseUpdates.SetAutomatic(value.Enabled);
            return Task.FromResult<object?>(releaseUpdates.Status());
        }));
        app.MapPost("/api/updates/exit-reminder", (UpdatePreference value) => MaintenanceEndpoints.MaintenanceResult(() =>
        {
            releaseUpdates.SetExitReminder(value.Enabled);
            return Task.FromResult<object?>(releaseUpdates.Status());
        }));
        app.MapPost("/api/updates/download", (CancellationToken ct) => MaintenanceEndpoints.MaintenanceResult(async () =>
        {
            await releaseUpdates.StartDownloadAfterCheck(ct);
            return releaseUpdates.Status();
        }));
        app.MapPost("/api/updates/queue", (QueuedUpdateRequest? request) => MaintenanceEndpoints.MaintenanceResult(() =>
        {
            if (!session.CanOpenDesktop()) throw new IOException("当前后台无法交互式更新，请在桌面环境中重试。");
            if (releaseUpdates.QueueUpdate(dataDir, app.Lifetime.ApplicationStopping,
                confirmedVersion: request?.Version ?? releaseUpdates.Status().Version)) _ = StopAfterManualUpdateHandoff();
            return Task.FromResult<object?>(releaseUpdates.Status());
        }));
        app.MapPost("/api/updates/cancel", () =>
        {
            releaseUpdates.CancelDownload();
            return Results.Ok(releaseUpdates.Status());
        });
        app.MapPost("/api/updates/install", (HttpContext ctx, CancellationToken cancellation) => MaintenanceEndpoints.MaintenanceResult(async () =>
        {
            if (session.NoShell || session.BackendElevated) throw new IOException("请退出游戏后从本机更新缓存手动打开已下载的安装器。");
            await releaseUpdates.StartInstaller(ctx.RequestAborted);
            return new { opened = true };
        }));
    }
}
