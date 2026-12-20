namespace DeadlockTranslate;

internal static class HostEndpoints
{
    internal static void MapHostEndpoints(
        this WebApplication app,
        BridgeSession session,
        bool adminCompatible,
        GamePrivilegeDiagnostics gamePrivileges,
        bool canFollowGamePermission,
        Func<GameProcessIdentity, bool, bool> queueGameElevation)
    {
        app.MapGet("/api/launch-options", () =>
        {
            var command = StartupCompatibility.LaunchOption(Environment.ProcessPath!);
            return new { command, normal = command, admin = command, backendElevated = session.BackendElevated, adminCompatible };
        });
        app.MapPost("/api/admin-restart", () =>
        {
            if (session.NoShell) return Results.Conflict(new { error = "无交互模式不会请求管理员权限。" });
            if (session.BackendElevated) return Results.Conflict(new { error = "后台已经具有管理员权限，无需再次重启。" });
            if (!canFollowGamePermission || gamePrivileges.Inspect(true).Process is not { } game)
                return Results.Conflict(new { error = "只有确认当前 Windows 用户的 Deadlock 正以管理员权限运行时，才能按游戏权限重启后台。" });
            if (!queueGameElevation(game, true)) return Results.Conflict(new { error = "正在等待权限确认，请勿重复点击。" });
            return Results.Ok(new { requested = true });
        });
        app.MapPost("/api/stop", (IHostApplicationLifetime life) =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                life.StopApplication();
            });
            return Results.Ok();
        });
    }
}
