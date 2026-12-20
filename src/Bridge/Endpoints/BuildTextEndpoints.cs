using System.Text.Json;
using System.Security.Cryptography;

namespace DeadlockTranslate;

internal static class BuildTextEndpoints
{
    internal static void MapBuildTextEndpoints(
        this WebApplication app,
        BridgeSession session,
        ConfigStore config,
        Terms terms,
        Translators translators,
        SemaphoreSlim buildTextSlot,
        BuildTextCache? buildTextCache,
        BuildTextJobs? buildTextJobs,
        BuildSourceCapture? buildSourceCapture,
        LocalBuildCatalog? localBuilds,
        DiagnosticLog audit)
    {
        // Separate from the chat queue so a build description cannot delay chat polling.
        if (BuildInfo.IsLite) return;
        var processor = new BuildTextProcessor(config, terms, translators, audit, buildTextSlot,
            buildTextCache!, buildTextJobs!, buildSourceCapture!, localBuilds!);

        app.MapGet("/build-text/{key}", (string key) =>
        {
            if (!session.ValidKey(key)) return Results.NotFound();
            return Results.Content(BuildTextBridge.Page, "text/html; charset=utf-8");
        });
        app.MapPost("/build-text/{key}", async (string key, BuildTextRequest input, HttpContext ctx) =>
        {
            if (!session.ValidKey(key) || ctx.Request.Headers.Origin != session.Origin(ctx)) return Results.Unauthorized();
            if (input.Job is not null && (input.Job.Length != 32 || !input.Job.All(Uri.IsHexDigit))) return Results.BadRequest();
            var revision = config.Snapshot().Revision + ":" + terms.Revision;
            if (input.Action == "source-prepare")
            {
                if (!config.Current.Enabled || input.Build is not { Length: > 0 and <= 1000 }) return Results.BadRequest();
                if (input.Groups is { Length: > 96 } || input.Groups?.Any(group => group?.Name is null or { Length: > 6000 } || group.Note is null or { Length: > 6000 }) == true ||
                    input.Groups?.Sum(group => group.Name.Length + group.Note.Length) > 48000 || input.Description?.Length > 6000)
                    return Results.BadRequest();
                if (!string.IsNullOrEmpty(input.Revision) && input.Revision != revision) return Results.Json(new { id = input.Id, revision, error = "settings-changed" });
                try
                {
                    if (input.BuildId is > 0 && input.BuildVersion is > 0)
                    {
                        var found = await localBuilds!.Find(input.Build, input.BuildId, input.Groups ?? [], ctx.RequestAborted, input.Description ?? "");
                        if (found.Build is LocalHeroBuild cached && cached.Version == input.BuildVersion && cached.Name.Trim().Equals(input.Build.Trim(), StringComparison.Ordinal))
                            return Results.Json(new { id = input.Id, revision, capture = buildSourceCapture!.AcceptLocal(cached) });
                    }
                    var capture = await buildSourceCapture!.Prepare(input.Build, input.BuildId, input.BuildVersion);
                    return Results.Json(new { id = input.Id, revision, capture });
                }
                catch (InvalidOperationException) { return Results.Json(new { id = input.Id, revision, error = "clipboard-busy" }); }
            }
            if (input.Action == "source-read" && input.Source is { Length: 32 } token && token.All(Uri.IsHexDigit))
                return Results.Json(new { id = input.Id, revision, capture = await buildSourceCapture!.Read(token) });
            if (input.Job is string jobKey && input.Action is "poll" or "cancel")
            {
                if (!string.IsNullOrEmpty(input.Revision) && input.Revision != revision)
                    return Results.Json(new { id = input.Id, revision, error = "settings-changed" });
                var job = buildTextJobs!.Find(jobKey, revision);
                if (input.Action == "cancel") job?.Cancel();
                return Results.Json(job?.Snapshot(input.Cursor, input.Id) ?? new { id = input.Id, revision, error = "job-missing" });
            }
            var completeSourceStart = input.Action == "start" && input.LoadPlan && input.Source is { Length: 64 };
            if (input.Texts is not { Length: <= 512 } || input.Texts.Length == 0 && !completeSourceStart || (input.Action != "list" && input.Texts.Length > 96) ||
                (!input.CacheOnly && !input.LoadPlan && input.Action != "list" && input.Texts.Length > 12) ||
                input.Texts.Any(text => text == null || text.Length > 6000) ||
                input.Texts.Sum(text => text.Length) > (input.Action == "list" ? 512000 : input.CacheOnly || input.LoadPlan ? 48000 : 6000) || input.Context?.Length > 12000 || input.Build?.Length > 1000 ||
                input.Fingerprint is not null and not { Length: 64 } || input.Fingerprint?.All(Uri.IsHexDigit) == false ||
                input.Groups is { Length: > 96 } || input.Groups?.Any(group => group?.Name is null or { Length: > 6000 } || group.Note is null or { Length: > 6000 }) == true ||
                input.Groups?.Sum(group => group.Name.Length + group.Note.Length) > 48000 || input.Description?.Length > 6000)
                return Results.BadRequest();
            if (input.Action == "start" && input.Job is string newKey && input.LoadPlan)
            {
                if (string.IsNullOrWhiteSpace(input.Build)) return Results.BadRequest();
                if (!config.Current.Enabled || !string.IsNullOrEmpty(input.Revision) && input.Revision != revision)
                    return Results.Json(new { id = input.Id, revision, error = "settings-changed" });
                var source = input.Source != null ? buildSourceCapture!.Find(input.Source) : null;
                if (input.Source != null && source == null) return Results.Json(new { id = input.Id, revision, error = "source-expired" });
                if (input.Automatic && source != null && BuildTextJobs.IsChinesePlan(source)) return Results.Json(new { id = input.Id, revision, error = "chinese-plan" });
                var accepted = buildTextJobs!.Start(newKey, revision, job => processor.RunBuildJob(input, job, source),
                    source == null ? null : source.Fingerprint + ":" + revision);
                return Results.Json(new { id = input.Id, revision, accepted, error = accepted ? null : "busy" });
            }
            if (input.Action == "list" && input.Job is string listKey)
            {
                if (!config.Current.Enabled || input.Revision != revision) return Results.Json(new { id = input.Id, revision, error = "settings-changed" });
                var identity = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input.Texts))) + ":" + revision;
                return Results.Json(new { id = input.Id, revision, accepted = buildTextJobs!.Start(listKey, revision, job => processor.RunBuildJob(input, job), identity, 1) });
            }
            if (input.Action == "note" && input.Job is string noteKey && input.ParentJob is string parentKey && input.Texts.Length == 1)
            {
                if (!config.Current.Enabled || input.Revision != revision) return Results.Json(new { id = input.Id, revision, error = "settings-changed" });
                var parent = buildTextJobs!.Find(parentKey, revision)?.Plan;
                if (parent == null) return Results.Json(new { id = input.Id, revision, error = "job-missing" });
                var accepted = buildTextJobs!.Start(noteKey, revision, job => processor.RunBuildJob(input, job, null, parent));
                return Results.Json(new { id = input.Id, revision, accepted, error = accepted ? null : "busy" });
            }
            return await processor.RunBuildRequest(input, ctx.RequestAborted);
        });
    }
}
