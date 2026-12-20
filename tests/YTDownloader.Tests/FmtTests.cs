using System.Globalization;

namespace YTDownloader.Tests;

/// <summary>언어별 숫자·날짜·단위 표기.</summary>
public class FmtTests
{
    private const char Nbsp = '\u00A0';

    private static CultureInfo C(string name) => CultureInfo.GetCultureInfo(name);

    [Theory]
    [InlineData(DisplayLanguage.Korean, "ko-KR", 999, "999")]
    [InlineData(DisplayLanguage.Korean, "ko-KR", 1_234, "1.2천")]
    [InlineData(DisplayLanguage.Korean, "ko-KR", 12_900, "1.2만")]
    [InlineData(DisplayLanguage.Korean, "ko-KR", 1_234_567, "123만")]
    [InlineData(DisplayLanguage.Korean, "ko-KR", 150_000_000, "1.5억")]
    [InlineData(DisplayLanguage.English, "en-US", 1_234, "1.2K")]
    [InlineData(DisplayLanguage.English, "en-US", 3_400_000, "3.4M")]
    [InlineData(DisplayLanguage.English, "en-US", 2_000_000_000, "2B")]
    [InlineData(DisplayLanguage.Japanese, "ja-JP", 9_999, "9999")]
    [InlineData(DisplayLanguage.Japanese, "ja-JP", 12_345, "1.2万")]
    [InlineData(DisplayLanguage.Japanese, "ja-JP", 150_000_000, "1.5億")]
    [InlineData(DisplayLanguage.Chinese, "zh-CN", 150_000_000, "1.5亿")]
    [InlineData(DisplayLanguage.German, "de-DE", 1_234, "1234")]
    [InlineData(DisplayLanguage.German, "de-DE", 123_456, "123.456")]
    [InlineData(DisplayLanguage.German, "de-DE", 1_250_000, "1,2 Mio.")]
    [InlineData(DisplayLanguage.French, "fr-FR", 1_250, "1,2 k")]
    [InlineData(DisplayLanguage.French, "fr-FR", 3_000_000_000, "3 Md")]
    [InlineData(DisplayLanguage.Spanish, "es-ES", 12_000, "12 mil")]
    [InlineData(DisplayLanguage.Spanish, "es-ES", 1_500_000, "1,5 M")]
    [InlineData(DisplayLanguage.Spanish, "es-MX", 1_500_000, "1.5 M")]
    [InlineData(DisplayLanguage.Spanish, "es-ES", 2_500_000_000, "2,5 mil M")]
    [InlineData(DisplayLanguage.Russian, "ru-RU", 1_250, "1,2 тыс.")]
    [InlineData(DisplayLanguage.Russian, "ru-RU", 3_400_000, "3,4 млн")]
    public void Compact_count_follows_each_language(DisplayLanguage lang, string culture, long n, string expected)
        => Assert.Equal(expected.Replace(' ', Nbsp), Fmt.CompactCount(n, lang, C(culture)));

    [Theory]
    [InlineData(DisplayLanguage.Korean, "ko-KR", "2026. 12. 20.")]
    [InlineData(DisplayLanguage.English, "en-US", "Dec 20, 2026")]
    [InlineData(DisplayLanguage.English, "en-GB", "20 Dec 2026")]
    [InlineData(DisplayLanguage.German, "de-DE", "20.12.2026")]
    [InlineData(DisplayLanguage.French, "fr-FR", "20/12/2026")]
    [InlineData(DisplayLanguage.Japanese, "ja-JP", "2026/12/20")]
    [InlineData(DisplayLanguage.Russian, "ru-RU", "20.12.2026")]
    public void Date_follows_each_language(DisplayLanguage lang, string culture, string expected)
        => Assert.Equal(expected, Fmt.Date(new DateTime(2026, 12, 20), lang, C(culture)));

    [Theory]
    [InlineData(DisplayLanguage.Korean, "ko-KR", "12월 20일 22:53")]
    [InlineData(DisplayLanguage.English, "en-US", "Dec 20 22:53")]
    [InlineData(DisplayLanguage.Japanese, "ja-JP", "12月20日 22:53")]
    [InlineData(DisplayLanguage.Chinese, "zh-CN", "12月20日 22:53")]
    [InlineData(DisplayLanguage.German, "de-DE", "20. Dez. 22:53")]
    [InlineData(DisplayLanguage.Russian, "ru-RU", "20 дек. 22:53")]
    [InlineData(DisplayLanguage.French, "fr-FR", "20 déc. 22:53")]
    public void Month_day_time_follows_each_language(DisplayLanguage lang, string culture, string expected)
        => Assert.Equal(expected, Fmt.MonthDayTime(new DateTime(2026, 12, 20, 22, 53, 0), lang, C(culture)));

    [Theory]
    [InlineData(DisplayLanguage.Korean, "ko-KR", 26_214_400, "25.0 MB")]
    [InlineData(DisplayLanguage.German, "de-DE", 26_214_400, "25,0 MB")]
    [InlineData(DisplayLanguage.French, "fr-FR", 26_214_400, "25,0 Mo")]
    [InlineData(DisplayLanguage.Russian, "ru-RU", 26_214_400, "25,0 МБ")]
    [InlineData(DisplayLanguage.French, "fr-FR", 512, "512 o")]
    public void Bytes_use_local_units_and_decimal_separator(DisplayLanguage lang, string culture, long bytes, string expected)
        => Assert.Equal(expected, Fmt.Bytes(bytes, lang, C(culture)));

    [Theory]
    [InlineData(DisplayLanguage.Korean, false, "192 kbps")]
    [InlineData(DisplayLanguage.Korean, true, "192kbps")]
    [InlineData(DisplayLanguage.German, true, "192 kbit/s")]
    [InlineData(DisplayLanguage.Russian, false, "192 кбит/с")]
    public void Bitrate_unit_follows_language(DisplayLanguage lang, bool compact, string expected)
        => Assert.Equal(expected, Fmt.Kbps(192, lang, compact));
}
