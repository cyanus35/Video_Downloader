using System.Globalization;

namespace YTDownloader.Core;

/// <summary>오디오 트랙 언어 코드를 표시 언어 이름으로 표시. 한국어는 직접 만든 표, 그 밖은 ICU(CLDR) 이름.</summary>
public static class LanguageNames
{
    private static readonly Dictionary<string, string> Korean = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ko"] = "한국어", ["en"] = "영어", ["en-US"] = "영어(미국)", ["en-GB"] = "영어(영국)", ["ja"] = "일본어",
        ["zh"] = "중국어", ["zh-Hans"] = "중국어(간체)", ["zh-Hant"] = "중국어(번체)", ["zh-CN"] = "중국어(간체)", ["zh-TW"] = "중국어(번체)",
        ["es"] = "스페인어", ["es-419"] = "스페인어(중남미)", ["es-US"] = "스페인어(미국)", ["fr"] = "프랑스어", ["de"] = "독일어",
        ["it"] = "이탈리아어", ["pt"] = "포르투갈어", ["pt-BR"] = "포르투갈어(브라질)", ["pt-PT"] = "포르투갈어(포르투갈)",
        ["ru"] = "러시아어", ["ar"] = "아랍어", ["hi"] = "힌디어", ["id"] = "인도네시아어", ["th"] = "태국어", ["vi"] = "베트남어",
        ["tr"] = "튀르키예어", ["pl"] = "폴란드어", ["nl"] = "네덜란드어", ["bn"] = "벵골어", ["ta"] = "타밀어", ["te"] = "텔루구어",
        ["ml"] = "말라얄람어", ["mr"] = "마라티어", ["pa"] = "펀자브어", ["uk"] = "우크라이나어", ["fa"] = "페르시아어",
        ["ms"] = "말레이어", ["fil"] = "필리핀어", ["cs"] = "체코어", ["sv"] = "스웨덴어", ["he"] = "히브리어", ["el"] = "그리스어",
        ["hu"] = "헝가리어", ["ro"] = "루마니아어", ["da"] = "덴마크어", ["fi"] = "핀란드어", ["no"] = "노르웨이어", ["nb"] = "노르웨이어",
    };

    public static string Get(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return L.T("기본");
        return L.Current switch
        {
            DisplayLanguage.Korean => KoreanName(code),
            DisplayLanguage.English => English(code),
            _ => Localized(code, L.Culture) ?? English(code),
        };
    }

    private static string KoreanName(string code)
    {
        if (Korean.TryGetValue(code, out var name)) return name;
        var dash = code.IndexOf('-');
        if (dash > 0 && Korean.TryGetValue(code[..dash], out var baseName)) return $"{baseName}({code[(dash + 1)..]})";
        try
        {
            var ci = CultureInfo.GetCultureInfo(code);
            if (!string.IsNullOrEmpty(ci.NativeName) && !string.Equals(ci.NativeName, code, StringComparison.OrdinalIgnoreCase))
                return ci.NativeName;
        }
        catch (CultureNotFoundException) { }
        return code;
    }

    /// <summary>ICU는 DisplayName을 현재 UI 문화권 언어로 돌려주므로 잠시 바꿔서 읽는다. 목록 항목이므로 첫 글자는 대문자(예: inglés → Inglés).</summary>
    internal static string? Localized(string code, CultureInfo display)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = display;
            var name = CultureInfo.GetCultureInfo(code).DisplayName;
            if (string.IsNullOrEmpty(name) || string.Equals(name, code, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)) return null;
            return char.IsLower(name[0]) ? display.TextInfo.ToUpper(name[0]) + name[1..] : name;
        }
        catch (CultureNotFoundException) { return null; }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    private static string English(string code)
    {
        try
        {
            var ci = CultureInfo.GetCultureInfo(code);
            if (!string.IsNullOrEmpty(ci.EnglishName) && !ci.EnglishName.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ci.EnglishName, code, StringComparison.OrdinalIgnoreCase))
                return ci.EnglishName;
        }
        catch (CultureNotFoundException) { }
        return code;
    }
}
