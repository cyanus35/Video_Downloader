using System.Globalization;
using System.Runtime.InteropServices;

namespace YTDownloader.Core;

/// <summary>
/// 내장 YouTube 화면의 언어(hl)와 국가(gl).
/// 언어는 앱 표시 언어를 따르고(WebView2 언어 = L.Culture → Accept-Language), 국가는 Windows "국가 또는 지역" 설정을 PREF 쿠키의 gl 값으로 넣는다.
/// 사용자가 YouTube 안에서 위치를 직접 고른 경우(gl이 앱이 넣은 값과 다름)에는 건드리지 않는다.
/// </summary>
public static class YouTubeLocale
{
    public const string PrefCookieName = "PREF";
    public const string CookieDomain = ".youtube.com";
    public const string CookieUrl = "https://www.youtube.com";

    /// <summary>Windows 설정에서 국가 코드(두 글자 대문자)를 고른다. 알 수 없으면 null.</summary>
    public static string? WindowsCountry()
        => PickCountry(ReadUserGeoName(), CultureInfo.CurrentCulture, L.SystemUICulture);

    /// <summary>"국가 또는 지역" 설정 → 형식(지역) 문화권의 국가 → 표시 언어의 국가 순으로 고른다.</summary>
    public static string? PickCountry(string? geoName, CultureInfo? culture, CultureInfo? uiCulture)
        => NormalizeCountry(geoName) ?? CountryOf(culture) ?? CountryOf(uiCulture);

    /// <summary>두 글자 ISO 국가 코드만 받는다("001" 같은 지역 번호, "ZZ"는 제외).</summary>
    public static string? NormalizeCountry(string? code)
    {
        if (code is not { Length: 2 }) return null;
        if (!char.IsAsciiLetter(code[0]) || !char.IsAsciiLetter(code[1])) return null;
        var upper = code.ToUpperInvariant();
        return upper == "ZZ" ? null : upper;
    }

    private static string? CountryOf(CultureInfo? culture)
    {
        if (culture == null || string.IsNullOrEmpty(culture.Name)) return null;
        try { return NormalizeCountry(new RegionInfo(culture.Name).TwoLetterISORegionName); }
        catch (ArgumentException) { return null; } // 중립 문화권(예: "ko") 등
    }

    /// <summary>PREF 값("f6=400&amp;gl=KR" 형식)에서 키의 값을 찾는다.</summary>
    public static string? GetPrefValue(string? pref, string key)
    {
        if (string.IsNullOrEmpty(pref)) return null;
        foreach (var part in pref.Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part.AsSpan(0, eq).Equals(key, StringComparison.Ordinal)) return part[(eq + 1)..];
        }
        return null;
    }

    /// <summary>PREF 값에서 키 하나만 바꾸거나 덧붙이고 나머지는 그대로 둔다.</summary>
    public static string SetPrefValue(string? pref, string key, string value)
    {
        var parts = string.IsNullOrEmpty(pref) ? new List<string>() : pref.Split('&').Where(p => p.Length > 0).ToList();
        int index = parts.FindIndex(p => p.StartsWith(key + "=", StringComparison.Ordinal));
        if (index >= 0) parts[index] = key + "=" + value;
        else parts.Add(key + "=" + value);
        return string.Join('&', parts);
    }

    /// <summary>
    /// 새 PREF 값을 정한다. 바꿀 필요가 없으면 null.
    /// gl이 없으면 넣고, gl이 지난번 앱이 넣은 값인데 Windows 국가가 바뀌었으면 고친다. 그 밖의 gl은 사용자가 고른 것으로 보고 둔다.
    /// </summary>
    public static string? DecidePref(string? currentPref, string? country, string? lastApplied)
    {
        if (country == null) return null;
        var gl = GetPrefValue(currentPref, "gl");
        if (string.IsNullOrEmpty(gl))
            return SetPrefValue(currentPref, "gl", country);
        if (lastApplied != null && string.Equals(gl, lastApplied, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(gl, country, StringComparison.OrdinalIgnoreCase))
            return SetPrefValue(currentPref, "gl", country);
        return null;
    }

    // Windows 10 1709 이상: 설정 > 시간 및 언어 > 언어 및 지역 > 국가 또는 지역
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetUserDefaultGeoName([Out] char[] geoName, int geoNameCount);

    private static string? ReadUserGeoName()
    {
        try
        {
            var buffer = new char[16];
            int len = GetUserDefaultGeoName(buffer, buffer.Length);
            return len > 1 ? new string(buffer, 0, len - 1) : null; // len은 끝의 NUL 포함
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }
}
