using DeadlockTranslate;

internal static class RecentHistoryTests
{
    public static async Task RunAsync(string folder)
    {
        var config = new ConfigStore(Path.Combine(folder, "history"));
        config.Save(config.Current with
        {
            OutgoingEnabled = true, OutgoingFallbackFast = false, OutgoingMode = "quality",
            OutgoingSplitLong = true, OutgoingQueueLimit = 12, OutgoingConcurrency = 2
        });
        await using var sender = new OutgoingService(config, (text, _, _, _) =>
            text == "fail-50" ? Task.FromException<string>(new InvalidOperationException("fixture"))
                : Task.FromResult(text == "multipart" ? new string('a', 134) : "Back up"));
        foreach (var scenario in new[] { "successful", "one-failed", "pending" })
        {
            bool pending = scenario == "pending";
            for (int i = 1; i <= 100; i++)
            {
                bool failed = scenario == "one-failed" && i == 50;
                bool hold = pending && i == 1;
                string id = $"send-{i}";
                string text = failed ? "fail-50" : hold ? "multipart" : $"line-{i}";
                sender.Exchange(scenario, [new(id, text, hold ? "all" : "team")], []);
                for (int poll = 0; poll < 500; poll++)
                {
                    var job = sender.Recent.SingleOrDefault(j => j.Id == id);
                    if (job?.State is "failed" or "ready") break;
                    await Task.Delay(3);
                }
                var current = sender.Recent.SingleOrDefault(j => j.Id == id);
                if (current == null || current.State != (failed ? "failed" : "ready"))
                    throw new Exception($"Unexpected state at {scenario} {i}: {current?.State}");
                if (!failed && !hold) sender.Exchange(scenario, [], [id]);
                int oldest = Math.Max(1, i - 47 + (pending ? 1 : 0));
                var expected = Enumerable.Range(1, i).Where(n => (n == 1 && pending) || n >= oldest)
                    .Select(n => $"send-{n}");
                if (!sender.Recent.Select(j => j.Id).SequenceEqual(expected))
                    throw new Exception($"Recent history lost the wrong task at {scenario} #{i}.");
                if (scenario == "one-failed" && i >= 50 && i < 98 &&
                    sender.Recent.Single(j => j.Id == "send-50").Original != "fail-50")
                    throw new Exception("Recent failed draft not preserved");
            }
            if (pending)
            {
                var head = sender.Recent.First();
                if (head.PartCount < 2) throw new Exception("Expected a multipart fixture");
                for (int part = 0; part < head.PartCount; part++)
                    sender.Exchange(scenario, [], [], partAcks: [new(head.Id, part)]);
                if (sender.Recent.First().State != "submitted") throw new Exception("Lost active multipart task");
            }
        }
        Console.WriteLine("PASS recent sends retain the last 48 by sequence, incl. failures and active parts");
    }
}
