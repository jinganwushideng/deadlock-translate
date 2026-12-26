namespace DeadlockTranslate;

internal static class GameEndpoints
{
    internal static void MapGameEndpoints(
        this WebApplication app,
        BridgeSession session,
        BridgeClientState client,
        ChatServices chat,
        NativeHotkey? hotkey,
        VoiceService? voice,
        TermIcons termIcons,
        NativeSettingsEditor nativeEditor,
        DisplayPreviewService displayPreview,
        string installedGame,
        GameMetricCollector gameMetrics,
        DiagnosticLog audit)
    {
        var (config, terms, engine, outgoing, translators) = chat;
        var gameLogs = new GameLogCollector(audit);
        var lastOpen = 0L;
        var gameExchangeGate = new object();
        var gameConfig = new GameConfiguration();
        var gameCapabilities = new[]
        {
            "live-term-hints",
            "outgoing-status-v1",
            "native-settings-editor",
            "multipart-send",
            "preset-messages",
            "outgoing-display-mode",
            "incoming-scope-all-players",
            "outgoing-party-channel",
            "multilingual-targets",
            "diagnostic-logs",
            "custom-hotkey"
        };
        var gameCapabilitiesWithHeroRoster = gameCapabilities.Append(HeroRosterExchange.Capability).ToArray();
        var heroRosterExchange = new HeroRosterExchange(audit.RunId, BuildInfo.Version, BuildInfo.Id,
            HeroRosterExchange.VerifyInstalledHud(installedGame));
        app.MapPost("/game/{key}", (string key, GameRequest req, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || ctx.Request.Headers.Origin != session.Origin(ctx)) return Results.Unauthorized();
            // Keep the receive engine, outgoing queue, focus and diagnostics on one owner.
            // The route is synchronous and never awaits provider requests under this gate.
            lock (gameExchangeGate)
            {
                if (req.ClientVersion != null && (req.ClientVersion.Length > 32 || !req.ClientVersion.All(c => char.IsAsciiDigit(c) || c == '.')))
                    throw new ArgumentException("客户端版本字段过长");
                if (req.ClientBuildId != null && (req.ClientBuildId.Length > 40 || req.ClientBuildId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.' && c != '-')))
                    throw new ArgumentException("无效的构建编号");
                var (packetSettings, packetRevision) = config.Snapshot();
                var rosterDecision = heroRosterExchange.Inspect(req, packetSettings, packetRevision, engine.Connected && engine.IsCurrentSession(req.Session));
                var result = engine.Exchange(req.Session, req.Messages ?? [], req.Poll ?? [], rosterDecision.Roster, packetSettings, packetRevision);
                if (req.BuildText is { } buildState)
                {
                    var priorBuildState = Volatile.Read(ref client.BuildTextEvidence);
                    if (buildState.ClickToCollectMs.HasValue && (priorBuildState?.Clicks != buildState.Clicks || priorBuildState?.ClickToCollectMs == null))
                        audit.Record("game", LogKind.TranslationTiming, new(Stage: "build-collect", Count: buildState.Total, ElapsedMs: buildState.ClickToCollectMs, FirstContentMs: buildState.CollectionMs));
                    if (buildState.ClickToDispatchMs.HasValue && (priorBuildState?.Clicks != buildState.Clicks || priorBuildState?.ClickToDispatchMs == null))
                        audit.Record("game", LogKind.TranslationTiming, new(Stage: "build-dispatch", Count: buildState.Total, ElapsedMs: buildState.ClickToDispatchMs));
                    if (buildState.Timeouts + buildState.DecodeErrors > (priorBuildState?.Timeouts ?? 0) + (priorBuildState?.DecodeErrors ?? 0))
                        audit.Record("game", LogKind.GameEvent, new(Stage: "build-transport", Count: buildState.DecodeErrors, Reason: buildState.Timeouts > (priorBuildState?.Timeouts ?? 0) ? LogReason.Timeout : LogReason.InvalidData));
                    Volatile.Write(ref client.BuildTextEvidence, buildState);
                }
                if (!engine.IsCurrentSession(req.Session)) return Results.Conflict(new { error = "stale-session" });
                if (req.OpenSettings && Environment.TickCount64 - lastOpen > 2000)
                {
                    lastOpen = Environment.TickCount64;
                    session.OpenSettings();
                }
                if (req.Metrics != null)
                {
                    // Current-process counters only; no synchronous disk I/O on the game bridge.
                    Volatile.Write(ref client.GameEvidence, new EvidenceSnapshot(DateTime.UtcNow, req.Metrics));
                    gameMetrics.Accept(req.Session, req.Metrics, Environment.TickCount64);
                }
                if (req.ClientVersion != null)
                {
                    if (req.ClientVersion != Volatile.Read(ref client.Version) && req.ClientVersion != BuildInfo.Version)
                        audit.Record("backend", LogKind.ClientVersionMismatch, new(Version: req.ClientVersion));
                    Volatile.Write(ref client.Version, req.ClientVersion);
                }
                if (req.ClientBuildId != null && req.ClientBuildId != Volatile.Read(ref client.BuildId) && req.ClientBuildId != BuildInfo.Id)
                    audit.Record("backend", LogKind.ClientVersionMismatch, new(Version: req.ClientVersion, BuildId: req.ClientBuildId));
                Volatile.Write(ref client.BuildId, req.ClientBuildId);
                var previousRevision=Interlocked.Exchange(ref client.PeerChatRevision,req.LocalChatRevision);
                if(req.LocalChatRevision!=BridgeClientState.LocalChatRevision && previousRevision!=req.LocalChatRevision && packetSettings.OutgoingHotkey=="Enter")
                    audit.Record("backend",LogKind.ClientVersionMismatch,new(Reason:LogReason.ClientOld));
                var guardMismatch=packetSettings.OutgoingHotkey=="Enter" &&
                    (req.LocalChatRevision!=BridgeClientState.LocalChatRevision || req.ClientBuildId!=BuildInfo.Id || !req.MultipartSupported);
                hotkey?.UpdateQuickSession(req.Session, req.ClientBuildId == BuildInfo.Id && req.MultipartSupported, req.ChatChannel ?? "");
                Volatile.Write(ref client.PreviewReady, req.DisplayPreviewSupported ? 1 : 0);
                Volatile.Write(ref client.BackgroundReady, req.SettingsBackgroundSupported ? 1 : 0);
                if (client.MarkConnected()) audit.Record("backend", LogKind.ClientConnected, new(Version: req.ClientVersion));
                var logAck = gameLogs.Accept(req.Session, req.Logs ?? []);
                hotkey?.UpdateFocus(!guardMismatch && (req.ServerId == null || req.ServerId == audit.RunId) && req.ChatOpen);
                hotkey?.UpdateSettings((req.ServerId == null || req.ServerId == audit.RunId) && req.SettingsOpen == true);
                var staleServer = !string.IsNullOrEmpty(req.ServerId) && req.ServerId != audit.RunId;
                if (staleServer && req.Outgoing is { Length: > 0 })
                    audit.Record("sending", LogKind.SendFailed, new(Reason: LogReason.ServerChanged, Stage: "rejected", Count: req.Outgoing.Length));
                var nativeEditorResult = req.NativeEditor == null ? null : nativeEditor.Dispatch(req.NativeEditor, !staleServer && req.ClientBuildId == BuildInfo.Id && req.SettingsOpen == true);
                var voiceState = voice?.Exchange(req.Session, req.ClientBuildId == BuildInfo.Id && !staleServer, req.TeammateSpeaking, req.VoiceInputMatch, req.VoiceShown);
                var dictation = BuildInfo.IsLite ? null : hotkey?.Dictation;
                var outgoingResults = outgoing.Exchange(
                    req.Session,
                    staleServer || guardMismatch ? [] : req.Outgoing ?? [],
                    staleServer ? [] : req.OutgoingSent ?? [],
                    staleServer ? [] : req.OutgoingWaiting ?? [],
                    staleServer ? [] : req.OutgoingRefused ?? [],
                    staleServer ? [] : req.OutgoingPartAcks ?? [],
                    staleServer ? [] : hotkey?.TakeQuickMessages(req.Session) ?? [],
                    req.MultipartSupported,
                    staleServer ? [] : req.OutgoingStatus ?? [],
                    dictation?.Take(req.Session),
                    dictation?.CanSend == true,
                    rosterDecision.Roster,
                    packetSettings,
                    packetRevision);
                heroRosterExchange.Observe(req, packetRevision, rosterDecision.Advertise);
                var hintsEnabled = packetSettings.Enabled && packetSettings.OutgoingEnabled && packetSettings.OutgoingTermHints &&
                    req.ClientBuildId == BuildInfo.Id && req.ClientVersion == BuildInfo.Version && req.ServerId == audit.RunId;
                var termRevision = terms.Revision;
                var allowHintKeys = hintsEnabled && req.ChatOpen && !req.OpenSettings && req.SettingsOpen != true && req.NativeEditor == null;
                hotkey?.Hints.Show(allowHintKeys ? req.HintTicket : 0, req.HintCount);
                object? draftHints = null;
                if (allowHintKeys && req.DraftSeq > 0 &&
                    req.Outgoing is not { Length: > 0 } && req.DraftText is { Length: > 0 and <= 1024 } draftText)
                {
                    OutgoingTermHint[] items;
                    try
                    {
                        items = terms.DetectOutgoingHints(draftText, packetSettings, termIcons);
                    }
                    catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { items = []; }
                    catch (ArgumentException) { items = []; }
                    draftHints = new { seq = req.DraftSeq, items };

                }
                var currentBuild = req.ClientBuildId == BuildInfo.Id;
                var acknowledged = currentBuild && req.ClientVersion == BuildInfo.Version &&
                    req.ServerId == audit.RunId && req.Metrics == null ? req.ConfigStamp : 0;
                var view = gameConfig.ForPacket(packetSettings, packetRevision, termRevision,
                    hintsEnabled, hotkey?.Hints.Mask ?? 0, currentBuild, acknowledged);
                return Results.Json(new
                {
                    seq = req.Seq,
                    session = req.Session,
                    serverId = audit.RunId,
                    version = BuildInfo.Version,
                    buildId = BuildInfo.Id,
                    localChatRevision = BridgeClientState.LocalChatRevision,
                    buildTextConfig = view.BuildText,
                    voice = voiceState,
                    dictation = dictation?.View(req.Session),
                    logAck,
                    nativeEditor = nativeEditorResult,
                    displayPreview = displayPreview.Snapshot(),
                    results = result.Select(item=>item.ForGame()),
                    outgoing = outgoingResults,
                    translationProgress = translators.Telemetry.Summary,
                    sendHotkeys = req.ClientBuildId == BuildInfo.Id
                        ? (!guardMismatch && req.ServerId == audit.RunId ? hotkey?.Languages.Pending(req.Session, req.HotkeySeen, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) ?? [] : [])
                        : null,
                    sendLanguage = hotkey?.Languages.Current,
                    deepSeekNotice = !BuildInfo.IsLite && req.ServerId == audit.RunId && req.ClientBuildId == BuildInfo.Id ? translators.Spend.GameNotice(req.DeepSeekNoticeSeen) : null,
                    hotkey = guardMismatch ? 0 : hotkey?.PendingSequence(req.ServerId == audit.RunId ? req.HotkeySeen : 0) ?? 0,
                    hotkeyAvailable = !guardMismatch && (hotkey?.Available ?? false),
                    capabilities = rosterDecision.Advertise ? gameCapabilitiesWithHeroRoster : gameCapabilities,
                    draftHints,
                    configStamp = view.Stamp,
                    config = view.Display,
                    configuredLlm = config.Secret("llm").Length > 0
                });
            }
        });
    }
}
