namespace YTDownloader.Tests;

/// <summary>DownloadManager가 yt-dlp 결과 파일을 고르는 규칙(받다 만 파일·부분 파일·썸네일 등 제외).</summary>
public class OutputFileTests
{
    [Theory]
    [InlineData("jNQXAC9IVRw.mp4", true)]
    [InlineData("jNQXAC9IVRw.MP4", true)]
    [InlineData("jNQXAC9IVRw.m4a", true)]
    [InlineData("jNQXAC9IVRw.mp3", true)]
    [InlineData("jNQXAC9IVRw.webm", true)]
    [InlineData("jNQXAC9IVRw.opus", true)]
    [InlineData("jNQXAC9IVRw.mkv", true)]
    [InlineData("jNQXAC9IVRw.f137.mp4", false)]      // 합치기 전 영상 부분
    [InlineData("jNQXAC9IVRw.f251-drc.webm", false)]
    [InlineData("jNQXAC9IVRw.f140-11.m4a", false)]   // 다국어 오디오 형식 ID
    [InlineData("jNQXAC9IVRw.mp4.part", false)]      // 받는 중
    [InlineData("jNQXAC9IVRw.part.mp4", false)]
    [InlineData("jNQXAC9IVRw.temp.mp4", false)]      // 썸네일·메타데이터 넣는 중
    [InlineData("jNQXAC9IVRw.temp.m4a", false)]
    [InlineData("jNQXAC9IVRw.mp4.ytdl", false)]
    [InlineData("jNQXAC9IVRw.webp", false)]
    [InlineData("jNQXAC9IVRw.jpg", false)]
    [InlineData("jNQXAC9IVRw.en.vtt", false)]
    [InlineData("jNQXAC9IVRw.ko.srt", false)]
    [InlineData("jNQXAC9IVRw.info.json", false)]
    [InlineData("jNQXAC9IVRw", false)]
    public void Recognises_finished_media_files(string name, bool expected)
        => Assert.Equal(expected, DownloadManager.IsFinalMediaName(name));

    [Fact]
    public void Prefers_printed_path_when_it_exists()
    {
        using var dir = new TestData.TempDir();
        var printed = dir.Write("abc.mkv", 10);
        dir.Write("abc.mp4", 1000);
        Assert.Equal(printed, DownloadManager.ResolveOutputFile(printed, dir.Path, MediaKind.Video));
    }

    [Fact]
    public void Empty_or_missing_printed_path_falls_back_to_staging_search()
    {
        using var dir = new TestData.TempDir();
        var empty = dir.Write("abc.webm", 0);
        var good = dir.Write("abc.mp4", 100);
        Assert.Equal(good, DownloadManager.ResolveOutputFile(empty, dir.Path, MediaKind.Video));
        Assert.Equal(good, DownloadManager.ResolveOutputFile(dir.File("gone.mp4"), dir.Path, MediaKind.Video));
        Assert.Equal(good, DownloadManager.ResolveOutputFile(null, dir.Path, MediaKind.Video));
    }

    [Fact]
    public void Video_search_skips_parts_and_side_files()
    {
        using var dir = new TestData.TempDir();
        dir.Write("abc.f137.mp4", 5000);
        dir.Write("abc.f140.m4a", 4000);
        dir.Write("abc.mp4.part", 9000);
        dir.Write("abc.temp.mp4", 8000);
        dir.Write("abc.webp", 7000);
        dir.Write("abc.en.vtt", 6000);
        var final = dir.Write("abc.mp4", 100);
        Assert.Equal(final, DownloadManager.ResolveOutputFile(null, dir.Path, MediaKind.Video));
    }

    [Fact]
    public void Video_search_prefers_mp4_then_largest()
    {
        using var dir = new TestData.TempDir();
        dir.Write("a.mkv", 5000);
        dir.Write("b.mp4", 10);
        var big = dir.Write("c.mp4", 100);
        Assert.Equal(big, DownloadManager.ResolveOutputFile(null, dir.Path, MediaKind.Video));

        using var other = new TestData.TempDir();
        other.Write("a.webm", 10);
        var mkv = other.Write("b.mkv", 100);
        Assert.Equal(mkv, DownloadManager.ResolveOutputFile(null, other.Path, MediaKind.Video));
    }

    [Fact]
    public void Audio_search_accepts_only_the_requested_format()
    {
        using var dir = new TestData.TempDir();
        dir.Write("abc.webm", 5000); // 변환 전 원본
        var mp3 = dir.Write("abc.mp3", 100);
        Assert.Equal(mp3, DownloadManager.ResolveOutputFile(null, dir.Path, MediaKind.Mp3));
        Assert.Null(DownloadManager.ResolveOutputFile(null, dir.Path, MediaKind.M4a)); // 변환이 실패한 경우 성공으로 보지 않는다
    }

    [Fact]
    public void Missing_staging_folder_gives_null()
    {
        using var dir = new TestData.TempDir();
        Assert.Null(DownloadManager.ResolveOutputFile(null, dir.File("nope"), MediaKind.Video));
        Assert.Null(DownloadManager.ResolveOutputFile("", dir.Path, MediaKind.Video));
    }
}
