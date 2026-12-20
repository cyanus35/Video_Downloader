using System.Globalization;

namespace YTDownloader.Core;

/// <summary>화면 표시 언어 설정 값. 설정 파일에는 이름으로 저장되므로 순서를 바꿔도 된다.</summary>
public enum DisplayLanguage { System, Korean, English, Spanish, Chinese, Japanese, Russian, German, French }

/// <summary>
/// 화면 문구 번역. 원문(한국어)을 키로 쓰고, 다른 언어일 때 <see cref="Strings"/> 표에서 찾는다(없으면 영어, 그것도 없으면 원문).
/// 같은 원문이 쓰임새에 따라 달리 번역되어야 하면 키 뒤에 "|문맥"을 붙인다(예: "다운로드|목록" → Downloads). 한국어에서는 문맥을 뗀다.
/// 언어는 시작할 때 한 번 정하며, 바꾸면 프로그램을 다시 시작한다.
/// </summary>
public static class L
{
    /// <summary>설정 화면에 보이는 순서.</summary>
    public static readonly DisplayLanguage[] Choices =
    {
        DisplayLanguage.English, DisplayLanguage.Spanish, DisplayLanguage.Korean, DisplayLanguage.Chinese,
        DisplayLanguage.Japanese, DisplayLanguage.Russian, DisplayLanguage.German, DisplayLanguage.French,
    };

    /// <summary>앱이 표시 언어에 맞춰 바꾸기 전의 Windows 표시 언어.</summary>
    public static CultureInfo SystemUICulture { get; } = CultureInfo.CurrentUICulture;

    public static DisplayLanguage Current { get; private set; } = DisplayLanguage.Korean;

    /// <summary>표시 언어의 문화권(날짜·숫자 표기, 내장 브라우저 언어). 나라 변형은 Windows 국가를 따른다(예: es-MX).</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("ko-KR");

    /// <summary>System이면 Windows 표시 언어를 따르고, 지원하지 않는 언어면 영어.</summary>
    public static DisplayLanguage Resolve(DisplayLanguage setting, CultureInfo? uiCulture = null)
    {
        if (setting != DisplayLanguage.System && Enum.IsDefined(setting)) return setting;
        var code = (uiCulture ?? SystemUICulture).TwoLetterISOLanguageName;
        foreach (var lang in Choices)
            if (string.Equals(Code(lang), code, StringComparison.OrdinalIgnoreCase)) return lang;
        return DisplayLanguage.English;
    }

    public static void Apply(DisplayLanguage setting, string? country = null)
    {
        Current = Resolve(setting);
        Culture = CultureInfo.GetCultureInfo(CultureName(Current, country ?? YouTubeLocale.WindowsCountry()));
    }

    /// <summary>두 글자 언어 코드.</summary>
    public static string Code(DisplayLanguage language) => language switch
    {
        DisplayLanguage.English => "en",
        DisplayLanguage.Spanish => "es",
        DisplayLanguage.Chinese => "zh",
        DisplayLanguage.Japanese => "ja",
        DisplayLanguage.Russian => "ru",
        DisplayLanguage.German => "de",
        DisplayLanguage.French => "fr",
        _ => "ko",
    };

    /// <summary>자막 언어를 따로 정하지 않았을 때 받을 언어(표시 언어 + 영어).</summary>
    public static string DefaultSubtitleLanguages() => DefaultSubtitleLanguages(Current);

    public static string DefaultSubtitleLanguages(DisplayLanguage language)
    {
        var code = Code(language);
        return code == "en" ? "en" : code + ",en";
    }

    /// <summary>언어 이름을 그 언어로(어느 언어 화면에서도 자기 언어를 찾을 수 있도록).</summary>
    public static string NativeName(DisplayLanguage language) => language switch
    {
        DisplayLanguage.English => "English",
        DisplayLanguage.Spanish => "Español",
        DisplayLanguage.Chinese => "中文(简体)",
        DisplayLanguage.Japanese => "日本語",
        DisplayLanguage.Russian => "Русский",
        DisplayLanguage.German => "Deutsch",
        DisplayLanguage.French => "Français",
        _ => "한국어",
    };

    // 언어별 기본 나라와, Windows 국가가 이 목록에 있으면 그 나라 변형을 쓴다.
    private static readonly Dictionary<DisplayLanguage, (string Default, string[] Variants)> Regions = new()
    {
        [DisplayLanguage.Korean] = ("KR", Array.Empty<string>()),
        [DisplayLanguage.English] = ("US", new[] { "GB", "AU", "CA", "NZ", "IE", "IN", "SG", "ZA", "PH", "MY" }),
        [DisplayLanguage.Spanish] = ("ES", new[] { "MX", "AR", "CO", "CL", "PE", "VE", "EC", "GT", "CU", "BO", "DO", "HN", "PY", "SV", "NI", "CR", "PA", "UY", "PR", "US" }),
        [DisplayLanguage.Chinese] = ("CN", new[] { "SG" }),
        [DisplayLanguage.Japanese] = ("JP", Array.Empty<string>()),
        [DisplayLanguage.Russian] = ("RU", new[] { "BY", "KZ", "KG", "MD", "UA" }),
        [DisplayLanguage.German] = ("DE", new[] { "AT", "CH", "LU", "LI", "BE" }),
        [DisplayLanguage.French] = ("FR", new[] { "BE", "CH", "CA", "LU", "MC" }),
    };

    /// <summary>표시 언어와 Windows 국가로 문화권 이름을 정한다(예: Spanish + MX → es-MX, Spanish + KR → es-ES).</summary>
    public static string CultureName(DisplayLanguage language, string? country)
    {
        if (!Regions.TryGetValue(language, out var r)) r = Regions[DisplayLanguage.Korean];
        var c = YouTubeLocale.NormalizeCountry(country);
        var region = c != null && Array.IndexOf(r.Variants, c) >= 0 ? c : r.Default;
        return $"{Code(language)}-{region}";
    }

    /// <summary>원문 문구를 현재 언어로.</summary>
    public static string T(string korean) => Translate(Current, korean);

    /// <summary>원문 문구를 지정한 언어로.</summary>
    public static string Translate(DisplayLanguage language, string korean)
    {
        if (language == DisplayLanguage.Korean) return WithoutContext(korean);
        if (Strings.For(language) is { } table && table.TryGetValue(korean, out var text)) return text;
        return Strings.English.TryGetValue(korean, out var en) ? en : WithoutContext(korean);
    }

    private static string WithoutContext(string key)
    {
        int bar = key.IndexOf('|');
        return bar > 0 ? key[..bar] : key;
    }

    /// <summary>원문 서식 문자열({0} 등)을 현재 언어로 바꾼 뒤 채운다.</summary>
    public static string F(string koreanFormat, params object?[] args)
        => string.Format(Culture, T(koreanFormat), args);
}
