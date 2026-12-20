namespace DeadlockTranslate;

internal static class VoiceEndpoints
{
    internal static void MapVoiceEndpoints(this WebApplication app,
        VoiceService? voice)
    {
        if (voice is not null)
        {
            app.MapGet("/api/voice", (bool? checkCuda) => voice.Status(checkCuda == true));
            app.MapGet("/api/voice/microphones", async (HttpContext context) =>
            {
                try { return Results.Ok(await voice.Microphones(context.RequestAborted)); }
                catch (Exception)
                {
                    return Results.Json(new { error = "无法读取麦克风列表，请检查 Windows 音频设备。" }, statusCode: 503);
                }
            });
            app.MapPut("/api/voice", (VoiceOptions options) =>
            {
                voice.Save(options);
                return Results.Ok(voice.Status());
            });
            app.MapPatch("/api/voice", (VoiceOptionsUpdate update) => Results.Ok(voice.Update(update)));
            app.MapPost("/api/voice/download", (VoiceModelRequest request) =>
            {
                voice.Models.Start(request.Model, request.Mirror);
                return Results.Accepted();
            });
            app.MapPost("/api/voice/cancel-download", () =>
            {
                voice.Models.Cancel();
                return Results.Ok();
            });
            app.MapPost("/api/voice/cuda/download", () =>
            {
                voice.Cuda.Start();
                return Results.Accepted();
            });
            app.MapPost("/api/voice/cuda/cancel", () =>
            {
                voice.Cuda.Cancel();
                return Results.NoContent();
            });
        }
    }
}
