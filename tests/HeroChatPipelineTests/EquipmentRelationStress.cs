using System.Diagnostics;
using System.Text.Json;
using DeadlockTranslate;

internal static class EquipmentRelationStress
{
    // Use the same ordered card and send-protection assertions as the screenshot cases.
    // The input is the stock glossary, so new aliases automatically join the matrix.
    internal static void Run(Term[] aliases, Action<string, string[]> verify)
    {
        var timer = Stopwatch.StartNew();
        int checkedCount = 0;
        void Pair(string input, params string[] expected)
        {
            // Synonyms and repeated mentions share one card. Preserve first appearance.
            verify(input, expected.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            checkedCount++;
        }

        foreach (var a in aliases)
        foreach (var b in aliases)
        {
            Pair($"{a.Source}防止{b.Source}", a.English, b.English);
            Pair($"飞天狙出个{a.Source}，能不能挡住对面的{b.Source}啊？", "Vindicta", a.English, b.English);
            Pair($"{b.Source}被{a.Source}解掉了", b.English, a.English);
        }
        int pairs = checkedCount;

        string[] gaps = [
            "防", "挡一下", "能不能挡得住", "，反制", "、防止被对面一个", "防止对面飞天狙的",
            " 用来克制 ", "防一手", "应对", "先手躲开", "直接解掉", "，免得吃到"
        ];
        foreach (var gap in gaps)
        foreach (var a in aliases)
        {
            var (left, name) = a.English == "Counterspell"
                ? ("驱散", "Dispel Magic") : ("法反", "Counterspell");
            var input = $"{left}{gap}{a.Source}吗？";
            if (gap.Contains("飞天狙")) Pair(input, name, "Vindicta", a.English);
            else Pair(input, name, a.English);
        }
        int extended = checkedCount - pairs;

        string[] nonItems = [
            "防止遭天谴", "防止刷新页面", "防止驱散负面效果", "防止吹风机",
            "防止@天谴", "防止https://example.org/天谴", "。防止天谴"
        ];
        foreach (var a in aliases)
        foreach (var tail in nonItems)
            Pair($"出{a.Source}{tail}", a.English);
        int negatives = checkedCount - pairs - extended;

        Console.WriteLine("EQUIPMENT_STRESS " + JsonSerializer.Serialize(new {
            aliases = aliases.Length, pairs, extended, negatives, total = checkedCount,
            elapsedMs = timer.ElapsedMilliseconds
        }));
    }
}
