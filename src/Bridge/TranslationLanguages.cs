using System.Text;
using System.Text.RegularExpressions;

namespace DeadlockTranslate;

public record TranslationLanguage(string Id,string Name,string? ServiceCode,bool ChineseGlossary=false);
public static class TranslationLanguages {
    public static readonly TranslationLanguage[] Presets=[
        new("zh-Hans","简体中文","zh-Hans",true),new("zh-Hant","繁体中文","zh-Hant"),
        new("en","英语","en"),new("ru","俄语","ru"),new("ja","日语","ja"),new("ko","韩语","ko"),
        new("de","德语","de"),new("fr","法语","fr"),new("es","西班牙语","es"),new("pt","葡萄牙语（巴西）","pt"),
        new("it","意大利语","it"),new("tr","土耳其语","tr"),new("pl","波兰语","pl"),new("uk","乌克兰语","uk"),
        new("vi","越南语","vi"),new("th","泰语","th"),new("id","印度尼西亚语","id"),new("ar","阿拉伯语","ar")
    ];
    public static TranslationLanguage Incoming(Settings settings)=>Resolve(settings.IncomingTargetLanguage,settings.IncomingCustomLanguage,settings.IncomingCustomLanguageCode);
    public static TranslationLanguage Outgoing(Settings settings)=>Resolve(settings.OutgoingTargetLanguage,settings.OutgoingCustomLanguage,settings.OutgoingCustomLanguageCode);
    internal static bool IsChinese(TranslationLanguage language) =>
        string.Equals(language.ServiceCode?.Split('-')[0], "zh", StringComparison.OrdinalIgnoreCase);

    internal static bool SkipChineseIncoming(string text, Settings settings, string? detectedLanguage = null)
    {
        if (!settings.IncomingSkipChinese || !IsChinese(Incoming(settings))) return false;
        if (!string.IsNullOrEmpty(detectedLanguage))
            return detectedLanguage.Split('-')[0].Equals("zh", StringComparison.OrdinalIgnoreCase);

        int han = 0, latin = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune)) continue;
            if (rune.Value is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af) han++;
            else if (rune.Value is >= 0x41 and <= 0x7a or >= 0xc0 and <= 0x24f or >= 0xff21 and <= 0xff5a) latin++;
            else return false;
        }
        return han > 0 && han * 2 >= latin;
    }
    public static TranslationLanguage Resolve(string id,string customName="",string customCode="") {
        if(id==null||customName==null||customCode==null)throw new ArgumentException("目标语言字段不能为空值");
        var preset=Presets.FirstOrDefault(p=>p.Id==id);
        if(preset!=null)return preset;
        if(id!="custom")throw new ArgumentException("无效的目标语言");
        if(string.IsNullOrWhiteSpace(customName)||customName.Length>80||customName.Any(char.IsControl))throw new ArgumentException("自定义语言名称不能为空、含控制字符或超过80字符");
        if(customCode.Length>32||customCode.Any(char.IsControl)||(customCode.Length>0&&!Regex.IsMatch(customCode,@"\A[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50))))
            throw new ArgumentException("自定义免费翻译语言代码格式无效，例如 nl、pt-pt、zh-Hant；仅使用大模型时可以留空");
        return new("custom",customName.Trim(),customCode.Length==0?null:customCode);
    }
    public static string RequireServiceCode(TranslationLanguage language)=>language.ServiceCode??throw new InvalidOperationException("自定义语言尚未填写免费翻译语言代码，请填写服务支持的代码或选择仅大模型翻译");
}
