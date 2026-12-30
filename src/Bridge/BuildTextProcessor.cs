using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace DeadlockTranslate;

internal sealed class BuildTextProcessor(
    ConfigStore config,
    Terms terms,
    Translators translators,
    DiagnosticLog audit,
    SemaphoreSlim buildTextSlot,
    BuildTextCache buildTextCache,
    BuildTextJobs buildTextJobs,
    BuildSourceCapture buildSourceCapture,
    LocalBuildCatalog localBuilds)
{
    internal async Task RunBuildJob(BuildTextRequest input, BuildTextJobs.Job job, LocalHeroBuild? source = null, BuildJobPlan? parent = null)
    {
        using var expense = translators.Spend.Begin("build");
        var token = job.WorkToken;
        async Task<JsonElement> Execute(BuildTextRequest request, BuildSourceField[]? fields = null, bool protectNames = false)
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var result = await RunBuildRequest(request with { Revision = job.Revision }, token, fields, protectNames);
                var json = JsonSerializer.SerializeToElement((result as IValueHttpResult)?.Value, ConfigStore.Json);
                if (json.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid build response");
                if (!json.TryGetProperty("error", out var error) || error.GetString() != "busy" || attempt == 79) return json;
                await Task.Delay(TimeSpan.FromMilliseconds(750), token);
            }
        }
        BuildJobPlan? plan = null;
        if (parent != null)
            plan = parent with { Texts = input.Texts, Groups = null };
        else if (source != null)
            plan = new(source.Name, BuildTextJobs.PrioritizeSource(source, input.Texts), source.Groups, source.Fingerprint, false, source.Fields, true);
        else if (input.Action == "list")
        {
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input.Texts)));
            plan = new("Build browser list", input.Texts.Distinct(StringComparer.Ordinal).ToArray(), null, fingerprint, true);
        }
        else
        {
            var lookup = await Execute(input);
            if (lookup.TryGetProperty("planStatus", out var status) && status.GetString() is "not-found" or "mismatch" or "cache-changing")
            {
                await Task.Delay(600, token);
                lookup = await Execute(input);
            }
            if (lookup.TryGetProperty("error", out var lookupError))
            {
                job.Fail(lookupError.GetString() ?? "unavailable");
                return;
            }
            if (lookup.TryGetProperty("plan", out var stored) && stored.ValueKind == JsonValueKind.Object)
            {
                var title = stored.GetProperty("name").GetString()!;
                var full = stored.GetProperty("texts").Deserialize<string[]>(ConfigStore.Json)!;
                var visible = new HashSet<string>(input.Texts, StringComparer.Ordinal);
                var extra = input.Texts.Where(text => !full.Contains(text, StringComparer.Ordinal) && LocalBuildCatalog.Canonical(text) != LocalBuildCatalog.Canonical(title));
                var ordered = full.Where(visible.Contains).Concat(extra).Concat(full.Where(text => !visible.Contains(text))).Prepend(title).Distinct(StringComparer.Ordinal).ToArray();
                plan = new(title, ordered, stored.GetProperty("groups").Deserialize<BuildVisibleGroup[]>(ConfigStore.Json), stored.GetProperty("fingerprint").GetString()!, false);
            }
            else if (lookup.TryGetProperty("fallback", out var fallback) && fallback.GetString() is string fingerprint)
            {
                plan = new(input.Build!, input.Texts.Distinct(StringComparer.Ordinal).ToArray(), null, fingerprint, true);
            }
        }
        if (plan == null)
        {
            job.Fail("unavailable");
            return;
        }
        job.SetPlan(plan);
        var context = string.Join('\n', parent?.Texts ?? plan.Texts);
        var contextChars = config.Current.BuildTextContextChars;
        if (context.Length > contextChars) context = context[..contextChars];
        var request = input with
        {
            LoadPlan = false,
            Build = plan.Name[..Math.Min(1000, plan.Name.Length)],
            Fingerprint = plan.Fingerprint,
            Groups = null,
            Description = null,
            Context = null,
            IncludeSnapshot = false
        };
        if (source != null)
            request = request with
            {
                Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("source-v2:" + LocalBuildCatalog.LocateCurrentCache() + ":" + source.Id + ":" + source.Hero + (buildSourceCapture.NeedsCacheRefresh(source) ? ":title-checked-v3" : ""))))
            };
        else if (input.Action == "list")
            request = request with { Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("browser-titles-v2"))) };
        var missing = new List<string>();
        var refine = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        foreach (var batch in BuildTextJobs.Batches(plan.Texts, 48, 10000))
        {
            var cached = await Execute(request with { Texts = batch, CacheOnly = true }, plan.Fields);
            if (cached.TryGetProperty("error", out var error))
            {
                job.Fail(error.GetString() ?? "unavailable");
                return;
            }
            job.Apply(batch, cached, false);
            var values = cached.GetProperty("translations");
            for (var i = 0; i < batch.Length; i++) if (values[i].ValueKind == JsonValueKind.Null) missing.Add(batch[i]);
            foreach (var index in cached.GetProperty("refineIndices").EnumerateArray()) refine.TryAdd(batch[index.GetInt32()], 0);
        }
        async Task TranslateBatch(string[] batch, bool refining, int attempt = 0)
        {
            await buildTextJobs.WaitTurn(job, token);
            var translated = await Execute(request with { Texts = batch, CacheOnly = false, Refine = refining, Context = context }, plan.Fields, protectNames: attempt > 0);
            token.ThrowIfCancellationRequested();
            if (translated.TryGetProperty("error", out var error))
            {
                var code = error.GetString();
                if (code is "settings-changed" or "disabled" or "busy")
                {
                    job.Fail(code);
                    job.Cancel();
                    return;
                }
                if (code is "batch-incomplete" or "timeout" && batch.Length > 1 && attempt < 2)
                {
                    var middle = batch.Length / 2;
                    await TranslateBatch(batch[..middle], refining, attempt + 1);
                    if (!job.HasError) await TranslateBatch(batch[middle..], refining, attempt + 1);
                }
                else job.FailedFields(batch.Length);
                return;
            }
            job.Apply(batch, translated, refining);
            var missingFields = batch.Where((_, index) => translated.GetProperty("translations")[index].ValueKind == JsonValueKind.Null).ToArray();
            if (missingFields.Length > 0)
            {
                if (attempt < 2) await TranslateBatch(missingFields, refining, attempt + 1);
                else job.FailedFields(missingFields.Length);
            }
            if (!refining && translated.GetProperty("refine").GetBoolean()) foreach (var text in batch) refine.TryAdd(text, 0);
        }
        if (missing.Count > 0 || refine.Count > 0) job.BeginTranslation();
        await BuildTextJobs.RunBatches(BuildTextJobs.Batches(missing, 12, 3500), batch => TranslateBatch(batch, false), () => job.HasError, token);
        if (job.HasError) return;
        await BuildTextJobs.RunBatches(BuildTextJobs.Batches(refine.Keys, 12, 3500), batch => TranslateBatch(batch, true), () => job.HasError, token);
        if (!job.HasError && missing.Count == 0 && refine.Count == 0 && config.Current.BuildTextMode is "quality" or "hybrid")
            expense.CompletedWithoutCharge();
    }

    internal async Task<IResult> RunBuildRequest(BuildTextRequest input, CancellationToken requestAborted, BuildSourceField[]? promptFields = null, bool protectNames = false)
    {
        var (settings, configRevision) = config.Snapshot();
        var termRevision = terms.Revision;
        var glossary = terms.Fingerprint + (config.UseModelOnly(settings) ? ":" + MessageLexicon.Hash + ":" + MessageLexicon.State : "");
        var revision = configRevision + ":" + termRevision;
        IResult ReplyError(string error) => Results.Json(new { id = input.Id, revision, error });
        if (!settings.Enabled) return ReplyError("disabled");
        if (!string.IsNullOrEmpty(input.Revision) && input.Revision != revision) return ReplyError("settings-changed");
        var holdsSlot = !input.LoadPlan && !input.CacheOnly;
        if (holdsSlot && !buildTextSlot.Wait(0)) return ReplyError("busy");
        var batchTimer = Stopwatch.StartNew();
        var completedBatch = false;
        var localFields = 0;
        try
        {
            if (input.LoadPlan)
            {
                if (string.IsNullOrWhiteSpace(input.Build)) return Results.BadRequest();
                var selection = await localBuilds.Find(input.Build, input.BuildId, input.Groups ?? [], requestAborted, input.Description ?? "");
                completedBatch = selection.Build != null;
                localFields = selection.Build?.Texts.Length ?? 0;
                var fallback = input.Groups != null
                    ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { input.Build, input.BuildId, input.Description, input.Groups, input.Texts })))
                    : null;
                var plan = selection.Build;
                return Results.Json(new
                {
                    id = input.Id,
                    revision,
                    planStatus = selection.Status,
                    fallback,
                    plan = plan == null
                        ? null
                        : new
                        {
                            id = plan.Id,
                            hero = plan.Hero,
                            version = plan.Version,
                            name = plan.Name,
                            texts = plan.Texts,
                            groups = plan.Groups,
                            fingerprint = plan.Fingerprint
                        }
                });
            }
            var profile = BuildTextProfile.Resolve(settings);
            var useChineseRanks = TranslationLanguages.Incoming(profile.Fast).ChineseGlossary;
            var quality = profile.Mode == "quality" || (profile.Mode == "hybrid" && input.Refine);
            var context = input.Context ?? "";
            if (context.Length > settings.BuildTextContextChars) context = context[..settings.BuildTextContextChars];
            var scope = (input.Fingerprint is string fingerprint ? "scheme:" + fingerprint.ToUpperInvariant() : BuildTextCache.Scope(input.Build ?? "", context)) + ":" + settings.BuildTextContextChars;
            var fastPlan = BuildTextCache.PlanKey(scope, profile, false, glossary);
            var qualityPlan = BuildTextCache.PlanKey(scope, profile, true, glossary);
            var legacyContext = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context)));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(quality ? settings.LlmTimeoutSeconds : settings.FastTimeoutSeconds));
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var misses = new List<(string Text, string Key)>();
            var refineTexts = new HashSet<string>(StringComparer.Ordinal);
            var cacheHits = 0;
            var localHits = 0;
            var migrated = false;
            bool NormalizeCachedRank(string text, string key, ref string? value)
            {
                if (!useChineseRanks || value is null) return true;
                if (!BuildRankNames.TryNormalize(text, value, out var localized)) return false;
                if (localized != value)
                {
                    value = localized;
                    buildTextCache.Store(key, localized);
                    migrated = true;
                }
                return true;
            }
            bool ReadCached(string text, bool refined, out string? value)
            {
                var isTitle = BuildTextLanguage.FieldKind(text, input.Build, promptFields, input.Action == "list") == "title";
                var key = BuildTextCache.Key(text, profile, refined, glossary, refined ? scope : null, isTitle);
                if (buildTextCache.TryGet(key, out value))
                {
                    if (!NormalizeCachedRank(text, key, ref value)) return false;
                    migrated |= buildTextCache.Remember(refined ? qualityPlan : fastPlan, text, key);
                    return true;
                }
                // Old cache entries have no source metadata. Reuse them when the
                // original context still matches, then add the stable namespace.
                if (isTitle || !refined || input.Fingerprint != null || !buildTextCache.TryGet(BuildTextCache.Key(text, profile, true, glossary, legacyContext), out value) ||
                    !NormalizeCachedRank(text, key, ref value))
                    return false;
                buildTextCache.Store(key, value!);
                buildTextCache.Remember(qualityPlan, text, key);
                migrated = true;
                return true;
            }
            foreach (var text in input.Texts.Select(text => text.Trim()).Distinct(StringComparer.Ordinal))
            {
                if (!text.Any(char.IsLetter))
                {
                    values[text] = "";
                    continue;
                }
                var kind = BuildTextLanguage.FieldKind(text, input.Build, promptFields, input.Action == "list");
                if (useChineseRanks)
                {
                    if (BuildRankNames.TryExact(text, out var rank))
                    {
                        values[text] = rank;
                        localHits++;
                        continue;
                    }
                    if (kind == "item-note" && BuildTextLanguage.TryItemStats(text, out var stats))
                    {
                        values[text] = stats;
                        localHits++;
                        continue;
                    }
                    if ((kind is "group-name" or "text") && BuildTextLanguage.TryLabel(text, out var label))
                    {
                        var prepared = terms.Prepare(text, profile.Fast.BilingualNames);
                        if (prepared.Map.Count == 0 && !prepared.Hints.Any(hint => hint.Source.Equals(text, StringComparison.OrdinalIgnoreCase)))
                        {
                            values[text] = label;
                            localHits++;
                            continue;
                        }
                    }
                }
                var isTitle = kind == "title";
                var cacheKey = BuildTextCache.Key(text, profile, quality, glossary, quality ? scope : null, isTitle);
                if (profile.Mode == "hybrid" && !quality)
                {
                    if (ReadCached(text, true, out var refined))
                    {
                        values[text] = refined!;
                        cacheHits++;
                        continue;
                    }
                    refineTexts.Add(text);
                }
                if (ReadCached(text, quality, out var cached))
                {
                    values[text] = cached!;
                    cacheHits++;
                }
                else misses.Add((text, cacheKey));
            }
            var hasLlm = config.Secret("llm").Length > 0;
            if (input.CacheOnly)
            {
                if (migrated) buildTextCache.Flush();
                completedBatch = true;
                var snapshot = new Dictionary<string, BuildTextCached>(StringComparer.Ordinal);
                void AddSnapshot(string plan, bool refine)
                {
                    foreach (var (text, value) in buildTextCache.Snapshot(plan))
                    {
                        if (!useChineseRanks)
                            snapshot[text] = new(value, refine);
                        else if (BuildRankNames.TryNormalize(text, value, out var localized)) snapshot[text] = new(localized, refine);
                    }
                }
                if (input.IncludeSnapshot && profile.Mode != "quality")
                    AddSnapshot(fastPlan, profile.Mode == "hybrid" && hasLlm);
                if (input.IncludeSnapshot && profile.Mode != "fast")
                    AddSnapshot(qualityPlan, false);
                return Results.Json(new
                {
                    id = input.Id,
                    revision,
                    translations = input.Texts.Select(text => values.TryGetValue(text.Trim(), out var value) ? value : null).ToArray(),
                    cacheHits,
                    localHits,
                    translated = 0,
                    refine = false,
                    snapshot,
                    refineIndices = input.Texts.Select((text, index) => (text, index))
                        .Where(item => hasLlm && values.ContainsKey(item.text.Trim()) && refineTexts.Contains(item.text.Trim())).Select(item => item.index).ToArray()
                });
            }
            if (misses.Count != 0)
            {
                var source = misses.Select(item => item.Text).ToArray();
                var partial = quality && (input.Action is "start" or "list" or "note");
                var results = quality
                    ? await translators.TranslateBuildQuality(source, context, profile, timeout.Token, partial, input.Build, promptFields, input.Action == "list", protectNames)
                    : await translators.TranslateBuildFast(source, profile.Fast, timeout.Token);
                var latest = config.Snapshot().Revision + ":" + terms.Revision;
                if (latest != revision) return Results.Json(new { id = input.Id, revision = latest, error = "settings-changed" });
                if (results.Length != source.Length || !partial && results.Any(string.IsNullOrWhiteSpace))
                    return ReplyError(input.Action is "start" or "note" ? "batch-incomplete" : "unavailable");
                for (var i = 0; i < results.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(results[i])) continue;
                    var value = results[i].Trim();
                    if (useChineseRanks)
                    {
                        if (!BuildRankNames.TryNormalize(source[i], value, out var localized)) continue;
                        value = localized;
                    }
                    values[source[i]] = value == source[i] ? "" : value;
                    buildTextCache.Store(misses[i].Key, values[source[i]]);
                    buildTextCache.Remember(quality ? qualityPlan : fastPlan, source[i], misses[i].Key);
                }
                buildTextCache.Flush();
            }
            else if (migrated)
            {
                buildTextCache.Flush();
            }
            completedBatch = true;
            return Results.Json(new
            {
                id = input.Id,
                revision,
                translations = input.Texts.Select(text => values.GetValueOrDefault(text.Trim())).ToArray(),
                cacheHits,
                localHits,
                translated = misses.Count(item => values.ContainsKey(item.Text)),
                refine = refineTexts.Count > 0 && hasLlm
            });
        }
        catch (FastProviderBusyException) { return ReplyError("busy"); }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex switch
            {
                OperationCanceledException => LogReason.Timeout,
                TranslationOutputException output => output.Reason,
                ProviderRequestException provider => provider.Reason,
                HttpRequestException => LogReason.Network,
                JsonException or InvalidDataException => LogReason.InvalidData,
                _ => LogReason.Other
            };
            audit.Record("translation", LogKind.TranslationFailed, new(Reason: reason, Stage: "build-translate", Count: input.Texts.Length));
            return ReplyError(ex is OperationCanceledException
                ? "timeout"
                : input.Action is "start" or "list" or "note" && ex is (InvalidDataException or JsonException or TranslationOutputException) ? "batch-incomplete" : "unavailable");
        }
        finally
        {
            audit.Record("translation", LogKind.TranslationTiming, new(
                Stage: input.LoadPlan ? "build-local" : input.CacheOnly ? "build-cache" : "build-translate",
                Count: input.LoadPlan ? localFields : input.Texts.Length,
                ElapsedMs: batchTimer.Elapsed.TotalMilliseconds,
                Flag: completedBatch));
            if (holdsSlot) buildTextSlot.Release();
        }
    }
}
