using System.Text.Json;
using DeadlockTranslate;

// The upstream terms.json is generated from the builder's own game and must
// stay out of Git. Exercise the same routes on a clean checkout with a small,
// hand-written fixture. Never create or replace the real data/terms.json.
internal static class ChatTestGlossary
{
    internal static string Resolve(string root, string work)
    {
        var installed = Path.Combine(root, "src", "Bridge", "data", "terms.json");
        if (File.Exists(installed)) return installed;

        Term[] terms = [
            new("Abrams","亚伯兰","Abrams","name"),
            new("蓝牛","亚伯兰","Abrams","name"),
            new("Seven","柒","Seven","name",true),
            new("7","柒","Seven","name",true),
            new("Pocket","口袋","Pocket","name",true),
            new("Mo & Krill","莫克双雄","Mo & Krill","name"),
            new("m&k","莫克双雄","Mo & Krill","name"),
            new("缴械","缴械魔咒","Disarming Hex","name",true,OutgoingStandalone:true),
            new("缴械装","缴械魔咒","Disarming Hex","name",true,OutgoingStandalone:true),
            new("Counterspell","法术反制","Counterspell","name"),
            new("mb","我的锅","mb","phrase"),
            new("mid boss","中立首领","mid boss","phrase"),
            new("ult","大招","ult","phrase"),
            new("souls","魂","","phrase",true),
            new("gg wp","打得好，精彩对局","gg wp","phrase"),
            new("tysm","太感谢了","tysm","phrase")
        ];
        var path = Path.Combine(work, "fixture-defaults.json");
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(terms, ConfigStore.Json));
        return path;
    }
}
