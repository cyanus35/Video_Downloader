namespace YTDownloader.Tests;

public class YtDlpArgsTests
{
    private static YtDlpContext Ctx(string? deno = null, string? node = null, string? cookieFile = null, string? browser = null)
        => new()
        {
            YtDlpPath = @"C:\tools\yt-dlp\yt-dlp.exe",
            FfmpegDir = @"C:\tools\ffmpeg\bin",
            DenoPath = deno,
            NodePath = node,
            CacheDir = @"C:\data\cache",
            CookieFile = cookieFile,
            CookieBrowser = browser,
        };

    [Theory]
    [InlineData("ko,en", "ko,ko-.*,en,en-.*")]
    [InlineData("ja; en-US  ko", "ja,ja-.*,en-US,en-US-.*,ko,ko-.*")]
    [InlineData("ko,ko,KO", "ko,ko-.*,KO,KO-.*")]
    [InlineData("ko,../x,en$(rm),zh-Hans", "ko,ko-.*,zh-Hans,zh-Hans-.*")]
    [InlineData("averyveryverylongcode,en", "en,en-.*")]
    [InlineData("", "ko,ko-.*,en,en-.*")]
    [InlineData(null, "ko,ko-.*,en,en-.*")]
    [InlineData("!!,??", "en,en-.*")]
    public void Builds_subtitle_language_patterns(string? input, string expected)
        => Assert.Equal(expected, YtDlpArgs.BuildSubLangs(input));

    [Theory]
    [InlineData(DisplayLanguage.Korean, "ko,en")]
    [InlineData(DisplayLanguage.English, "en")]
    [InlineData(DisplayLanguage.Chinese, "zh,en")]
    [InlineData(DisplayLanguage.German, "de,en")]
    public void Default_subtitle_languages_follow_display_language(DisplayLanguage language, string expected)
        => Assert.Equal(expected, L.DefaultSubtitleLanguages(language));

    [Fact]
    public void Common_arguments_are_fixed_and_safe()
    {
        var a = YtDlpArgs.Common(Ctx(deno: @"C:\tools\deno\deno.exe"));
        Assert.Equal("--ignore-config", a[0]); // 사용자 yt-dlp 설정 파일 무시
        AssertPair(a, "--encoding", "utf-8");
        AssertPair(a, "--js-runtimes", @"deno:C:\tools\deno\deno.exe");
        AssertPair(a, "--ffmpeg-location", @"C:\tools\ffmpeg\bin");
        AssertPair(a, "--cache-dir", @"C:\data\cache");
        Assert.DoesNotContain("--no-js-runtimes", a);
        Assert.DoesNotContain("--cookies", a);
    }

    [Fact]
    public void Node_is_used_only_without_deno()
    {
        var a = YtDlpArgs.Common(Ctx(node: @"C:\Program Files\nodejs\node.exe"));
        var i = a.IndexOf("--no-js-runtimes");
        Assert.True(i >= 0);
        Assert.Equal("--js-runtimes", a[i + 1]);
        Assert.Equal(@"node:C:\Program Files\nodejs\node.exe", a[i + 2]);

        var both = YtDlpArgs.Common(Ctx(deno: @"C:\d\deno.exe", node: @"C:\n\node.exe"));
        Assert.DoesNotContain(both, x => x.StartsWith("node:", StringComparison.Ordinal));
    }

    [Fact]
    public void Cookie_file_wins_over_browser()
    {
        var a = YtDlpArgs.Common(Ctx(cookieFile: @"C:\data\temp\cookies-1.txt", browser: "firefox"));
        AssertPair(a, "--cookies", @"C:\data\temp\cookies-1.txt");
        Assert.DoesNotContain("--cookies-from-browser", a);

        var b = YtDlpArgs.Common(Ctx(browser: "firefox"));
        AssertPair(b, "--cookies-from-browser", "firefox");
    }

    [Fact]
    public void Info_arguments_end_with_separator_and_url()
    {
        var a = YtDlpArgs.Info(Ctx(), "-malicious");
        Assert.Equal(new[] { "-J", "--flat-playlist", "--no-playlist", "--", "-malicious" }, a.TakeLast(5));
    }

    [Fact]
    public void Video_download_arguments()
    {
        var o = new DownloadOptions
        {
            Kind = MediaKind.Video,
            FormatSpec = "137+140/bv*+ba/b",
            SortSpec = "lang,res:1080,fps,+hdr,vcodec:h264,acodec:aac",
            Subtitles = true,
            AutoSubtitles = true,
            SubtitleLanguages = "ko",
        };
        var a = YtDlpArgs.Download(Ctx(), o, @"D:\dl\.ytdl-staging\x", null, "https://www.youtube.com/watch?v=jNQXAC9IVRw", 0);
        AssertPair(a, "-f", "137+140/bv*+ba/b");
        AssertPair(a, "-S", "lang,res:1080,fps,+hdr,vcodec:h264,acodec:aac");
        AssertPair(a, "-P", @"home:D:\dl\.ytdl-staging\x");
        AssertPair(a, "-o", "%(id)s.%(ext)s");
        AssertPair(a, "--merge-output-format", "mp4");
        AssertPair(a, "--sub-langs", "ko,ko-.*");
        Assert.Contains("--write-auto-subs", a);
        Assert.Contains("--embed-subs", a);
        Assert.Contains("--embed-thumbnail", a);
        Assert.Contains("--embed-metadata", a);
        Assert.Contains("--no-playlist", a);
        Assert.DoesNotContain("--limit-rate", a);
        Assert.DoesNotContain("-x", a);
        Assert.Equal(new[] { "--", "https://www.youtube.com/watch?v=jNQXAC9IVRw" }, a.TakeLast(2));
        // 기계가 읽는 진행률 형식
        Assert.Contains(YtDlpOutput.DownloadTemplate, a);
        Assert.Contains(YtDlpOutput.PostProcessTemplate, a);
        AssertPair(a, "--print", YtDlpOutput.FilePrintTemplate);
    }

    [Fact]
    public void Mp3_download_arguments_use_saved_info_and_rate_limit()
    {
        var o = new DownloadOptions { Kind = MediaKind.Mp3, FormatSpec = "140/ba/b", Mp3Bitrate = 320, Subtitles = true, EmbedThumbnail = false, EmbedMetadata = false };
        var a = YtDlpArgs.Download(Ctx(), o, @"D:\s", @"D:\cache\info.json", "https://www.youtube.com/watch?v=jNQXAC9IVRw", 800);
        Assert.Contains("-x", a);
        AssertPair(a, "--audio-format", "mp3");
        AssertPair(a, "--audio-quality", "320K");
        AssertPair(a, "--limit-rate", "800K");
        Assert.DoesNotContain("--write-subs", a);       // 오디오에는 자막을 넣지 않는다
        Assert.DoesNotContain("--embed-thumbnail", a);
        Assert.DoesNotContain("--embed-metadata", a);
        Assert.DoesNotContain("-S", a);
        Assert.Equal(new[] { "--load-info-json", @"D:\cache\info.json" }, a.TakeLast(2));
        Assert.DoesNotContain("https://www.youtube.com/watch?v=jNQXAC9IVRw", a);
    }

    [Fact]
    public void Empty_format_spec_falls_back_to_best()
    {
        var o = new DownloadOptions { Kind = MediaKind.M4a, FormatSpec = " " };
        var a = YtDlpArgs.Download(Ctx(), o, @"D:\s", null, "u", 0);
        AssertPair(a, "-f", "bv*+ba/b");
        AssertPair(a, "--audio-format", "m4a");
    }

    [Fact]
    public void Display_string_quotes_arguments_with_special_characters()
    {
        var s = YtDlpArgs.ToDisplayString(@"C:\tools\yt-dlp\yt-dlp.exe", new[] { "-f", "bv*+ba/b", "-P", @"home:C:\My Videos", "a|b", "say \"hi\"", "" });
        Assert.Equal(@"yt-dlp.exe -f bv*+ba/b -P ""home:C:\My Videos"" ""a|b"" ""say \""hi\"""" """"", s);
    }

    private static void AssertPair(IReadOnlyList<string> args, string name, string value)
    {
        var i = args.ToList().IndexOf(name);
        Assert.True(i >= 0, $"{name} 인수가 없습니다");
        Assert.True(i + 1 < args.Count, $"{name} 값이 없습니다");
        Assert.Equal(value, args[i + 1]);
    }
}
