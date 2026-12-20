using System.Diagnostics;

namespace DeadlockTranslate;

internal static class DiagnosticsEndpoints
{
    internal static void MapDiagnosticsEndpoints(
        this WebApplication app,
        BridgeSession session,
        BridgeClientState client,
        ChatServices chat,
        NativeHotkey? hotkey,
        LlmKeepAlive llmKeepAlive,
        GamePrivilegeDiagnostics gamePrivileges,
        CertificateDiagnostics certificateDiagnostics,
        bool adminCompatible,
        int port,
        int httpsPort,
        string dataDir,
        DiagnosticLog audit)
    {
        var (config, terms, engine, outgoing, translators) = chat;
        bool storeHasLlm() => config.Secret("llm").Length > 0;
        object Diagnostics(bool force = false)
        {
            var certificate = certificateDiagnostics.Inspect(force);
            var phase = certificate.State is "unavailable" or "expired" or "not-yet-valid"
                ? "https-unavailable"
                : certificate.State == "untrusted"
                ? "certificate-untrusted"
                : engine.Connected
                ? "connected"
                : client.Traffic.GetValueOrDefault("gamePost") > 0 ? "game-stale" : client.Traffic.GetValueOrDefault("bridgePage") > 0 ? "bridge-no-reply" : "waiting-for-game";
            return new
            {
                settingsBackgroundNativeAvailable = engine.Connected && Volatile.Read(ref client.BackgroundReady) == 1 && Volatile.Read(ref client.BuildId) == BuildInfo.Id,
                version = BuildInfo.Version,
                buildId = BuildInfo.Id,
                clientBuildId = Volatile.Read(ref client.BuildId),
                featureRevision = "optional-llm-keepalive-priority-warmup-installer-first-open-community",
                backendElevated = session.BackendElevated,
                adminCompatible,
                clientVersion = Volatile.Read(ref client.Version),
                port,
                httpsPort,
                certificate,
                phase,
                llmRequests = translators.Telemetry.Recent,
                providers = translators.Issues,
                configuredLlm = storeHasLlm(),
                gamePrivileges = gamePrivileges.Inspect(force),
                sending = outgoing.Diagnostics,
                receiving = engine.Scheduling,
                keepAlive = llmKeepAlive.Status,
                hotkeyAvailable = hotkey?.Available ?? false,
                bridgeTraffic = client.Traffic,
                metrics = Volatile.Read(ref client.GameEvidence)?.Metrics,
                hotkey = hotkey?.Status,
                buildText = Volatile.Read(ref client.BuildTextEvidence),
                logs = audit.Status
            };
        }
        void OpenExport(string path)
        {
            if (!session.NoShell) try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                }
                catch { }
        }
        app.MapGet("/api/status", () => new
        {
            engine = engine.Stats,
            bridgeTraffic = client.Traffic,
            terms = terms.Count,
            requests = translators.Stats,
            sending = outgoing.Stats,
            uptimeSeconds = (DateTime.UtcNow - Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds,
            gameEvidence = Volatile.Read(ref client.GameEvidence),
            diagnostics = Diagnostics()
        });
        app.MapGet("/api/diagnostics", () => Diagnostics(true));
        app.MapPost("/api/diagnostics/export", async () =>
        {
            try
            {
                var path = await DiagnosticExport.Create(dataDir, audit, Diagnostics(true), config.Current);
                OpenExport(path);
                return Results.Ok(new { file = path });
            }
            catch (Exception ex)
            {
                audit.Record("export", LogKind.ExportFailed, new(FailureType: ex.GetType().Name));
                return Results.Json(new { error = "诊断包导出失败，请检查日志目录写入权限。" }, statusCode: 500);
            }
        });
    }
}
