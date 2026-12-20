using DeadlockTranslate;

internal static class ReceiveHistoryTests
{
    internal static void Run()
    {
        var actual = new ReceiveHistory();
        var expected = new Dictionary<string, JobState>(StringComparer.Ordinal);
        void Add(string id, long created, bool done)
        {
            var job = new JobState(new(id, "fixture"), created);
            job.View = job.View with { Done = done };
            actual.Add(job);
            expected.Add(id, job);
        }

        void Check(long now, string[] ids, Incoming[] inputs)
        {
            // Reference algorithm from JobEngine.Exchange before the polling optimization.
            foreach (var key in expected.Where(p => p.Value.View.Done && now - p.Value.Created > 120_000)
                                        .Select(p => p.Key).ToArray())
                expected.Remove(key);
            while (expected.Count > 500)
            {
                var key = expected.FirstOrDefault(p => p.Value.View.Done).Key;
                if (key == null) break;
                expected.Remove(key);
            }
            var rows = ids.Concat(inputs.Select(i => i.Id)).Distinct().Where(expected.ContainsKey)
                          .Select(id => expected[id].View);
            actual.Prune(now);
            if (expected.Count != actual.Count || !actual.Read(ids, inputs).SequenceEqual(rows)
                || expected.Keys.Any(id => !actual.Contains(id)))
                throw new Exception($"History mismatch at {now} ms.");
        }

        Add("held", 0, false);
        Add("ready", 0, true);
        Check(120_000, ["held", "held", "absent"], [new("ready", "test"), new("held", "test")]);
        Check(120_001, ["ready"], []);
        expected["held"].View = expected["held"].View with { Done = true };
        Check(120_001, ["held"], []);

        for (var i = 0; i < 503; i++) Add($"p{i}", 200_000 + i, false);
        Check(201_000, [], []);
        foreach (var job in expected.Values.Skip(1)) job.View = job.View with { Done = true };
        Check(202_000, ["p0", "p1", "p2", "p3", "p4"], []);

        var random = new Random(20261220);
        var keys = Enumerable.Range(0, 900).Select(i => $"m{i}").ToArray();
        string Pick() => keys[random.Next(keys.Length)];
        long time = 0;
        for (var step = 0; step < 4_000; step++)
        {
            if (step % 800 == 0)
            {
                actual.Clear();
                expected.Clear();
                time = 0;
            }
            time += random.Next(500);
            var inputs = Enumerable.Range(0, random.Next(17)).Select(_ => new Incoming(Pick(), "fixture")).ToArray();
            foreach (var input in inputs)
                if (!expected.ContainsKey(input.Id)) Add(input.Id, time, random.Next(6) != 0);
            for (var i = 0; i < 12; i++)
                if (expected.TryGetValue(Pick(), out var job)) job.View = job.View with { Done = true };
            Check(time, Enumerable.Range(0, random.Next(65)).Select(_ => Pick()).ToArray(), inputs);
        }
        Console.WriteLine("PASS receive history deadlines, capacity, ordering and 4000 differential batches");
    }
}
