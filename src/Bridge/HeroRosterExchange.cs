using System.Security.Cryptography;
using System.Text.Json;

namespace DeadlockTranslate;

internal sealed class HeroRosterExchange(string serverId, string clientVersion, string clientBuildId,
    Func<bool>? verifiedHud)
{
    internal const string Capability = "hero-correction-roster-v1";
    // This source-controlled allowlist stays empty until the native HUD has been validated in game.
    private static readonly string[] VerifiedHudPackSha256 = [];
    private string? owner, advertisedRevision;
    private int lastSequence;

    // The route serializes inspection and observation. The roster is only returned to this packet.
    internal (bool Advertise, string[]? Roster) Inspect(GameRequest request, Settings settings,
        string revision, bool activeSession)
    {
        var sameOwner = request.Session == owner;
        var advance = request.Seq > (sameOwner ? lastSequence : 0);
        var offer = advance && !string.IsNullOrWhiteSpace(request.Session) && settings.HeroNameCorrection && request.ClientVersion == clientVersion &&
            request.ClientBuildId == clientBuildId && request.ServerId == serverId && verifiedHud?.Invoke() == true;
        if (!offer || !activeSession || !sameOwner || advertisedRevision != revision || request.NativeEditor != null ||
            request.Messages?.Any(m => m is { ContextOnly: false } && m.Channel is not ("team" or "all" or "hud")) == true ||
            request.Outgoing?.Any(m => m?.Channel is not ("team" or "all")) == true ||
            !(settings.Enabled && request.Messages?.Any(message => message is { ContextOnly: false }) == true ||
              settings.OutgoingEnabled && request.Outgoing is { Length: > 0 }) ||
            request.HeroCorrectionRoster is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() != 12)
            return (offer, null);

        var names = new string[12];
        var index = 0;
        foreach (var value in array.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 60 } name)
                return (offer, null);
            names[index++] = name;
        }
        return (offer, Terms.IsCanonicalHeroRoster(names) ? names : null);
    }

    // Call for an accepted owner only. Late retries cannot change the accepted sequence or handshake.
    internal void Observe(GameRequest request, string revision, bool advertised)
    {
        if (owner != request.Session)
        {
            owner = request.Session;
            lastSequence = 0;
            advertisedRevision = null;
        }
        if (request.Seq <= lastSequence) return;
        lastSequence = request.Seq;
        advertisedRevision = advertised ? revision : null;
    }

    internal static Func<bool>? VerifyInstalledHud(string executable)
    {
        if (VerifiedHudPackSha256.Length == 0 || string.IsNullOrEmpty(executable)) return null;
        try
        {
            var directory = new FileInfo(executable).Directory?.Parent?.Parent;
            if (directory == null) return null;
            var pack = new FileInfo(Path.Combine(directory.FullName, "citadel", "pak01_dir.vpk"));
            var length = pack.Length;
            var lastWrite = pack.LastWriteTimeUtc;
            using var stream = pack.OpenRead();
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            if (!VerifiedHudPackSha256.Contains(hash, StringComparer.OrdinalIgnoreCase)) return null;
            return () =>
            {
                pack.Refresh();
                return pack.Exists && pack.Length == length && pack.LastWriteTimeUtc == lastWrite;
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
