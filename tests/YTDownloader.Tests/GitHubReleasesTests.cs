using System.Text.RegularExpressions;

namespace YTDownloader.Tests;

public class GitHubReleasesTests
{
    private const string HashA = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string HashB = "abcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdef0123";
    private const string HashC = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";

    [Fact]
    public void Parses_sha256sums_list()
    {
        var text = $"{HashA}  yt-dlp.exe\n{HashB}  yt-dlp_win.zip\r\n{HashC} *yt-dlp_x86.exe\n";
        Assert.Equal(HashB, GitHubReleases.ParseSums(text, "yt-dlp_win.zip"));
        Assert.Equal(HashC.ToLowerInvariant(), GitHubReleases.ParseSums(text, "yt-dlp_x86.exe")); // 바이너리 표시 '*'
        Assert.Null(GitHubReleases.ParseSums(text, "missing.zip"));
        Assert.Null(GitHubReleases.ParseSums(text, "YT-DLP_WIN.ZIP")); // 파일 이름은 대소문자까지 일치해야 한다
    }

    [Fact]
    public void Ignores_directories_in_file_names()
    {
        var text = $"{HashA}  ./dist/ffmpeg-master-latest-win64-gpl-shared.zip\n{HashB}  build\\other.zip";
        Assert.Equal(HashA, GitHubReleases.ParseSums(text, "ffmpeg-master-latest-win64-gpl-shared.zip"));
        Assert.Equal(HashB, GitHubReleases.ParseSums(text, "other.zip"));
    }

    [Fact]
    public void Single_hash_file_is_accepted()
    {
        // Deno의 .sha256sum은 해시 하나만(또는 PowerShell Get-FileHash 표) 담는다
        Assert.Equal(HashA, GitHubReleases.ParseSums(HashA + "\n", "deno-x86_64-pc-windows-msvc.zip"));
        var powershell = $"""

            Algorithm       Hash                                                                   Path
            ---------       ----                                                                   ----
            SHA256          {HashC}       D:\a\deno\deno\target\release\deno-x86_64-pc-windows-msvc.zip

            """;
        Assert.Equal(HashC.ToLowerInvariant(), GitHubReleases.ParseSums(powershell, "deno-x86_64-pc-windows-msvc.zip"));
        Assert.Equal(HashC.ToLowerInvariant(), GitHubReleases.ParseSums(powershell, "renamed.zip")); // 해시가 하나뿐 → 그 해시(설치 시 검증)
    }

    [Fact]
    public void Ambiguous_or_empty_lists_give_nothing()
    {
        Assert.Null(GitHubReleases.ParseSums($"{HashA}  a.zip\n{HashB}  b.zip", "c.zip"));
        Assert.Null(GitHubReleases.ParseSums("", "a.zip"));
        Assert.Null(GitHubReleases.ParseSums("not a hash  a.zip\n1234  a.zip", "a.zip"));
    }

    [Fact]
    public void Finds_preferred_asset_by_pattern()
    {
        var pattern = new Regex(@"^ffmpeg-N-\d+-g[0-9a-f]+-win64-gpl-shared\.zip$");
        var text = $"""
            {HashA}  ffmpeg-master-latest-win64-gpl-shared.zip
            {HashB}  ffmpeg-N-130314-g0fdbea2f63-win64-gpl-shared.zip
            {HashC}  ffmpeg-N-130314-g0fdbea2f63-linux64-gpl-shared.tar.xz
            """;
        var hit = GitHubReleases.FindSum(text, pattern);
        Assert.NotNull(hit);
        Assert.Equal("ffmpeg-N-130314-g0fdbea2f63-win64-gpl-shared.zip", hit.Value.Name);
        Assert.Equal(HashB, hit.Value.Sha256);
        Assert.Null(GitHubReleases.FindSum($"{HashA}  other.zip", pattern));
    }

    [Theory]
    [InlineData("sha256:" + HashB, HashB)]
    [InlineData("SHA256:" + HashC, "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("sha256: " + HashA + " ", HashA)]
    [InlineData("sha512:" + HashA, null)]
    [InlineData("sha256:1234", null)]
    [InlineData(HashA, null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Parses_api_digest(string? digest, string? expected)
        => Assert.Equal(expected, GitHubReleases.ParseDigest(digest));

    [Theory]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.12", "2026.12.12")]
    [InlineData("https://github.com/denoland/deno/releases/tag/v2.6.1/", "v2.6.1")]
    [InlineData("https://github.com/o/r/releases/tag/v1.0%2Bbuild", "v1.0+build")]
    [InlineData("https://github.com/o/r/releases/tag/", null)]
    [InlineData("https://github.com/o/r/releases", null)]
    public void Reads_tag_from_redirected_release_url(string url, string? expected)
        => Assert.Equal(expected, GitHubReleases.TagFromReleaseUrl(new Uri(url)));

    [Fact]
    public void Tag_from_null_url_is_null() => Assert.Null(GitHubReleases.TagFromReleaseUrl(null));

    [Fact]
    public void Version_of_normal_release_is_its_tag()
    {
        var src = new ReleaseSource("yt-dlp/yt-dlp", "yt-dlp_win.zip", "SHA2-256SUMS");
        Assert.Equal("2026.12.12", GitHubReleases.VersionOf(src, "2026.12.12", new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("?", GitHubReleases.VersionOf(src, null, null));
        Assert.Equal("?", GitHubReleases.VersionOf(src, "", null));
    }

    [Fact]
    public void Version_of_rolling_release_uses_build_date()
    {
        var src = new ReleaseSource("FFmpeg-Builds/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl-shared.zip", "checksums.sha256", FallbackTag: "latest");
        // 'latest'와 날짜 태그 어느 쪽에서 받아도 같은 이름
        Assert.Equal("latest-20261219", GitHubReleases.VersionOf(src, "latest", new DateTime(2026, 12, 19, 13, 5, 0, DateTimeKind.Utc)));
        Assert.Equal("latest-20261219", GitHubReleases.VersionOf(src, "autobuild-2026-12-19-12-55", null));
        var local = new DateTime(2026, 12, 20, 5, 0, 0, DateTimeKind.Local);
        Assert.Equal("latest-" + local.ToUniversalTime().ToString("yyyyMMdd"), GitHubReleases.VersionOf(src, "latest", local));

        var before = DateTime.UtcNow.ToString("yyyyMMdd");
        var today = GitHubReleases.VersionOf(src, "latest", null);
        var after = DateTime.UtcNow.ToString("yyyyMMdd");
        Assert.True(today == "latest-" + before || today == "latest-" + after, today);
    }
}
