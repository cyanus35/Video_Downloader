using System.Globalization;

namespace YTDownloader.Core;

/// <summary>화면 표시용 서식(크기/속도/시간).</summary>
public static class Fmt
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };
    private static readonly string[] UnitsFr = { "o", "Ko", "Mo", "Go", "To" };
    private static readonly string[] UnitsRu = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>크기. 단위와 소수점은 표시 언어를 따른다(25.0 MB / 25,0 MB / 25,0 Mo / 25,0 МБ).</summary>
    public static string Bytes(long? bytes) => Bytes(bytes, L.Current, L.Culture);

    public static string Bytes(long? bytes, DisplayLanguage language, CultureInfo culture)
    {
        if (bytes is null || bytes < 0) return "?";
        var units = language switch { DisplayLanguage.French => UnitsFr, DisplayLanguage.Russian => UnitsRu, _ => Units };
        double b = bytes.Value;
        int i = 0;
        while (b >= 1024 && i < units.Length - 1)
        {
            b /= 1024;
            i++;
        }
        if (i == 0) return b.ToString("0", culture) + " " + units[0];
        return (b >= 100 ? b.ToString("0", culture) : b.ToString("0.0", culture)) + " " + units[i];
    }

    public static string Speed(double? bytesPerSecond)
        => bytesPerSecond is null or <= 0 || !double.IsFinite(bytesPerSecond.Value) ? ""
            : Bytes((long)bytesPerSecond.Value) + (L.Current == DisplayLanguage.Russian ? "/с" : "/s");

    /// <summary>비트레이트(192 kbps / 192 kbit/s / 192 кбит/с). compact면 kbps 앞 공백을 뺀다(형식 이름 안에서 쓰는 기존 표기).</summary>
    public static string Kbps(int kbps, bool compact = false) => Kbps(kbps, L.Current, compact);

    public static string Kbps(int kbps, DisplayLanguage language, bool compact = false) => language switch
    {
        DisplayLanguage.Russian => $"{kbps} кбит/с",
        DisplayLanguage.German or DisplayLanguage.French => $"{kbps} kbit/s",
        _ => compact ? $"{kbps}kbps" : $"{kbps} kbps",
    };

    public static string Duration(double? seconds)
    {
        if (seconds is null || seconds < 0 || !double.IsFinite(seconds.Value)) return "";
        var t = TimeSpan.FromSeconds(Math.Round(seconds.Value));
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    public static string Eta(double? seconds)
        => seconds is null or < 0 or > 7 * 24 * 3600 || !double.IsFinite(seconds.Value) ? "" : L.F("남은 시간 {0}", Duration(seconds));

    /// <summary>백분율(12.5% / 12,5 % …, 표시 언어 문화권의 표기).</summary>
    public static string Percent(double? value) => value is null ? "" : (value.Value / 100).ToString("P1", L.Culture);

    /// <summary>조회수 등 큰 수를 YouTube처럼 줄여 쓴다(1.2천 / 1.2K / 1,2 Mio. / 1.2万 …, CLDR 짧은 표기).</summary>
    public static string CompactCount(long n) => CompactCount(n, L.Current, L.Culture);

    public static string CompactCount(long n, DisplayLanguage language, CultureInfo culture)
    {
        if (n < 0) n = 0;
        // 소수 첫째 자리까지 버림(1.29만 → 1.2만), 10 이상이면 정수
        string Num(double d) => (d < 10 ? Math.Floor(d * 10) / 10 : Math.Floor(d)).ToString("0.#", culture);
        string Whole(long v) => v.ToString(v < 10_000 ? "0" : "#,0", culture); // 독일어는 백만 미만을 줄이지 않는다
        const char Nbsp = '\u00A0';
        switch (language)
        {
            case DisplayLanguage.Korean:
                if (n < 1000) return n.ToString(Inv);
                if (n < 10_000) return Num(n / 1e3) + "천";
                return n < 100_000_000 ? Num(n / 1e4) + "만" : Num(n / 1e8) + "억";
            case DisplayLanguage.Japanese:
            case DisplayLanguage.Chinese:
                if (n < 10_000) return n.ToString(Inv);
                if (n < 100_000_000) return Num(n / 1e4) + "万";
                return Num(n / 1e8) + (language == DisplayLanguage.Japanese ? "億" : "亿");
            case DisplayLanguage.German:
                if (n < 1_000_000) return Whole(n);
                return n < 1_000_000_000 ? Num(n / 1e6) + Nbsp + "Mio." : Num(n / 1e9) + Nbsp + "Mrd.";
            case DisplayLanguage.French:
                if (n < 1000) return n.ToString(Inv);
                if (n < 1_000_000) return Num(n / 1e3) + Nbsp + "k";
                return n < 1_000_000_000 ? Num(n / 1e6) + Nbsp + "M" : Num(n / 1e9) + Nbsp + "Md";
            case DisplayLanguage.Spanish:
                if (n < 1000) return n.ToString(Inv);
                if (n < 1_000_000) return Num(n / 1e3) + Nbsp + "mil";
                return n < 1_000_000_000 ? Num(n / 1e6) + Nbsp + "M" : Num(n / 1e9) + Nbsp + "mil" + Nbsp + "M";
            case DisplayLanguage.Russian:
                if (n < 1000) return n.ToString(Inv);
                if (n < 1_000_000) return Num(n / 1e3) + Nbsp + "тыс.";
                return n < 1_000_000_000 ? Num(n / 1e6) + Nbsp + "млн" : Num(n / 1e9) + Nbsp + "млрд";
            default:
                if (n < 1000) return n.ToString(Inv);
                if (n < 1_000_000) return Num(n / 1e3) + "K";
                return n < 1_000_000_000 ? Num(n / 1e6) + "M" : Num(n / 1e9) + "B";
        }
    }

    /// <summary>날짜(올린 날 등): 2026. 12. 20. / Dec 20, 2026 / 20.12.2026 / 2026/12/20 …</summary>
    public static string Date(DateTime date) => Date(date, L.Current, L.Culture);

    public static string Date(DateTime date, DisplayLanguage language, CultureInfo culture) => language switch
    {
        DisplayLanguage.Korean => date.ToString("yyyy. M. d.", Inv),
        DisplayLanguage.English => date.ToString(culture.Name == "en-US" ? "MMM d, yyyy" : "d MMM yyyy", culture),
        _ => date.ToString("d", culture),
    };

    /// <summary>달·날·시각(완료 시각 등): 12월 20일 22:53 / Dec 20 22:53 / 20. Dez. 22:53 / 12月20日 22:53 …</summary>
    public static string MonthDayTime(DateTime time) => MonthDayTime(time, L.Current, L.Culture);

    public static string MonthDayTime(DateTime time, DisplayLanguage language, CultureInfo culture) => language switch
    {
        DisplayLanguage.Korean => time.ToString("M월 d일 HH:mm", culture),
        DisplayLanguage.English => time.ToString(culture.Name == "en-US" ? "MMM d HH:mm" : "d MMM HH:mm", culture),
        DisplayLanguage.Japanese or DisplayLanguage.Chinese => time.ToString("M月d日 HH:mm", culture),
        DisplayLanguage.German => time.ToString("d. MMM HH:mm", culture),
        _ => time.ToString("d MMM HH:mm", culture),
    };
}
