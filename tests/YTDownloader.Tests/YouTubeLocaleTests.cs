using System.Globalization;

namespace YTDownloader.Tests;

public class YouTubeLocaleTests
{
    [Theory]
    [InlineData("KR", "KR")]
    [InlineData("us", "US")]
    [InlineData("001", null)]
    [InlineData("419", null)]
    [InlineData("ZZ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("K1", null)]
    public void Normalizes_country_codes(string? input, string? expected)
        => Assert.Equal(expected, YouTubeLocale.NormalizeCountry(input));

    [Fact]
    public void Country_prefers_windows_geo_setting()
        => Assert.Equal("JP", YouTubeLocale.PickCountry("JP", new CultureInfo("ko-KR"), new CultureInfo("en-US")));

    [Fact]
    public void Country_falls_back_to_format_culture_then_ui_culture()
    {
        Assert.Equal("DE", YouTubeLocale.PickCountry("001", new CultureInfo("de-DE"), new CultureInfo("en-US")));
        Assert.Equal("US", YouTubeLocale.PickCountry(null, CultureInfo.InvariantCulture, new CultureInfo("en-US")));
        Assert.Null(YouTubeLocale.PickCountry(null, CultureInfo.InvariantCulture, new CultureInfo("ko")));
    }

    [Fact]
    public void Reads_and_sets_pref_values_without_touching_other_keys()
    {
        Assert.Equal("JP", YouTubeLocale.GetPrefValue("f6=40000000&gl=JP&tz=Asia.Tokyo", "gl"));
        Assert.Null(YouTubeLocale.GetPrefValue("f6=40000000&xgl=JP", "gl"));
        Assert.Equal("f6=40000000&tz=Asia.Seoul&gl=KR", YouTubeLocale.SetPrefValue("f6=40000000&tz=Asia.Seoul", "gl", "KR"));
        Assert.Equal("f6=40000000&gl=US&hl=en", YouTubeLocale.SetPrefValue("f6=40000000&gl=KR&hl=en", "gl", "US"));
        Assert.Equal("gl=KR", YouTubeLocale.SetPrefValue(null, "gl", "KR"));
    }

    [Theory]
    // gl 없음 → 넣음
    [InlineData(null, "KR", null, "gl=KR")]
    [InlineData("f6=40000000", "KR", null, "f6=40000000&gl=KR")]
    [InlineData("f6=40000000&gl=", "KR", null, "f6=40000000&gl=KR")]
    // 사용자가 YouTube에서 고른 위치 → 그대로
    [InlineData("gl=JP", "KR", null, null)]
    [InlineData("gl=JP", "KR", "KR", null)]
    // 앱이 넣은 값 그대로이고 Windows 국가도 같음 → 그대로
    [InlineData("gl=KR", "KR", "KR", null)]
    // 앱이 넣은 값인데 Windows 국가가 바뀜 → 고침
    [InlineData("f6=1&gl=KR", "US", "KR", "f6=1&gl=US")]
    // 국가를 알 수 없음 → 그대로
    [InlineData("f6=1", null, null, null)]
    public void Decides_pref_update(string? pref, string? country, string? lastApplied, string? expected)
        => Assert.Equal(expected, YouTubeLocale.DecidePref(pref, country, lastApplied));

    [Fact]
    public void Windows_country_is_readable_on_this_machine()
        => Assert.Matches("^[A-Z]{2}$", YouTubeLocale.WindowsCountry() ?? "KR");
}
