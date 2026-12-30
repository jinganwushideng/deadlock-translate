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
    internal static string CustomNameKey(TranslationLanguage language)=>
        string.Concat(language.Name.Where(c=>!char.IsWhiteSpace(c)&&!"-_.()（）".Contains(c))).ToLowerInvariant();

    internal static bool IsChinese(TranslationLanguage language)
    {
        if (!string.IsNullOrWhiteSpace(language.ServiceCode))
            return language.ServiceCode.Split('-')[0].Equals("zh",StringComparison.OrdinalIgnoreCase);
        if (language.Id!="custom") return false;
        var name=CustomNameKey(language);
        return name is "中文" or "汉语" or "漢語" or "普通话" or "普通話" or "國語" or "国语"
            or "简体中文" or "簡體中文" or "繁体中文" or "繁體中文" or "中文简体" or "中文簡體" or "中文繁体" or "中文繁體"
            or "chinese" or "chinesesimplified" or "chinesetraditional" or "simplifiedchinese" or "traditionalchinese"
            or "mandarin" or "mandarinchinese" or "zh" or "zhhans" or "zhhant" or "zhcn" or "zhtw" or "zhhk";
    }

    static readonly Regex NonSpeech = new(
        @"(?:https?://|www\.)[^\s，。！？、；]+|[@#][A-Za-z0-9_][A-Za-z0-9_.-]*",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex LatinToken = new("[a-zA-Z]+", RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly HashSet<string> Shorthand = new(StringComparer.OrdinalIgnoreCase)
        {"cd","cds","hp","ult","ulti","buff","buffs","debuff","dps","boss","midboss","cc","aoe","afk","gg","wp","lol","www","fps","ms"};
    internal static bool Han(Rune r)=>r.Value is >=0x3400 and <=0x9fff or >=0xf900 and <=0xfaff or >=0x20000 and <=0x323af;
    internal static bool SkipChineseIncoming(string text, Settings settings, string? detectedLanguage = null)
    {
        // Pure Chinese input already matches a Chinese target and must not reach
        // a provider just because the optional mixed-language switch is off.
        // The switch still controls mixed Chinese plus foreign/game-token text.
        if (!IsChinese(Incoming(settings))) return false;
        if (!string.IsNullOrEmpty(detectedLanguage))
            return detectedLanguage.Split('-')[0].Equals("zh", StringComparison.OrdinalIgnoreCase);

        // Count neither nicknames nor links as instructions. Do not consume a Han
        // command attached to an ASCII handle, or translate an all-English call locally.
        if(!text.EnumerateRunes().Any(Han)) return false;
        string s;
        try { s=NonSpeech.Replace(text.Normalize(NormalizationForm.FormKC)," "); }
        catch(ArgumentException){return false;}
        bool han=false,latin=false;
        foreach(var r in s.EnumerateRunes()){
            if(!Rune.IsLetter(r))continue;
            if(Han(r))han=true;
            else if(r.IsAscii)latin=true;
            else if(r.Value is not (0x110f or 0x1112))return false; // Korean ㅋㅋ and ㅎㅎ, not Korean words
        }
        if(!han || !latin)return han;
        if (!settings.IncomingSkipChinese) return false;

        // A real foreign token even in a long Chinese sentence (e.g. "wait")
        // must survive. Hero vocabulary comes from the shipped correction index.
        var words=LatinToken.Matches(s);
        for(int i=0;i<words.Count;i++){
            var word=words[i];
            if(i+1<words.Count){
                var next=words[i+1];
                var gap=s[(word.Index+word.Length)..next.Index].Trim();
                if(gap is "" or "&"){
                    var pair=word.Value+(gap=="&"?" & ":" ")+next.Value;
                    if(HeroNameCorrection.IsHeroName(pair) || pair.Equals("mid boss",StringComparison.OrdinalIgnoreCase)){
                        i++; continue;
                    }
                }
            }
            if(HeroNameCorrection.IsHeroName(word.Value) || Shorthand.Contains(word.Value))continue;
            // 来gank / 去gank describe a Chinese call. Standalone gank commands still need translation.
            if(word.Value.Equals("gank",StringComparison.OrdinalIgnoreCase) &&
               s.AsSpan(0,word.Index).TrimEnd() is var prefix && prefix.Length!=0 && "来來去被".Contains(prefix[^1]))continue;
            return false;
        }
        return true;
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
