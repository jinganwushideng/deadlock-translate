using DeadlockTranslate;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

var initialArgs = args;
var steamMarker = Array.IndexOf(initialArgs, "--steam-game");
var loggingArgs = steamMarker >= 0 ? initialArgs[..steamMarker] : initialArgs;
var dirIndex = Array.IndexOf(loggingArgs, "--data-dir");
var dataDir = dirIndex >= 0 && dirIndex + 1 < loggingArgs.Length
    ? loggingArgs[dirIndex + 1]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeadlockTranslate");
if (steamMarker < 0 && loggingArgs.Contains("--game-log-export"))
{
    await GameLogExportWindow.RunAsync(dataDir, loggingArgs);
    return;
}
var adminRequested = loggingArgs.Contains("--admin-compatible");
var ownerIndex = Array.IndexOf(loggingArgs, "--elevation-owner");
var noShell = loggingArgs.Contains("--no-shell");
var settingsRequested = loggingArgs.Contains("--settings");
string? firstSetupId = null;
var guidedOption = Array.IndexOf(loggingArgs, "--first-setup");
if (guidedOption >= 0 && steamMarker < 0 && !loggingArgs.Contains("--launch") && !loggingArgs.Contains("--follow-game"))
{
    if (!settingsRequested || guidedOption + 1 >= loggingArgs.Length ||
        Array.IndexOf(loggingArgs, "--first-setup", guidedOption + 1) >= 0 ||
        !FirstSetupSession.HasPendingInstaller(loggingArgs[guidedOption + 1]))
        return;
    firstSetupId = loggingArgs[guidedOption + 1];
}
var backendElevated = StartupCompatibility.Elevated();
var adminCompatible = ownerIndex >= 0 || StartupCompatibility.UseLegacyExplicitMode(adminRequested, steamMarker >= 0, loggingArgs.Contains("--launch"));
string owner;
try
{
    owner = StartupCompatibility.Owner();
    if (ownerIndex >= 0 && ownerIndex + 1 >= loggingArgs.Length) throw new StartupFault("identity", "管理员兼容启动参数不完整。");
    StartupCompatibility.ValidateOwner(ownerIndex >= 0 ? loggingArgs[ownerIndex + 1] : null, owner);
    if (ownerIndex >= 0)
    {
        if (!backendElevated) throw new StartupFault("elevation-loop", "后台未获得 Windows 授权，已停止重试。");
        StartupCompatibility.RestoreSteamEnvironment(loggingArgs);
    }
    if (StartupCompatibility.RequiresElevation(adminCompatible, backendElevated))
    {
        StartupCompatibility.RequestElevation(initialArgs, dataDir, owner, noShell);
        return;
    }
}
catch (Exception ex)
{
    // Never write into the original user's directory when UAC switched identities.
    if (ex is not StartupFault { Code: "different-user" })
    {
        await using var startupLog = new DiagnosticLog(dataDir);
        startupLog.Record("backend", LogKind.StartupFailed, new(Reason: StartupCompatibility.Reason(ex), Stage: "elevation", FailureType: ex.GetType().Name, Win32Error: ex is System.ComponentModel.Win32Exception w ? w.NativeErrorCode : null));
        await startupLog.FlushAsync();
    }
    StartupCompatibility.Notify(ex, noShell);
    Environment.ExitCode = 1;
    return;
}
await using var audit = new DiagnosticLog(dataDir);
audit.Record("backend", LogKind.Started, new(Version: BuildInfo.Version, BuildId: BuildInfo.Id, Stage: steamMarker >= 0 ? "steam" : loggingArgs.Contains("--settings") ? "settings" : "standalone"));
try
{
    if (loggingArgs.Contains("--export-diagnostics"))
    {
        var path = await DiagnosticExport.Create(dataDir, audit, new { phase = "offline-export" }, null);
        if (!loggingArgs.Contains("--no-shell"))
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            }
            catch { }
        return;
    }
    var launch = SteamGameLaunch.Split(args);
    args = launch.Backend;
    var steamGame = launch.Game;
    var port = 17865;
    string Arg(string name, string fallback)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }

    port = int.Parse(Arg("--port", "17865"));
    var httpsPort = int.Parse(Arg("--https-port", (port + 1).ToString()));
    if (port is < 1 or > 65535 || httpsPort is < 1 or > 65535 || port == httpsPort)
        throw new ArgumentException("Invalid local HTTP/HTTPS ports");
    var followGame = args.Contains("--launch") || args.Contains("--follow-game") || steamGame != null;
    var gameExecutable = Arg("--game-exe", "");
    if (followGame && gameExecutable.Length == 0) gameExecutable = GameProcess.ResolveGame(dataDir);
    if (args.Contains("--prepare-https") || args.Contains("--renew-https"))
    {
        using var prepared = LocalHttps.Load(dataDir, args.Contains("--renew-https"));
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            thumbprint = prepared.Thumbprint,
            expires = prepared.NotAfter.ToUniversalTime(),
            publicCertificate = Path.Combine(dataDir, "localhost-certificate.cer")
        }));
        return;
    }
    var pairingPath = Arg("--pairing-file", Path.Combine(AppContext.BaseDirectory, "pairing.key"));
    if (!File.Exists(pairingPath)) throw new StartupFault("pairing-missing", "缺少 pairing.key，不能生成与游戏 VPK 不匹配的新密钥。请成套覆盖更新或重新安装完整包，保留个人配置与证书。");
    var pairing = File.ReadAllText(pairingPath).Trim();
    if (pairing.Length != 48 || !pairing.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid pairing key");
    var instanceScope = new InstanceScope(owner, StartupCompatibility.Scope(dataDir), StartupCompatibility.Scope(AppContext.BaseDirectory));
    var installedGame = SafeGamePath();
    var followElevatedGame = Array.IndexOf(args, "--follow-elevated-game");
    if (followElevatedGame >= 0)
    {
        // Recheck the exact process after Windows consent, before replacing the existing listener.
        if (!backendElevated || installedGame.Length == 0 || followElevatedGame + 2 >= args.Length ||
            !int.TryParse(args[followElevatedGame + 1], out var expectedPid) ||
            !long.TryParse(args[followElevatedGame + 2], out var expectedStart) ||
            new GamePrivilegeDiagnostics(expectedExecutable: installedGame).Inspect().Process != new GameProcessIdentity(expectedPid, expectedStart))
            return;
    }
    var existingGame = false;
    bool? requiredElevation = steamGame != null || adminCompatible ? backendElevated : null;
    if (steamGame == null && (followGame || args.Contains("--settings")))
    {
        if (installedGame.Length > 0 && (gameExecutable.Length == 0 || string.Equals(gameExecutable, installedGame, StringComparison.OrdinalIgnoreCase)))
        {
            var privilege = new GamePrivilegeDiagnostics(expectedExecutable: installedGame).Inspect();
            existingGame = privilege.Detected == true;
            var gameElevation = StartupCompatibility.MatchRunningGame(privilege, backendElevated);
            // The ordinary listener owns the prompt, including when another Settings.cmd opens.
            if (gameElevation == backendElevated) requiredElevation = gameElevation;
            if (existingGame)
            {
                followGame = true;
                gameExecutable = installedGame;
            }
        }
    }
    using var localControl = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 16 * 1024 };
    var controlOrigin = $"http://localhost:{port}";
    if (steamGame != null)
    {
        steamGame.Validate(gameExecutable);
        var verified = StartupCompatibility.CheckSteamContext(adminCompatible);
        if (!verified)
            audit.Record("backend", LogKind.PrivilegeMismatch, new(Reason: adminCompatible ? LogReason.SteamAdminCompatibility : LogReason.SteamContextUnknown, Stage: "steam"));
    }
    async Task ReuseInstance()
    {
        if (followGame)
        {
            using var follow = await localControl.PostAsync(controlOrigin + "/control/" + pairing + "/follow-game", null);
            follow.EnsureSuccessStatusCode();
        }
        if (firstSetupId is { } id)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, controlOrigin + "/control/" + pairing + "/first-setup")
            {
                Content = JsonContent.Create(new FirstSetupControlRequest(id, instanceScope))
            };
            request.Headers.Add("X-DLT-Request", "1");
            using var response = await localControl.SendAsync(request);
            if (response.StatusCode is HttpStatusCode.Gone or HttpStatusCode.Conflict) return;
            if (!response.IsSuccessStatusCode) throw new StartupFault("first-setup-unavailable", "当前后台无法打开首次设置。请返回安装器，或稍后通过翻译设置配置。");
        }
        else if (settingsRequested && !noShell)
        {
            using var settings = await localControl.PostAsync(controlOrigin + "/control/" + pairing + "/settings", null);
            settings.EnsureSuccessStatusCode();
        }
        LaunchRequestedGame();
    }
    var existingInstance = await InstanceCoordinator.Prepare(localControl, controlOrigin, pairing, instanceScope, requiredElevation, backendElevated);
    if (existingInstance != null)
    {
        await ReuseInstance();
        return;
    }
    var profileDir = BuildInfo.IsLite ? LiteProfile.Open(dataDir) : dataDir;
    ConfigStore config;
    try { config = new ConfigStore(profileDir); }
    catch(ArgumentException ex) {
        var message=ex.Message.StartsWith("无效发送键",StringComparison.Ordinal)
            ? "发送快捷键无效，请在 settings.json 中将 outgoingHotkey 改为 Enter 或 LAlt+Space。"
            : "同频 settings.json 中有无效选项。请先备份设置，检查翻译模式、快捷键和服务配置。";
        throw new StartupFault("local-settings",message+" Steam 启动项无需更改。");
    }
    catch(JsonException){throw new StartupFault("local-settings","同频设置文件格式有误。请检查 settings.json 和本机配置备份，保留个人密钥。");}
    ChatWarmup.Start(config);
    config.Changed += () => ChatWarmup.Start(config);
    var session = new BridgeSession(port, pairing, noShell, backendElevated, audit);
    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
    System.Security.Cryptography.X509Certificates.X509Certificate2? loadedCertificate = null;
    string? certificateError = null;
    try { loadedCertificate = LocalHttps.Load(dataDir); } catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { certificateError = "本机证书无法读取。浏览器设置仍可用，请退出后台后修复或续期证书。"; }
    using var localCertificate = loadedCertificate;
    var certificateDiagnostics = new CertificateDiagnostics(localCertificate, certificateError);
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenLocalhost(port);
        if (certificateDiagnostics.CanServe) options.ListenLocalhost(httpsPort, listen => listen.UseHttps(localCertificate!));
    });
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
        options.Limits.MaxRequestLineSize = 32768;
    });
    builder.Logging.ClearProviders();
    var staticRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
    var terms = new Terms(profileDir, Path.Combine(AppContext.BaseDirectory, "data", "terms.json"), config);
    var termIcons = new TermIcons(Path.Combine(AppContext.BaseDirectory, "data", "term-icons.json"));
    // Warmup and translation must share the same pool; keep idle connections across the
    // configurable warmup interval, while periodically refreshing DNS/network bindings.
    using var handler = new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        AllowAutoRedirect = false,
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(31),
        PooledConnectionLifetime = TimeSpan.FromMinutes(30)
    };
    using var http = new HttpClient(new ModelTranslationTransport(handler, config)) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    using var translators = new Translators(config, terms, http, audit);
    if (!BuildInfo.IsLite)
    {
        _ = translators.Spend.RefreshAsync(false);
        config.Changed += () => { _ = translators.Spend.RefreshAsync(false); };
    }
    OutgoingService? outgoingSource = null;
    await using var engine = new JobEngine(config, translators, audit, reuseIncoming: (session, input, settings) => outgoingSource?.ReuseIncoming(session, input, settings));
    var displayPreview = new DisplayPreviewService();
    using var nativeEditor = new NativeSettingsEditor();
    using var hotkey = args.Contains("--no-hotkey") ? null : new NativeHotkey(config, audit);
    await using var outgoing = new OutgoingService(config, translators, log: audit, context: engine.OutgoingContext, sendKeys: hotkey?.Languages);
    outgoingSource = outgoing;
    await using var app = builder.Build();
    using var releaseUpdates = new ReleaseUpdates(profileDir, BuildInfo.Version, lite: BuildInfo.IsLite,
        exitReminderRoot: dataDir, buildId: BuildInfo.Id);
    using var buildTextSlot = new SemaphoreSlim(BuildTextJobs.MaxParallelBatches, BuildTextJobs.MaxParallelBatches);
    var buildTextCache = BuildInfo.IsLite ? null : new BuildTextCache(dataDir);
    var buildTextJobs = BuildInfo.IsLite ? null : new BuildTextJobs(app.Lifetime.ApplicationStopping);
    using var buildSourceCapture = BuildInfo.IsLite ? null : new BuildSourceCapture(dataDir);
    var localBuilds = BuildInfo.IsLite ? null : new LocalBuildCatalog();
    var maintenance = new MaintenanceInspection(dataDir, AppContext.BaseDirectory, port);
    app.Lifetime.ApplicationStarted.Register(() => _ = translators.WarmHeroCorrectionAsync());
    if (!noShell) app.Lifetime.ApplicationStarted.Register(() => _ = releaseUpdates.RunDaily(app.Lifetime.ApplicationStopping,
        result => audit.Record("backend", LogKind.UpdateCacheCleanup, new(Count: result.Removed, Flag: result.Deferred > 0))));
    await using var llmKeepAlive = new LlmKeepAlive(config, translators, () => engine.Connected, audit, app.Lifetime.ApplicationStopping);
    if (gameExecutable.Length == 0) gameExecutable = installedGame;
    async Task FinishGameSession(GameEndReason reason)
    {
        var stopping = app.Lifetime.ApplicationStopping;
        try
        {
            await releaseUpdates.WaitForQueuedHandoff();
            if (reason == GameEndReason.Exited && session.CanOpenDesktop() && !stopping.IsCancellationRequested &&
                string.Equals(gameExecutable, installedGame, StringComparison.OrdinalIgnoreCase) &&
                GameProcess.IsRunning(gameExecutable) == false)
                await ExitUpdatePrompt.Run(releaseUpdates, dataDir, stopping,
                    gameRunning: () => GameProcess.IsRunning(gameExecutable) != false || ReleaseUpdates.GameRunning());
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or HttpRequestException or OperationCanceledException)
        {
            audit.Record("backend", LogKind.RequestRejected, new(Stage: "exit-update", FailureType: ex.GetType().Name));
        }
        finally
        {
            if (reason == GameEndReason.LaunchTimeout || releaseUpdates.QueuedInstallerLaunched || GameProcess.IsRunning(gameExecutable) != true)
                app.Lifetime.StopApplication();
        }
    }
    await using var gameLifecycle = new GameLifecycle(gameExecutable, FinishGameSession);
    await using var voice = BuildInfo.IsLite ? null : new VoiceService(dataDir, AppContext.BaseDirectory, gameExecutable, config, translators, audit, hotkey, terms);
    string SafeGamePath() { try { return GameProcess.ResolveGame(dataDir); } catch { return ""; } }
    var gameMetrics = new GameMetricCollector(audit);
    var backupMaintenance = new BackupMaintenance(dataDir, Path.Combine(AppContext.BaseDirectory, "Backup-Maintenance.ps1"));
    var client = new BridgeClientState();
    using var connectionWatch = new Timer(_ =>
    {
        if (!engine.Connected && client.MarkDisconnected()) audit.Record("backend", LogKind.ClientLost);
    }, null, 5000, 5000);
    config.Changed += () => audit.Record("backend", LogKind.ConfigSaved, new(Binding: config.Current.OutgoingHotkey));
    var gamePrivileges = new GamePrivilegeDiagnostics(expectedExecutable: gameExecutable);
    void LaunchRequestedGame()
    {
        if (steamGame != null)
        {
            try { using var child = steamGame.Start(gameExecutable); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740 && !backendElevated && !noShell)
            {
                if (!string.Equals(gameExecutable, SafeGamePath(), StringComparison.OrdinalIgnoreCase)) throw;
                audit.Record("backend", LogKind.PrivilegeMismatch, new(Reason: LogReason.ElevationRequired, Stage: "steam", Win32Error: 740));
                StartupCompatibility.RequestElevation(initialArgs, dataDir, owner, noShell);
            }
        }
        else if (args.Contains("--launch") && !existingGame) Process.Start(new ProcessStartInfo("steam://rungameid/1422450") { UseShellExecute = true });
    }
    var gameElevationRequest = new GameElevationRequest();
    var canFollowGamePermission = !noShell && !backendElevated && installedGame.Length > 0 &&
        string.Equals(gameExecutable, installedGame, StringComparison.OrdinalIgnoreCase);
    bool QueueGameElevation(GameProcessIdentity game, bool manual)
    {
        if (!gameElevationRequest.TryBegin(game, manual)) return false;
        _ = Task.Run(async () =>
        {
            try
            {
                if (app.Lifetime.ApplicationStopping.IsCancellationRequested ||
                    gamePrivileges.Inspect(force: true).Process != game)
                    return;

                var restart = new List<string>
                {
                    "--port",
                    port.ToString(),
                    "--https-port",
                    httpsPort.ToString(),
                    "--pairing-file",
                    Path.GetFullPath(pairingPath),
                    "--follow-game",
                    "--follow-elevated-game",
                    game.Id.ToString(),
                    game.Started.ToString()
                };
                if (args.Contains("--no-hotkey")) restart.Add("--no-hotkey");
                gameElevationRequest.MarkRequested(game);
                audit.Record("backend", LogKind.PrivilegeMismatch, new(Reason: LogReason.ElevationRequired, Stage: "elevation"));
                using var elevated = Process.Start(StartupCompatibility.ElevationInfo(Environment.ProcessPath!, restart.ToArray(), dataDir, owner));
                if (elevated == null) throw new StartupFault("elevation-failed", "管理员兼容启动未完成。");
                await elevated.WaitForExitAsync(app.Lifetime.ApplicationStopping);
            }
            catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested) { }
            catch (Exception ex)
            {
                audit.Record("backend", LogKind.StartupFailed, new(
                    Reason: StartupCompatibility.Reason(ex),
                    Stage: "elevation",
                    FailureType: ex.GetType().Name,
                    Win32Error: ex is System.ComponentModel.Win32Exception w ? w.NativeErrorCode : null));
                if (manual) StartupCompatibility.Notify(ex, false);
            }
            finally { gameElevationRequest.Complete(); }
        });
        return true;
    }
    async Task WatchGamePermission(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                if (gamePrivileges.Inspect().Process is { } game)
                    QueueGameElevation(game, manual: false);
            } while (await timer.WaitForNextTickAsync(stopping));
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    // Register access checks before every API. Endpoints borrow the services owned above.
    var chat = new ChatServices(config, terms, engine, outgoing, translators);
    app.UseBridgeAccess(session, client, audit);
    app.MapHealthEndpoints(client, config, port, httpsPort, certificateDiagnostics, localCertificate?.Thumbprint, gameLifecycle);
    app.MapPagesEndpoints(session, staticRoot, nativeEditor);
    app.MapSettingsEndpoints(session, client, config, engine, translators, displayPreview, audit);
    app.MapVoiceEndpoints(voice);
    app.MapMaintenanceEndpoints(session, maintenance, backupMaintenance);
    app.MapUpdatesEndpoints(session, releaseUpdates, dataDir);
    app.MapTermsEndpoints(config, terms, engine, audit);
    app.MapTranslationEndpoints(session, config, engine, outgoing, translators, hotkey, llmKeepAlive, audit);
    app.MapDiagnosticsEndpoints(session, client, chat, hotkey, llmKeepAlive, gamePrivileges, certificateDiagnostics,
        adminCompatible, port, httpsPort, dataDir, audit);
    app.MapHostEndpoints(session, adminCompatible, gamePrivileges, canFollowGamePermission, QueueGameElevation);
    app.MapHotkeysEndpoints(hotkey);
    app.MapGameEndpoints(session, client, chat, hotkey, voice, termIcons, nativeEditor, displayPreview, installedGame, gameMetrics, audit);
    app.MapBuildTextEndpoints(session, config, terms, translators, buildTextSlot,
        buildTextCache, buildTextJobs, buildSourceCapture, localBuilds, audit);
    app.MapControlEndpoints(session, instanceScope, gameLifecycle, gameExecutable, audit);

    try
    {
        await app.StartAsync();
    }
    catch (IOException)
    {
        // A startup race may remain. Never attach to an unverified listener.
        _ = await InstanceCoordinator.Prepare(localControl, controlOrigin, pairing, instanceScope, requiredElevation, backendElevated)
            ?? throw new StartupFault("port-busy", "本地 HTTP 或 HTTPS 端口已被占用。请导出日志检查，不会关闭其他程序。");
        await ReuseInstance();
        return;
    }
    if (followGame) gameLifecycle.Arm(); else gameLifecycle.Observe();
    if (firstSetupId is { } id)
    {
        session.FirstSetup.Admit(id);
    }
    else if (settingsRequested && session.CanOpenDesktop()) session.OpenSettings();
    LaunchRequestedGame();
    try
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
    }
    catch { }
    var permissionWatch = canFollowGamePermission ? WatchGamePermission(app.Lifetime.ApplicationStopping) : Task.CompletedTask;
    await app.WaitForShutdownAsync();
    await permissionWatch;
    gameMetrics.Stop();
    audit.Record("backend", LogKind.Stopped);

}
catch (Exception ex)
{
    audit.Record("backend", LogKind.StartupFailed, new(
        Reason: StartupCompatibility.Reason(ex),
        Stage: steamMarker >= 0 ? "steam" : ex is StartupFault ? "instance" : "startup",
        FailureType: ex.GetType().Name,
        Win32Error: ex is System.ComponentModel.Win32Exception w ? w.NativeErrorCode : null));
    await audit.FlushAsync();
    StartupCompatibility.Notify(ex, noShell);
    Environment.ExitCode = 1;
}
