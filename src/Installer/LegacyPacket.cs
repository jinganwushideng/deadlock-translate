using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTranslate.Setup;

internal static class LegacyPacket
{
    static readonly Regex Endpoint = new(@"\Ahttps://(?:localhost|127\.0\.0\.1):17866/(bridge|build-text)/[0-9a-f]{48}(#|\?d=)%7B%22", RegexOptions.CultureInvariant);
    static readonly Regex VersionId = new(@"\A0\.\d{1,3}\.\d{1,3}(?:\.\d{1,3})?-[0-9a-f]{12}\z", RegexOptions.CultureInvariant);
    static readonly Regex Session = new(@"\A[0-9]{13}-[0-9]{1,24}\z", RegexOptions.CultureInvariant);

    internal static bool Matches(string url)
    {
        if (url.Length>32768 || !url.StartsWith("https://",StringComparison.Ordinal)) return false;
        var match=Endpoint.Match(url);
        if (!match.Success) return false; // Static pages and #dlt= are never old polling traffic.
        bool chat=match.Groups[1].Value=="bridge";
        bool query=match.Groups[2].Value=="?d=";
        if (query && !chat) return false;
        string packet=url[(match.Length-6)..];
        int hint=packet.IndexOf("#hint=",StringComparison.Ordinal);
        if (query && hint>0)
        {
            if (packet.AsSpan(hint+6).IndexOfAny('#','&','?')>=0) return false;
            packet=packet[..hint];
        }
        if (!packet.EndsWith("%7D",StringComparison.Ordinal) || packet.IndexOfAny(['#','&','?','\0'])>=0) return false;
        try
        {
            using var doc=JsonDocument.Parse(Uri.UnescapeDataString(packet),new JsonDocumentOptions { MaxDepth=32, AllowDuplicateProperties=false });
            var root=doc.RootElement;
            JsonElement Field(string name) => root.TryGetProperty(name,out var f) ? f : default;
            string Str(string name) => Field(name).ValueKind==JsonValueKind.String ? Field(name).GetString()! : "";
            int Number(string name) => Field(name).ValueKind==JsonValueKind.Number && Field(name).TryGetInt32(out int n) ? n : -1;
            if (root.ValueKind!=JsonValueKind.Object) return false;
            if (chat)
            {
                var build=Str("clientBuildId");
                return VersionId.IsMatch(build) && build[..^13]==Str("clientVersion") &&
                    Session.IsMatch(Str("session")) && Number("seq")>0 &&
                    Field("messages").ValueKind==JsonValueKind.Array && Field("poll").ValueKind==JsonValueKind.Array;
            }
            if (Number("id")<=0) return false;
            if (Number("wire")==1)
                return (Number("read")>=0 && root.GetPropertyCount()==3) ||
                    (Number("part")>=0 && Number("part")<Number("count") && Str("data").Length>0 && root.GetPropertyCount()==5);
            return Field("texts").ValueKind==JsonValueKind.Array && Field("context").ValueKind==JsonValueKind.String &&
                Field("revision").ValueKind!=JsonValueKind.Undefined && Field("build").ValueKind!=JsonValueKind.Undefined &&
                Field("job").ValueKind!=JsonValueKind.Undefined && Field("cursor").ValueKind==JsonValueKind.Number;
        }
        catch (Exception e) when (e is JsonException or UriFormatException or InvalidOperationException) { return false; }
    }
}
