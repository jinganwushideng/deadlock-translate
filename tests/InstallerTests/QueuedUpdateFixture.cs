using System.Text.Json;
using DeadlockTranslate;
using DeadlockTranslate.Setup;

internal static class QueuedUpdateFixture
{
    internal static async Task Run(Action<bool, string> check)
    {
        var hash = new string('a', 64);
        var request = new QueuedInstallRequest("0.0.0", hash, 123);
        var first = new[] { "--queued-update", request.PreviousVersion, hash, "123", "--wait-previous" };
        check(QueuedInstallRequest.Parse(first, 0) == request &&
            QueuedInstallRequest.Parse(["--owner", "current-test-user", ..first], 2) == request,
            "current and previous clients share the background installer entry point");
        foreach (var args in new string[][] {
            [..first, "--maintenance"], ["--resume", "choice", ..first],
            ["--queued-update", "0.0.0", "bad", "123"], ["--queued-update", "0.0.0", hash, "-1"] }) {
            try {
                QueuedInstallRequest.Parse(args, Array.IndexOf(args, "--queued-update"));
                throw new InvalidOperationException("unsafe queued arguments");
            } catch (ArgumentException) { check(true, "invalid or mixed queued invocation rejected"); }
        }

        const string state = "fixture-state";
        var steps = new List<string>();
        var mode = "";
        var attempts = 0;
        var restarted = false;
        var planNo = 0;
        string Edition() => BuildInfo.IsLite ? "lite" : "full";
        Task<JsonElement> Simulate(Dictionary<string, object?> data, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string action = (string)data["action"]!;
            steps.Add(action);
            if (!Equals(data["state"], state) || !Equals(data["mode"], "install") || !Equals(data["configureSteam"], false) ||
                !Equals(data["stopSteam"], false) || !Equals(data["queuePreviousVersion"], request.PreviousVersion) ||
                !Equals(data["reviewedRecordHash"], hash) ||
                new[] { "allowReadOnlyGameinfo", "allowRelated", "repairMissing", "renew", "preferTongpinChat", "disable" }.Any(data.ContainsKey))
                throw new InvalidOperationException("unexpected unattended consent");
            if (action == "inspect") return Task.FromResult(JsonSerializer.SerializeToElement(new {
                game = "fixture-game", runtime = "fixture-runtime", installed = true, installedVersion = request.PreviousVersion,
                pending = mode == "pending" ? new[] { "old" } : Array.Empty<string>()
            }));
            if (action == "plan") {
                if (mode == "restart" && planNo == 0) restarted = true;
                planNo++;
                if (mode == "busy-plan" && planNo == 1)
                    return Task.FromResult(JsonSerializer.SerializeToElement(new {
                        blocked = true, preflight = new[] { new { blocking = true, nativeError = 33 } }
                    }));
                if (mode == "incomplete") return Task.FromResult(JsonSerializer.SerializeToElement(new { blocked = false }));
                return Task.FromResult(JsonSerializer.SerializeToElement(new {
                    game = "fixture-game", runtime = mode == "moved" ? "somewhere-else" : "fixture-runtime",
                    installed = true, version = request.PreviousVersion, installedEdition = mode == "edition" ? "wrong" : Edition(),
                    blocked = mode == "denied", preflight = new[] { new { blocking = true, code = "access-denied" } },
                    needsReadOnlyConsent = mode == "readonly", needsRepair = mode == "repair",
                    needsGameRepair = mode == "game-vpk", gameRunning = mode == "playing",
                    certificate = new { ready = mode != "certificate" },
                    conflicts = mode == "conflict" ? new[] { "other-mod" } : Array.Empty<string>(),
                    reviewFingerprint = mode == "fingerprint" ? "" : "approved-" + planNo,
                    recordHash = mode == "changed" ? new string('b', 64) : hash
                }));
            }
            if (action != "apply" || !Equals(data["reviewFingerprint"], "approved-" + planNo))
                throw new InvalidOperationException("apply did not use the latest reviewed plan");
            attempts++;
            if ((mode == "late-restart" || mode == "unsafe-restart") && attempts == 1) {
                restarted = mode == "late-restart";
                throw new InstallStepException(JsonSerializer.SerializeToElement(new {
                    code = "game-restarted", stage = "update-commit",
                    rollback = mode == "unsafe-restart" ? new[] { "pending" } : Array.Empty<string>()
                }));
            }
            if ((mode == "busy" || mode == "rollback") && attempts == 1)
                throw new InstallStepException(JsonSerializer.SerializeToElement(new {
                    nativeError = 32, rollback = mode == "rollback" ? new[] { "check" } : Array.Empty<string>()
                }));
            return Task.FromResult(JsonSerializer.SerializeToElement(new {
                coreDone = mode != "core", complete = mode != "warning", pendingSteam = mode == "pending-steam"
            }));
        }
        async Task Execute(string scenario)
        {
            mode = scenario; attempts = planNo = 0; steps.Clear();
            bool Playing() { var value = restarted; restarted = false; return value; }
            await QueuedUpdate.Apply(request, state, Simulate, Playing, default);
        }
        await Execute("normal");
        check(steps.SequenceEqual(["inspect", "plan", "apply"]) && attempts == 1,
            "background install runs the normal inspection, review and apply once without touching Steam");
        foreach (string scenario in new[] { "pending", "incomplete", "denied", "readonly", "repair", "game-vpk",
            "certificate", "playing", "conflict", "fingerprint", "changed", "edition", "moved", "core", "warning", "pending-steam", "rollback", "unsafe-restart" }) {
            try { await Execute(scenario); throw new InvalidOperationException("unexpected silent success: " + scenario); }
            catch (IOException) {
                check(attempts == (scenario is "core" or "warning" or "pending-steam" or "rollback" or "unsafe-restart" ? 1 : 0),
                    "unsafe or failed install requires interactive recovery: " + scenario);
            }
        }
        await Execute("restart");
        check(planNo == 2 && attempts == 1, "after a restart a new plan is required before any write");
        await Execute("busy");
        check(attempts == 2 && steps.SequenceEqual(["inspect", "plan", "apply", "inspect", "plan", "apply"]),
            "retrying a transient sharing violation rechecks the entire plan");
        await Execute("busy-plan");
        check(attempts == 1 && steps.SequenceEqual(["inspect", "plan", "inspect", "plan", "apply"]),
            "a temporarily locked preflight file can recover without displaying the wizard");
        await Execute("late-restart");
        check(attempts == 2 && steps.SequenceEqual(["inspect", "plan", "apply", "inspect", "plan", "apply"]),
            "a restart seen only by the final update worker requires a fresh plan");
        using var cancelled = new CancellationTokenSource();
        steps.Clear();
        var waiting = QueuedUpdate.Apply(request, state, Simulate, () => true, cancelled.Token);
        cancelled.Cancel();
        try { await waiting; throw new InvalidOperationException("wait was not cancelled"); }
        catch (OperationCanceledException) { check(steps.Count == 0, "a running game prevents even the first inspection"); }
    }

    internal static async Task Cleanup(string temp, Action<bool,string> check)
    {
        var state = Directory.CreateDirectory(Path.Combine(temp,"cache-completion")).FullName;
        var runtime = Directory.CreateDirectory(Path.Combine(state,"runtime")).FullName;
        var cache = Directory.CreateDirectory(BuildInfo.IsLite ? Path.Combine(state,"lite","release-updates-lite")
            : Path.Combine(state,"release-updates")).FullName;
        var stem = ReleaseUpdates.InstallerStem(BuildInfo.IsLite);
        string Seed(string version) {
            var path = Path.Combine(cache,stem+"-"+version+".exe");
            File.WriteAllText(path, "MZ"+version);
            File.WriteAllText(path+".sha256",Package.Hash(path));
            return path;
        }
        var old = Seed("0.0.1");
        var current = Seed(InstallerVersion.Current);
        var future = Seed("99.0.0");
        var record = Path.Combine(state,"install-manifest.json");
        var edition = BuildInfo.IsLite ? "lite" : "full";
        File.WriteAllText(record,JsonSerializer.Serialize(new {version=InstallerVersion.Current,edition,runtimeFolder=runtime}));
        using var updates = InstallerCompletion.CreateUpdates(state);
        var audit = new InstallerAudit(persist:false);
        Task Finish(bool coreDone=true, bool complete=true, bool pendingSteam=false, bool cleanup=true, string? path=null) =>
            InstallerCompletion.Remember(state,audit,updates,
                JsonSerializer.SerializeToElement(new {coreDone,complete,pendingSteam,runtime=path ?? runtime}),cleanup);
        await Finish(coreDone:false);
        await Finish(complete:false);
        await Finish(pendingSteam:true);
        await Finish(cleanup:false);
        await Finish(path:state);
        check(File.Exists(old) && File.Exists(old+".sha256") && !audit.Export().Contains("update-cache-cleanup"),
            "no retirement on incomplete install, pending Steam, partial repair or runtime mismatch");
        using (var locked = File.Open(old,FileMode.Open,FileAccess.Read,FileShare.None))
            await Finish();
        check(File.Exists(old) && audit.Export().Contains("\"deferred\": 1"),"installer reports a busy cache without failing the update");
        await Finish();
        check(!File.Exists(old) && !File.Exists(old+".sha256") && File.Exists(current) && File.Exists(future),
            "completed installer retires the older cached pair and keeps the new baseline and pending download");
        var log = SupplementalLogs.InstallerSession(audit.Export());
        check(log.Contains("update-cache-cleanup") && log.Contains("\"removed\":1") && !log.Contains("cache-completion"),
            "cleanup diagnostics carry counters without private paths");
    }
}
