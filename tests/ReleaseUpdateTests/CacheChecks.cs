using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using DeadlockTranslate;

internal static class CacheChecks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string file, IntPtr attributes);

    static void Expect(bool value, string description)
    {
        if (!value) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    internal static void Run(string root)
    {
        foreach (bool lite in new[] {false, true}) {
            var edition = lite ? "lite" : "full";
            var state = Path.Combine(root, "cleanup-" + edition);
            var profile = lite ? Path.Combine(state, "lite") : state;
            var folder = Path.Combine(profile, lite ? "release-updates-lite" : "release-updates");
            var runtime = Path.Combine(root, "runtime-" + edition);
            var prefix = ReleaseUpdates.InstallerStem(lite);
            var name = prefix + "-1.2.9.3.exe";
            var kept = new List<string>();
            var record = Path.Combine(state, "install-manifest.json");
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(runtime);
            string Put(string filename, bool keep = true) {
                var exe = Path.Combine(folder, filename);
                Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
                File.WriteAllText(exe, "MZ-content-of-installer");
                File.WriteAllText(exe+".sha256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe))));
                if (keep) { kept.Add(exe); kept.Add(exe+".sha256"); }
                return exe;
            }
            var old = Put(name, false);
            var orphan = Put(prefix+"-1.2.2.exe", false);
            File.Delete(orphan);
            var busy = Put(prefix+"-1.2.9.exe", false);
            var history = new[] {"0.0.1","0.1.2.1","0.7.3","0.7.6.3","0.7.9","1.1.99"}
                .Select(version=>Put(prefix+"-"+version+".exe",false)).ToArray();
            foreach (var package in history)
                File.WriteAllText(package+".sha256",File.ReadAllText(package+".sha256").ToLowerInvariant());
            var current = Put(prefix+"-1.2.10.exe");
            var duplicate = Put(prefix+"-1.2.10.0.exe", false);
            Put(prefix+"-1.2.10.1.exe");
            Put(prefix+"-1.2.11.exe");
            Put(prefix+"-1.2.01.exe");
            Put(prefix+"-1.2.7-local.exe");
            Put(prefix+"-1.2.8.exe.bak");
            Put("myapp-1.0.1.exe");
            Put(ReleaseUpdates.InstallerStem(!lite)+"-1.0.1.exe");
            Put(Path.Combine("archive",name));
            Put(Path.Combine(state,"Downloads",name));
            var invalid = Put(prefix+"-1.2.6.exe");
            File.WriteAllText(invalid, "modified");
            var notExe = Put(prefix+"-1.2.3.exe");
            File.WriteAllText(notExe, "non-installer document");
            File.WriteAllText(notExe+".sha256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(notExe))));
            var badHash = Put(prefix+"-1.2.1.exe");
            File.WriteAllText(badHash+".sha256",new string('z',64));
            var published = Put(prefix+"-1.2.5.exe");
            File.AppendAllText(published+".sha256", "  " + Path.GetFileName(published) + "\n");
            var noSum=Path.Combine(folder, prefix+"-1.2.4.exe");
            File.WriteAllText(noSum, "no sidecar");
            kept.Add(noSum);
            var partial = old+".part";
            File.WriteAllText(partial, "orphan");
            foreach (string file in new[] {"state.json", "game.part", "extra.exe.part", "check.lock",
                ReleaseUpdates.InstallerStem(!lite)+"-1.0.1.exe.part"}) {
                var item = Path.Combine(folder,file);
                File.WriteAllText(item,"preserve");
                kept.Add(item);
            }
            using var service = new ReleaseUpdates(profile,"1.2.10",lite:lite,exitReminderRoot:state,buildId:"fixture");
            service.CleanupInstalledPackages(runtime);
            File.WriteAllText(record, "{");
            service.CleanupInstalledPackages(runtime);
            File.WriteAllText(record,JsonSerializer.Serialize(new {version="1.2.9",edition,runtimeFolder=runtime}));
            service.CleanupInstalledPackages(runtime);
            File.WriteAllText(record,JsonSerializer.Serialize(new {version="1.2.10",edition=lite?"full":"lite",runtimeFolder=runtime}));
            service.CleanupInstalledPackages(runtime);
            File.WriteAllText(record,JsonSerializer.Serialize(new {version="1.2.10",edition,runtimeFolder=runtime}));
            service.CleanupInstalledPackages(Path.Combine(runtime, "dev"));
            Expect(File.Exists(old) && File.Exists(partial), edition + " skips missing, broken, wrong-version, other-edition and non-installed runtime records");
            using (var locked = new FileStream(Path.Combine(folder,"download.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
                service.CleanupInstalledPackages(runtime);
            Expect(File.Exists(old) && File.Exists(partial), edition + " never competes with an active download");
            using (var locked = new FileStream(Path.Combine(state,"installation-operation.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
                service.CleanupInstalledPackages(runtime);
            Expect(File.Exists(old) && File.Exists(duplicate) && File.Exists(partial), edition + " defers while an install or rollback is writing");
            var id = Guid.NewGuid().ToString("N");
            var transaction = Path.Combine(Directory.CreateDirectory(Path.Combine(state,"transactions",id)).FullName,"transaction.json");
            File.WriteAllText(transaction, "{");
            service.CleanupInstalledPackages(runtime);
            Expect(File.Exists(old) && File.Exists(duplicate), edition + " a broken recovery record blocks cleanup");
            File.WriteAllText(transaction, JsonSerializer.Serialize(new {id,phase="steam"}));
            service.CleanupInstalledPackages(runtime);
            Expect(File.Exists(old) && File.Exists(duplicate), edition + " a pending transaction protects all cached installers");
            File.WriteAllText(transaction, JsonSerializer.Serialize(new {id,phase="complete"}));
            service.CleanupInstalledPackages(runtime, new CancellationToken(true));
            Expect(File.Exists(old) && File.Exists(duplicate), edition + " cancellation keeps all packages");
            using (var locked = new FileStream(busy,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                var result = service.CleanupInstalledPackages(runtime);
                Expect(result.Deferred == 1 && result.Removed == history.Length+2 &&
                    result.Bytes == (history.Length+2)*new FileInfo(current).Length &&
                    history.All(path=>!File.Exists(path) && !File.Exists(path+".sha256")),
                    edition + " removes every verified generation and accurately reports package bytes and busy files");
            }
            Expect(File.Exists(current) && !File.Exists(duplicate) && !File.Exists(duplicate+".sha256"),
                edition + " collapses a byte-identical fourth-zero alias to one usable current installer");
            Expect(!File.Exists(old) && !File.Exists(old+".sha256") && !File.Exists(orphan+".sha256") && !File.Exists(partial) &&
                File.Exists(busy) && File.Exists(busy+".sha256"),edition + " prunes completed older pairs and stale partials but skips a busy EXE");
            service.CleanupInstalledPackages(runtime + Path.DirectorySeparatorChar);
            Expect(!File.Exists(busy) && !File.Exists(busy+".sha256") && kept.All(File.Exists),
                edition + " retries on the installed runtime and keeps current, newer, foreign, manual and unverified files");
            service.CleanupInstalledPackages(runtime);
            Expect(kept.All(File.Exists),edition + " repeat cleanup is idempotent");
            Put(Path.GetFileName(duplicate),false);
            File.AppendAllText(duplicate, "different build");
            File.WriteAllText(duplicate+".sha256",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(duplicate))));
            service.CleanupInstalledPackages(runtime);
            Expect(File.Exists(duplicate) && File.Exists(current),edition + " leaves different builds of an equivalent version alone");
            Put(Path.GetFileName(duplicate),false);
            File.WriteAllText(Path.Combine(state,"installer-source.json"),JsonSerializer.Serialize(new {
                path=duplicate,sha256=File.ReadAllText(duplicate+".sha256"),buildId="fixture"
            }));
            service.CleanupInstalledPackages(runtime);
            Expect(File.Exists(duplicate) && File.Exists(duplicate+".sha256") && !File.Exists(current) && !File.Exists(current+".sha256"),
                edition + " prefers the registered repair source when deduplicating equivalent versions");
            var previous = Put(prefix+"-0.0.9.exe",false);
            var other = Path.Combine(state,"Downloads","same-file.exe");
            var linkedSum = Put(prefix+"-0.0.8.exe",false);
            var partialLink = Path.Combine(folder,prefix+"-0.0.7.exe.part");
            if (!CreateHardLinkW(other,previous,IntPtr.Zero) ||
                !CreateHardLinkW(other+".sha256",linkedSum+".sha256",IntPtr.Zero) ||
                !CreateHardLinkW(partialLink,other,IntPtr.Zero)) throw new IOException("hardlink fixture unavailable");
            service.CleanupInstalledPackages(runtime);
            Expect(new[] {previous,previous+".sha256",other,other+".sha256",linkedSum,linkedSum+".sha256",partialLink}.All(File.Exists),
                edition + " refuses hard-linked packages, checksums and partials");
            File.Delete(partialLink); File.Delete(other); File.Delete(other+".sha256");
            File.SetAttributes(previous,FileAttributes.ReadOnly);
            try {
                service.CleanupInstalledPackages(runtime);
                Expect(File.Exists(previous) && File.Exists(previous+".sha256") && !File.Exists(linkedSum),
                    edition + " a read-only file is preserved without blocking other verified packages");
            } finally { File.SetAttributes(previous,FileAttributes.Normal); }
            if (!lite) File.WriteAllText(record,JsonSerializer.Serialize(new {version="1.2.10",runtimeFolder=runtime}));
            using var restarted = new ReleaseUpdates(profile,"1.2.10",lite:lite,exitReminderRoot:state,buildId:"fixture");
            var retry = restarted.CleanupInstalledPackages(runtime);
            Expect(retry.Removed == 1 && retry.Deferred == 0 && !File.Exists(previous) && !File.Exists(previous+".sha256") &&
                File.Exists(duplicate) && File.Exists(duplicate+".sha256"),
                edition + " a fresh process retries deferred work using the historical installed manifest");
        }
    }
}
