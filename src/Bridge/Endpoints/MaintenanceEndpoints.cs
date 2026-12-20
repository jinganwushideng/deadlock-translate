namespace DeadlockTranslate;

internal static class MaintenanceEndpoints
{
    internal static void MapMaintenanceEndpoints(this WebApplication app,
        BridgeSession session,
        MaintenanceInspection maintenance,
        BackupMaintenance backupMaintenance)
    {
        app.MapPost("/api/maintenance/health", (HttpContext ctx, CancellationToken cancellation) => MaintenanceResult(async () => await maintenance.Inspect(ctx.RequestAborted)));
        app.MapPost("/api/maintenance/steam/accounts", (CancellationToken ct) => MaintenanceResult(async () => await maintenance.SteamAccounts(ct)));
        app.MapPost("/api/maintenance/steam/preview", (SteamAccountSelection selection, CancellationToken ct) => MaintenanceResult(async () =>
        {
            var result = await maintenance.SteamPreview(MaintenanceInspection.ValidateSteamSelection(selection.AccountIds), ct);
            return new { accounts = result.GetProperty("accounts"), blocked = result.GetProperty("blocked") };
        }));
        app.MapPost("/api/maintenance/steam/open", (SteamAccountSelection selection, CancellationToken ct) => MaintenanceResult(async () =>
        {
            var ids = MaintenanceInspection.ValidateSteamSelection(selection.AccountIds);
            if (session.NoShell || session.BackendElevated) throw new IOException("请从资源管理器打开安装器，在安装位置页勾选要配置的账号。");
            await maintenance.OpenInstaller(ct, ids);
            return new { opened = true };
        }));
        app.MapPost("/api/maintenance/open", (HttpContext ctx, CancellationToken cancellation) => MaintenanceResult(async () =>
        {
            if (session.NoShell || session.BackendElevated) throw new IOException("请从资源管理器打开已验证的安装器，再选择一键体检。");
            await maintenance.OpenInstaller(ctx.RequestAborted);
            return new { opened = true };
        }));
        app.MapGet("/api/backups", async (bool? includeLegacy, HttpContext ctx) =>
        {
            try
            {
                return Results.Json(await backupMaintenance.Run(false, includeLegacy ?? false, null, ctx.RequestAborted));
            }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
        app.MapPost("/api/backups/cleanup", async (BackupCleanupRequest request, HttpContext ctx) =>
        {
            // Once confirmed, finish maintenance even if the settings page is closed midway.
            try
            {
                return Results.Json(await backupMaintenance.Run(true, request.IncludeLegacy, request.PlanToken, app.Lifetime.ApplicationStopping));
            }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
    }

    internal static async Task<IResult> MaintenanceResult(Func<Task<object?>> work)
    {
        try { return Results.Ok(await work()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Results.Conflict(new { error = e.Message });
        }
    }
}
