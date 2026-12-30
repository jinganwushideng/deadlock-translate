namespace DeadlockTranslate;

// Accessed only under the game exchange lock. Retain a single public projection,
// never the request, draft, personal glossary, credentials or a list of clients.
internal sealed class GameConfiguration
{
    private readonly record struct Key(string Revision, int Terms, bool Hints, int Mask, bool CurrentBuild);
    private Key key;
    private int stamp;
    private object? display;
    private object? buildText;

    internal readonly record struct Reply(int Stamp, object? Display, object? BuildText);

    internal Reply ForPacket(
        Settings packetSettings, string revision, int termRevision,
        bool hintsEnabled, int hintKeyMask, bool currentBuild, int acknowledged)
    {
        var next = new Key(revision, termRevision, hintsEnabled, hintKeyMask, currentBuild);
        if (stamp == 0 || next != key)
        {
            // Publish only after all fields were prepared from the same settings snapshot.
            var nextDisplay = new
            {
                outgoingTermHints = hintsEnabled,
                packetSettings.OutgoingTermHintDisplay,
                packetSettings.OutgoingTermHintModifier,
                hintKeyMask,
                hintRevision = termRevision + ":" + packetSettings.ChineseNameStyle,
                heroNameCorrectionEnabled = packetSettings.HeroNameCorrection,
                quickMessagesEnabled = packetSettings.OutgoingEnabled && packetSettings.QuickMessages.Any(q => q.Enabled) && currentBuild,
                packetSettings.Enabled,
                packetSettings.TranslateOwn,
                packetSettings.IncomingScope,
                packetSettings.IncomingShowOwnTranslations,
                packetSettings.IncomingDisplayMode,
                packetSettings.IncomingFeedSeconds,
                packetSettings.IncomingFeedLines,
                packetSettings.IncomingShowHeroName,
                packetSettings.IncomingShowAccountName,
                packetSettings.IncomingHeroNamePosition,
                packetSettings.IncomingOpacity,
                packetSettings.IncomingFeedWidth,
                packetSettings.IncomingFeedPosition,
                packetSettings.IncomingFeedOffsetX,
                packetSettings.IncomingFeedOffsetY,
                packetSettings.FontSize,
                packetSettings.SettingsBackgroundMode,
                packetSettings.Transport,
                packetSettings.ScanIntervalMs,
                packetSettings.OutgoingEnabled,
                packetSettings.OutgoingHotkey,
                outgoingHotkeyLabel = HotkeyChord.ParseSend(packetSettings.OutgoingHotkey).Label,
                packetSettings.OutgoingTimeoutSeconds,
                packetSettings.OutgoingDisplayMode,
                packetSettings.OutgoingSeparateBilingual,
                packetSettings.OutgoingSplitLong,
                packetSettings.OutgoingQueueLimit,
                packetSettings.OutgoingUseContext,
                packetSettings.IncomingTargetLanguage,
                packetSettings.IncomingCustomLanguage,
                packetSettings.IncomingCustomLanguageCode,
                packetSettings.OutgoingTargetLanguage,
                packetSettings.OutgoingCustomLanguage,
                packetSettings.OutgoingCustomLanguageCode
            };
            var nextBuild = BuildInfo.IsLite ? null : new
            {
                revision = revision + ":" + termRevision,
                enabled = packetSettings.Enabled,
                autoEnabled = packetSettings.BuildTextAutoEnabled,
                fastTimeout = packetSettings.FastTimeoutSeconds,
                qualityTimeout = packetSettings.LlmTimeoutSeconds,
                contextChars = packetSettings.BuildTextContextChars,
                backgroundJobs = true,
                sourceExports = true
            };
            display = nextDisplay;
            buildText = nextBuild;
            key = next;
            stamp = stamp == int.MaxValue ? 1 : stamp + 1;
        }

        // A lost response never advances the client. No acknowledgement means
        // send a full snapshot, including on old VPKs and after a process restart.
        return acknowledged == stamp ? new(stamp, null, null) : new(stamp, display, buildText);
    }
}
