using DeadlockTranslate;
using System.Text.Json;

internal static class GameConfigurationTests
{
    internal static void Run(string directory)
    {
        var store = new ConfigStore(directory);
        var initial = store.Snapshot();
        if (!ReferenceEquals(initial.Revision, store.Snapshot().Revision))
            throw new Exception("unchanged revision was reallocated");
        store.Save(initial.Settings with { FontSize = initial.Settings.FontSize == 19 ? 18 : 19 }, initial.Revision);
        var next = store.Snapshot();
        if (initial.Revision == next.Revision ||
            JsonSerializer.SerializeToElement(store.Public()).GetProperty("revision").GetString() != next.Revision)
            throw new Exception("a settings edit retained the previous revision");
        try
        {
            store.Save(initial.Settings, initial.Revision);
            throw new Exception("stale settings save succeeded");
        }
        catch (ConfigConflictException) { }
        var cache = new GameConfiguration();
        var settings = new Settings { OutgoingHotkey = "LAlt+Space", LlmKey = "private-fixture" };
        var first = cache.ForPacket(settings, "r1", 1, true, 7, true, 0);
        var plain = cache.ForPacket(settings, "r1", 1, true, 7, true, 0);
        if (first.Display == null || !ReferenceEquals(first.Display, plain.Display) ||
            !ReferenceEquals(first.BuildText, plain.BuildText) || first.Stamp != plain.Stamp)
            throw new Exception("unchanged packet settings were rebuilt");
        if (JsonSerializer.Serialize(plain).Contains("private-fixture"))
            throw new Exception("settings projection leaked private data");
        var small = cache.ForPacket(settings, "r1", 1, true, 7, true, first.Stamp);
        if (small.Display != null || small.BuildText != null) throw new Exception("unchanged payload was repeated");
        var previous = first;
        void Changed(GameConfiguration.Reply next)
        {
            if (next.Display == null || next.Stamp == previous.Stamp)
                throw new Exception("stale settings acknowledgement");
            previous = next;
        }
        Changed(cache.ForPacket(settings, "r1", 1, false, 7, true, previous.Stamp));
        Changed(cache.ForPacket(settings, "r1", 1, false, 2, true, previous.Stamp));
        Changed(cache.ForPacket(settings, "r1", 2, false, 2, true, previous.Stamp));
        Changed(cache.ForPacket(settings, "r1", 2, false, 2, false, previous.Stamp));
        var updated = settings with { FontSize = 19, OutgoingHotkey = "Ctrl+Enter" };
        Changed(cache.ForPacket(updated, "r2", 2, false, 2, false, previous.Stamp));
        var display = JsonSerializer.SerializeToElement(previous.Display, ConfigStore.Json);
        if (display.GetProperty("fontSize").GetInt32() != 19 ||
            display.GetProperty("outgoingHotkeyLabel").GetString() != HotkeyChord.Parse("Ctrl+Enter").Label ||
            display.GetProperty("hintKeyMask").GetInt32() != 2 ||
            !display.GetProperty("hintRevision").GetString()!.StartsWith("2:"))
            throw new Exception("inconsistent settings snapshot");
        Console.WriteLine("PASS game settings cache invalidation, projection and current hotkey label");
    }
}
