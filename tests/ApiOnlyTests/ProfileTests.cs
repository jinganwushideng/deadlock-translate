using System.Text.Json;
using DeadlockTranslate;

internal static class ProfileTests
{
    internal static async Task Run(string root, Action<bool, string> check)
    {
        var folder = Path.Combine(root, "profile");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "settings.json");
        const string old = """
            {"incomingScope":"all_players","mode":"hybrid","fastProvider":"azure","outgoingMode":"auto",
             "outgoingFallbackFast":true,"buildTextMode":"fast","outgoingHotkey":"LAlt+Space",
             "llmIndependentProfiles":true,"outgoingThinking":true,"incomingThinking":true}
            """;
        File.WriteAllText(path, old);
        var config = new ConfigStore(folder);
        var original = config.Current;
        check(File.ReadAllText(path) == old && !config.ApiOnly && original.OutgoingHotkey == "LAlt+Space"
            && !original.CodexEnabled, "older settings stay intact on first load");
        check(ReferenceEquals(original, config.Current) && original.Mode == "hybrid", "immutable standard snapshot");
        var revision = config.Snapshot().Revision;
        config.Save(original with { ModelOnly = true, CodexEnabled = true, OutgoingHotkey = "Enter" }, revision);
        var active = config.Current;
        check(config.ApiOnly && active.ModelOnly && active.Mode == "quality" && active.OutgoingMode == "quality"
            && active.BuildTextMode == "quality" && !active.OutgoingFallbackFast, "model-only applies to every translation route");
        check(active.IncomingThinking == true && active.OutgoingThinking == true, "stored thinking preferences kept");
        check(config.Snapshot().Revision != revision && ReferenceEquals(active, config.Snapshot().Settings), "new revision");
        try { config.Save(original, revision); throw new Exception("stale save accepted"); }
        catch (ConfigConflictException) { check(config.ApiOnly, "stale edits cannot turn off model-only"); }
        var saved = JsonSerializer.SerializeToElement(config.Public(), ConfigStore.Json).GetProperty("settings").Deserialize<Settings>(ConfigStore.Json)!;
        check(saved.ModelOnly && saved.Mode == "hybrid" && saved.OutgoingMode == "auto" && saved.OutgoingFallbackFast
            && saved.BuildTextMode == "fast" && saved.FastProvider == "azure", "edit form preserves standard preferences");
        var reopened = new ConfigStore(folder);
        check(reopened.ApiOnly && reopened.Current.Mode == "quality", "model-only survives restart");

        using var handler = new CountingHandler();
        using var http = new HttpClient(new ModelTranslationTransport(handler, config));
        const string probe = "https://www.bing.com/test";
        try { await http.GetAsync(probe); throw new Exception("paid profile leaked to MT"); }
        catch (InvalidOperationException) { check(handler.Calls == 0, "live policy blocks MT requests"); }
        config.Save(saved with { ModelOnly = false, OutgoingHotkey = "LAlt+Space", CodexEnabled = false });
        var restored = new ConfigStore(folder).Current;
        check(!config.ApiOnly && restored.Mode == original.Mode && restored.FastProvider == original.FastProvider
            && restored.OutgoingMode == original.OutgoingMode && restored.OutgoingFallbackFast
            && restored.BuildTextMode == original.BuildTextMode, "switching back restores legacy settings");
        using var result = await http.GetAsync(probe);
        check(result.IsSuccessStatusCode && handler.Calls == 1, "transport follows saved switch without restart");
        check(config.Routes(active).Mode == "quality" && !config.Routes(active).OutgoingFallbackFast,
            "queued model-only tasks cannot acquire a free fallback");
        var terms = new Terms(folder, Path.Combine(folder, "no-client-data.json"), config);
        using var routes = new Translators(config, terms, http);
        async Task Rejected(Func<Task> request, string label)
        {
            try { await request(); throw new Exception("model-only snapshot entered standard translation"); }
            catch (InvalidOperationException ex) when (ex.Message == ConfigStore.DisabledTranslator)
            {
                check(handler.Calls == 1, label);
            }
        }
        await Rejected(() => routes.Fast("hold here", active, default), "queued model-only receive rejects MT after switch");
        await Rejected(() => routes.TranslateOutgoing("守住这里", active, true, default), "queued model-only send rejects MT after switch");
        await Rejected(() => routes.TranslateBuildFast(["sample"], active, default), "queued model-only build rejects MT after switch");
        foreach (string invalid in new[] { "--model", "-c", "foo bar", "foo\n", "..\\codex.cmd", "\"bad\"", "a|dir", new string('a', 101) })
        {
            try { config.Save(original with { CodexModel = invalid }); throw new Exception("invalid model accepted"); }
            catch (ArgumentException) { }
        }
        check(!LocalCodex.ValidModel(null), "reject null model");
        check(!LocalCodex.Arguments("").Contains("-m"), "CLI uses native model default");
        var args = LocalCodex.Arguments("example/test:1.0").ToArray();
        check(args[^1] == "-" && args[^2] == "example/test:1.0" && args[^3] == "-m" && args.Contains("read-only")
            && args.Contains("--ephemeral") && args.Contains("--ignore-user-config") && args.Contains("--no-subagents"),
            "CLI receives only validated model and fixed switches");
        foreach (var feature in new[] { "shell_tool", "apps", "plugins", "view_image", "image_generation", "goals", "hooks" })
            check(args.Zip(args.Skip(1)).Any(pair => pair == ("-c", $"features.{feature}=false")),
                  "CLI translation disables " + feature);
        check(args.Contains("web_search=\"disabled\""), "CLI translation disables web search");
        string exe = Path.Combine(folder, "bin", "codex.exe");
        check(LocalCodex.FindExecutable([".", @"\\server\bin", "relative", Path.Combine(folder, "bin")],
                p => p == exe || !Path.IsPathFullyQualified(p) || p.StartsWith('\\')) == exe, "ignore relative and UNC program candidates");
        check(LocalCodex.FindExecutable([folder], p => p.EndsWith(".cmd") || p.EndsWith(".ps1")) == null, "no shell wrappers");
        check(LocalCodex.FindExecutable([folder], p => p.Contains("node_modules") && p.EndsWith(@"bin\codex.exe")) != null,
            "discover npm native package");
        var lite = LiteProfile.Constrain(new Settings());
        check(!lite.ModelOnly && !lite.CodexEnabled && lite.Mode == "fast" && lite.OutgoingMode == "fast",
            "Lite defaults remain unchanged");
        check(LiteProfile.Constrain(saved).ModelOnly, "Lite respects explicit model-only");
    }
    private sealed class CountingHandler : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }
}
