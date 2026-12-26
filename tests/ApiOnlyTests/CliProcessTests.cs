using System.Text;
using DeadlockTranslate;

// Exercise real redirected pipes with the test app as the child. This never
// searches PATH, processes player messages, or requires an account.
static class CliProcessTests
{
    const string Call = "等我一下 & echo hello";

    internal static async Task<int> Child(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        string model = args[^2];
        string prompt = await Console.In.ReadToEndAsync();
        if (!args.SequenceEqual(LocalCodex.Arguments(model)) ||
            !prompt.Contains(Call) || args.Any(a => a.Contains("echo")) ||
            Environment.GetEnvironmentVariable("OPENAI_CHAT_TEST") is not null ||
            Environment.GetEnvironmentVariable("CODEX_CHAT_TEST") is not null ||
            Path.GetFileName(Environment.CurrentDirectory) != "translator-empty")
            return 2;
        Console.Error.Write(new string('x', 100_000));
        switch (model)
        {
            case "partial": Console.WriteLine("Wait for me."); return 1;
            case "mixed": Console.WriteLine("Wait for меня."); return 0;
            case "thinking": Console.WriteLine("<think>Hold</think>Wait"); return 0;
            case "large": Console.WriteLine(new string('a', 100_000)); return 0;
            case "lines": Console.WriteLine("first\nsecond"); return 0;
            case "hang": await Task.Delay(30_000); return 1;
            default: Console.WriteLine("Wait for me."); return 0;
        }
    }

    internal static async Task Run(string folder, Action<bool, string> check)
    {
        var app = Path.Combine(AppContext.BaseDirectory, "ApiOnlyTests.exe");
        string? oldA = Environment.GetEnvironmentVariable("OPENAI_CHAT_TEST");
        string? oldB = Environment.GetEnvironmentVariable("CODEX_CHAT_TEST");
        Task<string> Invoke(string model, int budget = 5000) =>
            LocalCodex.Run(() => app, Call, folder, default, budget, [], model);
        try
        {
            Environment.SetEnvironmentVariable("OPENAI_CHAT_TEST", "fixture-a");
            Environment.SetEnvironmentVariable("CODEX_CHAT_TEST", "fixture-b");
            check(await Invoke("sample") == "Wait for me.", "CLI stdin, stderr, flags, environment and working directory");
            foreach (var bad in new[] { "mixed", "thinking", "lines", "large", "partial" })
            {
                bool rejected = false;
                try { await Invoke(bad); }
                catch (InvalidDataException) { rejected = bad != "partial"; }
                catch (InvalidOperationException) { rejected = bad == "partial"; }
                check(rejected, "reject CLI output " + bad);
            }
            var hang = Invoke("hang", 550);
            bool busy = false;
            try { await Invoke("other"); }
            catch (InvalidOperationException) { busy = true; }
            check(busy, "busy CLI rejected without queueing");
            bool timedOut = false;
            try { await hang; } catch (OperationCanceledException) { timedOut = true; }
            check(timedOut, "hung child cancelled");
            var status = File.ReadAllText(Path.Combine(folder, "codex-last.txt"));
            check(status.Contains("timeout") && !status.Contains(Call) && !status.Contains("fixture-"),
                "timeout diagnostics exclude prompt and environment");
            check(await Invoke("after") == "Wait for me.", "CLI slot recovered after timeout");
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_CHAT_TEST", oldA);
            Environment.SetEnvironmentVariable("CODEX_CHAT_TEST", oldB);
        }
    }
}
