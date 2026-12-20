namespace YTDownloader.Tests;

/// <summary>영상의 일부 구간만 받기.</summary>
public class ClipTests
{
    private static YtDlpContext Ctx() => new() { YtDlpPath = @"C:\tools\yt-dlp\yt-dlp.exe", FfmpegDir = @"C:\tools\ffmpeg\bin" };

    [Theory]
    [InlineData("0", 0)]
    [InlineData("95", 95)]
    [InlineData("1:05", 65)]
    [InlineData(" 01:05 ", 65)]
    [InlineData("1:02:03", 3723)]
    [InlineData("0:00:07", 7)]
    [InlineData("2:30.8", 150)]
    [InlineData("2：30", 150)]
    [InlineData("75:00", 4500)]
    public void Time_codes_parse(string text, double expected)
    {
        Assert.True(TimeCode.TryParse(text, out var s));
        Assert.Equal(expected, s);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("1:60")]
    [InlineData("1:2:3:4")]
    [InlineData("-5")]
    [InlineData("1::2")]
    [InlineData("1:-2")]
    [InlineData("1.5:00")]
    public void Bad_time_codes_are_rejected(string? text)
        => Assert.False(TimeCode.TryParse(text, out _));

    [Theory]
    [InlineData(0, null, "0:00")]
    [InlineData(65, null, "1:05")]
    [InlineData(65.9, null, "1:05")]
    [InlineData(3723, null, "1:02:03")]
    [InlineData(65, 4000.0, "0:01:05")]
    [InlineData(600, null, "10:00")]
    public void Time_codes_format(double seconds, double? duration, string expected)
        => Assert.Equal(expected, TimeCode.Format(seconds, duration));

    [Fact]
    public void File_suffix_has_no_characters_windows_rejects()
    {
        var suffix = TimeCode.FileSuffix(65, 180);
        Assert.Equal(" (1.05-3.00)", suffix);
        Assert.Equal("영상" + suffix, FileNameSanitizer.Sanitize("영상" + suffix, 200, "x"));
    }

    [Fact]
    public void Section_argument_uses_whole_seconds_and_inf_for_open_end()
    {
        Assert.Equal("*60-180", TimeCode.SectionArg(60, 180));
        Assert.Equal("*0-30", TimeCode.SectionArg(null, 30.7));
        Assert.Equal("*125-inf", TimeCode.SectionArg(125, null));
    }

    [Fact]
    public void Clip_state_of_options()
    {
        var full = new DownloadOptions();
        Assert.False(full.IsClip);
        Assert.Equal(300, full.ClipLength(300));

        var head = new DownloadOptions { ClipEnd = 60 };
        Assert.True(head.IsClip);
        Assert.Equal(60, head.ClipLength(300));

        var tail = new DownloadOptions { ClipStart = 240 };
        Assert.True(tail.IsClip);
        Assert.Equal(60, tail.ClipLength(300));

        Assert.True(full.SameClip(new DownloadOptions { ClipStart = 0 }));
        Assert.False(full.SameClip(head));
        Assert.True(head.SameClip(new DownloadOptions { ClipStart = 0, ClipEnd = 60 }));
        Assert.False(head.SameClip(new DownloadOptions { ClipEnd = 61 }));

        var copy = tail.Clone();
        Assert.Equal(240, copy.ClipStart);
        Assert.Null(copy.ClipEnd);
    }

    [Fact]
    public void Full_download_has_no_section_arguments()
    {
        var o = new DownloadOptions { Subtitles = true };
        var a = YtDlpArgs.Download(Ctx(), o, @"D:\s", null, "u", 0);
        Assert.DoesNotContain("--download-sections", a);
        Assert.DoesNotContain("--postprocessor-args", a);
    }

    [Fact]
    public void Clip_download_passes_section_and_shifts_subtitles()
    {
        var o = new DownloadOptions { Subtitles = true, SubtitleLanguages = "ko", ClipStart = 90, ClipEnd = 150 };
        var a = YtDlpArgs.Download(Ctx(), o, @"D:\s", null, "u", 0);
        int i = a.IndexOf("--download-sections");
        Assert.True(i >= 0);
        Assert.Equal("*90-150", a[i + 1]);
        Assert.True(i < a.IndexOf("--"), "옵션은 URL 구분자 앞에 있어야 한다");

        var pp = a.Select((x, k) => (x, k)).Where(t => t.x == "--postprocessor-args").Select(t => a[t.k + 1]).ToList();
        Assert.Contains("EmbedSubtitle+ffmpeg_i2:-itsoffset -90", pp);
        Assert.Contains("EmbedSubtitle+ffmpeg_i3:-itsoffset -90", pp);
        Assert.Contains("EmbedSubtitle+ffmpeg_o:-t 60", pp);
        Assert.DoesNotContain(pp, p => p.Contains("ffmpeg_i1:", StringComparison.Ordinal)); // 1번 입력(영상)은 그대로
    }

    [Fact]
    public void Clip_from_start_does_not_shift_subtitles_and_open_end_is_not_trimmed()
    {
        var head = YtDlpArgs.Download(Ctx(), new DownloadOptions { Subtitles = true, ClipEnd = 30 }, @"D:\s", null, "u", 0);
        Assert.Equal("*0-30", head[head.IndexOf("--download-sections") + 1]);
        Assert.DoesNotContain(head, x => x.Contains("itsoffset", StringComparison.Ordinal));
        Assert.Contains("EmbedSubtitle+ffmpeg_o:-t 30", head);

        var tail = YtDlpArgs.Download(Ctx(), new DownloadOptions { Subtitles = true, ClipStart = 30 }, @"D:\s", null, "u", 0);
        Assert.Equal("*30-inf", tail[tail.IndexOf("--download-sections") + 1]);
        Assert.DoesNotContain(tail, x => x.Contains("ffmpeg_o", StringComparison.Ordinal));
    }

    [Fact]
    public void Audio_clip_has_section_but_no_subtitle_arguments()
    {
        var o = new DownloadOptions { Kind = MediaKind.Mp3, Subtitles = true, ClipStart = 10, ClipEnd = 20 };
        var a = YtDlpArgs.Download(Ctx(), o, @"D:\s", @"D:\info.json", "u", 0);
        Assert.Equal("*10-20", a[a.IndexOf("--download-sections") + 1]);
        Assert.DoesNotContain("--postprocessor-args", a);
    }

    [Fact]
    public void Clip_range_is_saved_in_history_and_shown_in_the_list()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ytd-clip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "downloads.json");
            var r = new DownloadRecord
            {
                Url = "https://www.youtube.com/watch?v=jNQXAC9IVRw",
                Title = "clip",
                Duration = 634.5,
                Options = new DownloadOptions { QualityLabel = "720p", ClipStart = 60, ClipEnd = 180 },
                Status = DownloadStatus.Completed,
            };
            Assert.True(HistoryStore.Save(path, new[] { r }));
            var loaded = Assert.Single(HistoryStore.Load(path));
            Assert.Equal(60, loaded.Options.ClipStart);
            Assert.Equal(180, loaded.Options.ClipEnd);

            var item = new DownloadItem(loaded);
            Assert.Equal("1:00~3:00", item.ClipLabel);
            Assert.EndsWith(" · 1:00~3:00", item.FormatLabel);

            loaded.Options.ClipEnd = null;
            Assert.Equal("1:00~10:34", new DownloadItem(loaded).ClipLabel);

            var whole = new DownloadItem(new DownloadRecord { Options = new DownloadOptions { QualityLabel = "720p" } });
            Assert.Null(whole.ClipLabel);
            Assert.DoesNotContain("~", whole.FormatLabel);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
