namespace DeadlockTranslate;

internal static class HotkeysEndpoints
{
    internal static void MapHotkeysEndpoints(this WebApplication app,
        NativeHotkey? hotkey)
    {
        app.MapPost("/api/hotkey/reinitialize", () =>
        {
            if (hotkey == null) return Results.Conflict(new { error = "快捷键监听未启用" });
            hotkey.Reinitialize();
            return Results.Ok(new { requested = true });
        });
        app.MapPost("/api/hotkey/test", () =>
        {
            if (hotkey == null) return Results.Conflict(new { error = "快捷键监听未启用" });
            hotkey.BeginTest();
            return Results.Ok(new { seconds = 15, count = hotkey.Status.TestDetected });
        });
        app.MapPost("/api/hotkey/recording", (RecordingRequest request) =>
        {
            if (hotkey == null) return Results.Conflict(new { error = "快捷键监听未启用，可使用按键选项设置组合。" });
            try { return Results.Ok(hotkey.BeginRecording(request.InGame)); } catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
        app.MapGet("/api/hotkey/recording/{id}", (string id) => hotkey?.Recording(id) is { } record ? Results.Ok(record) : Results.NotFound(new { error = "录制已结束或被另一窗口替换，请重新开始。" }));
        app.MapDelete("/api/hotkey/recording/{id}", (string id) =>
        {
            hotkey?.CancelRecording(id);
            return Results.Ok();
        });
    }
}
