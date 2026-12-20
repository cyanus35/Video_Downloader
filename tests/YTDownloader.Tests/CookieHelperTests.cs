using System.Text;

namespace YTDownloader.Tests;

public class CookieHelperTests
{
    [Theory]
    [InlineData(".youtube.com", true)]
    [InlineData("youtube.com", true)]
    [InlineData("www.youtube.com", true)]
    [InlineData("accounts.google.com", true)]
    [InlineData(".google.com", true)]
    [InlineData("WWW.YOUTUBE.COM", true)]
    [InlineData("notyoutube.com", false)]
    [InlineData("youtube.com.evil.net", false)]
    [InlineData("evilgoogle.com", false)]
    [InlineData("google.co.kr", false)]
    [InlineData("example.com", false)]
    public void Keeps_only_youtube_and_google_domains(string domain, bool expected)
        => Assert.Equal(expected, CookieHelper.IsRelevantDomain(domain));

    [Fact]
    public void Writes_netscape_cookie_file()
    {
        using var dir = new TestData.TempDir();
        var expires = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var cookies = new[]
        {
            new CookieData(".youtube.com", "/", true, true, expires, "SID", "abc"),
            new CookieData("www.youtube.com", "", false, false, null, "PREF", "f6=40000000"),
            new CookieData(".youtube.com", "/", true, true, expires, "SID", "duplicate"),     // 중복 → 버림
            new CookieData("example.com", "/", false, false, null, "X", "1"),                 // 관계없는 도메인
            new CookieData("www.youtube.com", "/", false, false, null, "BAD", "a\tb"),        // 제어 문자
            new CookieData("www.youtube.com", "/", false, false, null, "NL", "a\nb"),
            new CookieData("", "/", false, false, null, "EMPTY", "1"),
            new CookieData("www.youtube.com", "/", false, false, null, "", "noname"),
            new CookieData(".google.com", "/", true, false, DateTime.UnixEpoch.AddSeconds(-5), "NID", "1"), // 기원 이전 → 세션
        };

        var path = CookieHelper.WriteNetscapeFile(cookies, dir.Path);
        Assert.StartsWith(CookieHelper.FilePrefix, Path.GetFileName(path));
        Assert.EndsWith(".txt", path);

        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM이 없어야 yt-dlp가 첫 줄을 읽는다");
        var lines = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("# Netscape HTTP Cookie File", lines[0]);
        var data = lines.Where(l => !l.StartsWith("# ", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[]
        {
            "#HttpOnly_.youtube.com\tTRUE\t/\tTRUE\t1893456000\tSID\tabc",
            "www.youtube.com\tFALSE\t/\tFALSE\t0\tPREF\tf6=40000000",
            ".google.com\tTRUE\t/\tTRUE\t0\tNID\t1",
        }, data);
    }

    [Fact]
    public void Deletes_cookie_files()
    {
        using var dir = new TestData.TempDir();
        var a = CookieHelper.WriteNetscapeFile(Array.Empty<CookieData>(), dir.Path);
        var b = dir.Write(CookieHelper.FilePrefix + "old.txt", 10);
        var other = dir.Write("keep.txt", 10);

        CookieHelper.TryDelete(a);
        Assert.False(File.Exists(a));
        CookieHelper.TryDelete(null);
        CookieHelper.TryDelete(dir.File("missing.txt"));

        CookieHelper.DeleteLeftovers(dir.Path);
        Assert.False(File.Exists(b));
        Assert.True(File.Exists(other));
        CookieHelper.DeleteLeftovers(dir.File("no-such-folder")); // 예외 없이 무시
    }
}
