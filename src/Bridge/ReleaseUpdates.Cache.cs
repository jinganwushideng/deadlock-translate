using System.Security.Cryptography;
using System.Text.Json;

namespace DeadlockTranslate;

internal sealed record SetupSource(string Path, string Sha256, string BuildId);

internal sealed partial class ReleaseUpdates
{
    private string SharedState => Path.GetDirectoryName(reminderRoot)!;
    private static readonly JsonSerializerOptions RecordJson = new(JsonSerializerDefaults.Web);
    private sealed record InstalledRuntime(string Version, string? Edition, string RuntimeFolder);
    private static bool LocalFailure(Exception e) => e is IOException or UnauthorizedAccessException or
        JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private T? ReadRecord<T>(string file, int maxBytes) where T : class
    {
        var path = Path.Combine(SharedState, file);
        NoLinks(path);
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return stream.Length <= maxBytes ? JsonSerializer.Deserialize<T>(stream, RecordJson) : null;
    }

    private string? CachedVersion(string name)
    {
        string prefix = InstallerStem(lite) + "-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(".exe", StringComparison.Ordinal) ||
            name.Length <= prefix.Length + 4) return null;
        var version = name[prefix.Length..^4];
        return CanonicalVersion(version) && Version.Parse(version).ToString() == version ? version : null;
    }

    // A bare digest is written by this updater. Public download sidecars include the filename.
    private static string? CachedDigest(string path)
    {
        NoLinks(path);
        NoLinks(path + ".sha256");
        if (!File.Exists(path) || !File.Exists(path + ".sha256")) return null;
        using var input = File.OpenRead(path + ".sha256");
        return ReadCacheDigest(input);
    }

    private static string? ReadCacheDigest(FileStream input)
    {
        if (input.Length != 64) return null;
        Span<byte> bytes = stackalloc byte[64];
        input.ReadExactly(bytes);
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        return ValidDigest(text) ? text : null;
    }

    internal sealed record CleanupResult(int Removed, long Bytes, int Deferred);

    private bool MatchesInstallation(string runningFolder)
    {
        var info = ReadRecord<InstalledRuntime>("install-manifest.json", 1024 * 1024);
        return info != null && info.Version == current && (info.Edition ?? "full") == (lite ? "lite" : "full") &&
            !string.IsNullOrWhiteSpace(info.RuntimeFolder) && Path.IsPathFullyQualified(info.RuntimeFolder) &&
            Path.IsPathFullyQualified(runningFolder) && Directory.Exists(runningFolder) &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(info.RuntimeFolder)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(runningFolder)), StringComparison.OrdinalIgnoreCase);
    }

    // Keep in sync with Get-DltPendingTransactions. The manifest may already
    // contain the new version while the installation is still reversible.
    private bool RecoveryPending()
    {
        var transactions = Path.Combine(SharedState, "transactions");
        NoLinks(transactions);
        if (!Directory.Exists(transactions)) return false;
        foreach (var folder in Directory.EnumerateDirectories(transactions)) {
            var id = Path.GetFileName(folder);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            var file = Path.Combine("transactions", id, "transaction.json");
            NoLinks(folder);
            if (!File.Exists(Path.Combine(SharedState, file))) continue;
            var transaction = ReadRecord<InstallTransaction>(file, 2 * 1024 * 1024);
            if (transaction?.Id != id || transaction.Phase is not ("complete" or "rolled-back" or "preserved-conflicts"))
                return true;
        }
        return false;
    }
    private sealed record InstallTransaction(string Id, string Phase);

    private bool HasRetirableFiles(Version installed)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*.exe.*", SearchOption.TopDirectoryOnly)) {
            var name = Path.GetFileName(path);
            if (name.EndsWith(".exe.part", StringComparison.Ordinal) && CachedVersion(name[..^5]) != null) return true;
            if (!name.EndsWith(".exe.sha256", StringComparison.Ordinal) ||
                CachedVersion(name[..^7]) is not { } version || version == current) continue;
            if (ParseVersion(version) <= installed) return true;
        }
        return false;
    }

    // Both completion paths and the installed runtime use the same evidence.
    // Never take a deletion path from the manifest or from installer-source.json.
    internal CleanupResult CleanupInstalledPackages(string runningFolder, CancellationToken ct = default)
    {
        int removed = 0, deferred = 0;
        long bytes = 0;
        try {
            if (ct.IsCancellationRequested || !CanonicalVersion(current) || !Directory.Exists(root) ||
                string.IsNullOrWhiteSpace(runningFolder)) return new(0, 0, 0);
            NoLinks(root);
            var installed = ParseVersion(current)!;
            if (!HasRetirableFiles(installed) || !MatchesInstallation(runningFolder)) return new(0, 0, 0);
            using var installation = TryLock("installation-operation.lock", SharedState);
            if (installation == null || !MatchesInstallation(runningFolder) || RecoveryPending()) return new(0, 0, 1);
            using var held = TryLock("download.lock");
            if (held == null) return new(0, 0, 1);
            var preferred = PackagePath(current);
            var source = RecordedInstaller();
            var registered = source?.Path;
            // If the setup actually used the other spelling (x.y.z vs x.y.z.0),
            // keep that spelling so the repair shortcut remains usable.
            if (registered != null && ParseVersion(CachedVersion(Path.GetFileName(registered))) == installed &&
                string.Equals(Path.GetDirectoryName(Path.GetFullPath(registered)), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                preferred = Path.Combine(root, Path.GetFileName(registered));
            deferred += CleanupPartials(ct);
            foreach (var checksum in Directory.EnumerateFiles(root, "*.exe.sha256", SearchOption.TopDirectoryOnly)) {
                if (ct.IsCancellationRequested) break;
                if (!checksum.EndsWith(".exe.sha256", StringComparison.Ordinal)) continue;
                var path = checksum[..^7];
                var version = ParseVersion(CachedVersion(Path.GetFileName(path)));
                if (version == null || version > installed || string.Equals(path, preferred, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(path, registered, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                try {
                    using var sum = CacheFile.Open(checksum);
                    var digest = ReadCacheDigest(sum);
                    if (digest == null) continue;
                    NoLinks(path);
                    if (!File.Exists(path)) {
                        if (version < installed && !Directory.Exists(path)) CacheFile.Remove(sum);
                        continue;
                    }
                    using var file = CacheFile.Open(path);
                    if (!MatchesCacheFile(file, digest, ct)) continue;
                    using var keep = version == installed && SameDigest(CachedDigest(preferred), digest) &&
                        (!string.Equals(preferred,registered,StringComparison.OrdinalIgnoreCase) || SameDigest(source?.Digest,digest))
                        ? File.OpenRead(preferred) : null;
                    if (version == installed && (keep == null || !MatchesCacheFile(keep, digest, ct))) continue;
                    if (ct.IsCancellationRequested) break;
                    var size = file.Length;
                    CacheFile.Remove(file);
                    removed++;
                    bytes += size;
                    CacheFile.Remove(sum);
                } catch (Exception e) when (LocalFailure(e)) { deferred++; }
            }
        } catch (Exception e) when (LocalFailure(e)) { deferred++; }
        return new(removed, bytes, deferred);
    }

    private static bool MatchesCacheFile(FileStream file, string digest, CancellationToken ct)
    {
        if (file.Length is < 2 or > MaxInstallerBytes || file.ReadByte() != 'M' || file.ReadByte() != 'Z') return false;
        file.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        int read;
        while (!ct.IsCancellationRequested && (read = file.Read(buffer)) != 0) hash.AppendData(buffer, 0, read);
        return !ct.IsCancellationRequested && HashEquals(hash.GetHashAndReset(), digest);
    }

    // Only while holding download.lock. Leave arbitrary .part files, other editions and subfolders alone.
    private int CleanupPartials(CancellationToken ct)
    {
        int deferred = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.exe.part", SearchOption.TopDirectoryOnly)) {
            if (ct.IsCancellationRequested) break;
            if (!path.EndsWith(".exe.part", StringComparison.Ordinal) || CachedVersion(Path.GetFileName(path)[..^5]) == null) continue;
            try {
                using var file = CacheFile.Open(path);
                CacheFile.Remove(file);
            } catch (Exception e) when (LocalFailure(e)) { deferred++; }
        }
        return deferred;
    }

    private sealed record DeltaBase(string Path, string? Digest);

    private DeltaBase? FindDeltaBase()
    {
        try { return ResolveDeltaBase(); }
        catch (Exception e) when (LocalFailure(e)) { return null; }
    }

    private DeltaBase? ResolveDeltaBase()
    {
        if (!CanonicalVersion(current)) return null;
        var cached = PackagePath(current);
        if (CachedDigest(cached) is { } digest) return new(cached, digest);
        // A running installer can also update itself. Never delete or write to this source path.
        if (!string.IsNullOrEmpty(installerPath)) return new(installerPath, null);
        return RecordedInstaller();
    }

    private DeltaBase? RecordedInstaller()
    {
        if (string.IsNullOrEmpty(buildId)) return null;
        var setup = ReadRecord<SetupSource>("installer-source.json", 8192);
        if (setup == null || setup.BuildId != buildId || setup.Sha256 == null || !ValidDigest(setup.Sha256) ||
            string.IsNullOrEmpty(setup.Path) || !Path.IsPathFullyQualified(setup.Path) ||
            setup.Path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetFileName(setup.Path).StartsWith(InstallerStem(lite), StringComparison.OrdinalIgnoreCase) ||
            !setup.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(setup.Path) ? new(setup.Path, setup.Sha256) : null;
    }

    // Recovery is interactive and uses only the installer registered by the
    // current build. A failed download, .part, or bare cache checksum is not enough.
    internal async Task<bool> TryOpenRecoveryInstaller(Func<bool> gameRunning,
        Action<System.Diagnostics.ProcessStartInfo> startOnDesktop, CancellationToken ct)
    {
        try {
            if (RecordedInstaller() is not { Digest: { } digest } source || gameRunning()) return false;
            await using var file = await OpenInstallerForVerification(source.Path, ct);
            if (file.Length is < 2 or > MaxInstallerBytes ||
                !HashEquals(await SHA256.HashDataAsync(file, ct), digest) || gameRunning()) return false;
            ct.ThrowIfCancellationRequested();
            var start = new System.Diagnostics.ProcessStartInfo(source.Path) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(source.Path)!
            };
            start.ArgumentList.Add("--update-recovery");
            startOnDesktop(start);
            return true;
        } catch (Exception e) when (LocalFailure(e) || e is InvalidOperationException or System.Runtime.InteropServices.ExternalException) {
            return false;
        }
    }
}
