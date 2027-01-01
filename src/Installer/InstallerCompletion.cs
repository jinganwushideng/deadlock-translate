using System.Text.Json;

namespace DeadlockTranslate.Setup;

internal static class InstallerCompletion
{
    internal static string State => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeadlockTranslate");

    internal static ReleaseUpdates CreateUpdates(string state) => new(
        BuildInfo.IsLite ? Path.Combine(state, "lite") : state, InstallerVersion.Current,
        lite: BuildInfo.IsLite, exitReminderRoot: state, buildId: BuildInfo.Id, installerPath: Environment.ProcessPath);

    internal static async Task Remember(string state, InstallerAudit audit, ReleaseUpdates updates,
        JsonElement outcome, bool cleanup)
    {
        if (outcome.ValueKind != JsonValueKind.Object ||
            !outcome.TryGetProperty("coreDone", out var core) || core.ValueKind != JsonValueKind.True) return;
        try { await Task.Run(() => SaveInstallerSource(state)); }
        catch (Exception e) { audit.Record("installer-source-unavailable", new { type = e.GetType().Name }); }
        if (!cleanup || !outcome.TryGetProperty("complete", out var complete) || complete.ValueKind != JsonValueKind.True ||
            (outcome.TryGetProperty("pendingSteam", out var pending) && pending.ValueKind != JsonValueKind.False) ||
            !outcome.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.String) return;
        var result = await Task.Run(() => updates.CleanupInstalledPackages(runtime.GetString()!));
        if (result.Removed != 0 || result.Deferred != 0)
            audit.Record("update-cache-cleanup", new { removed = result.Removed, bytes = result.Bytes, deferred = result.Deferred });
    }

    private static void SaveInstallerSource(string state)
    {
        var exe=Environment.ProcessPath;
        if(exe==null||!Path.GetFileName(exe).StartsWith(ReleaseUpdates.InstallerStem(BuildInfo.IsLite),StringComparison.OrdinalIgnoreCase))return;
        var path=MaintenanceInspection.SetupRecord(state);
        Package.NoLinks(path);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,JsonSerializer.Serialize(new SetupSource(exe,Package.Hash(exe),BuildInfo.Id),new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            File.Move(temp,path,true);
        } finally { File.Delete(temp); }
    }
}
