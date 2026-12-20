namespace YTDownloader.Tests;

public class FormatSelectorTests
{
    private static readonly VideoInfo Zoo = TestData.Video("zoo.json");
    private static readonly VideoInfo Multi = TestData.Video("multi_audio.json");

    [Theory]
    [InlineData("avc1.640028", VideoCodecFamily.H264)]
    [InlineData("h264", VideoCodecFamily.H264)]
    [InlineData("vp09.00.40.08", VideoCodecFamily.Vp9)]
    [InlineData("vp9", VideoCodecFamily.Vp9)]
    [InlineData("av01.0.08M.08", VideoCodecFamily.Av1)]
    [InlineData("hev1.1.6.L93.B0", VideoCodecFamily.H265)]
    [InlineData("vp8", VideoCodecFamily.Vp8)]
    [InlineData("theora", VideoCodecFamily.Other)]
    [InlineData(null, VideoCodecFamily.Other)]
    public void Recognises_codec_families(string? vcodec, VideoCodecFamily expected)
        => Assert.Equal(expected, FormatSelector.CodecFamily(vcodec));

    [Fact]
    public void Video_options_pick_one_format_per_resolution()
    {
        var options = FormatSelector.GetVideoOptions(Zoo, CodecPreference.Compatible);
        Assert.Equal(new[] { 240, 144 }, options.Select(o => o.Resolution));

        // 호환성 우선: H.264, 같은 코덱이면 HLS보다 https, 영상+소리 합본(18)보다 영상 전용
        Assert.Equal("133", options[0].Format.Id);
        Assert.Equal("160", options[1].Format.Id);
        Assert.All(options, o => Assert.Equal(VideoCodecFamily.H264, o.Codec));

        // 예상 크기 = 영상 + 함께 받을 오디오(140)
        Assert.Equal(433081 + 309288, options[0].EstimatedSize);
        Assert.Equal("240p · H.264 · 약 725 KB", options[0].Label);
        Assert.Equal("240p · H.264", options[0].ShortLabel);
    }

    [Fact]
    public void Efficient_preference_prefers_vp9()
    {
        var options = FormatSelector.GetVideoOptions(Zoo, CodecPreference.Efficient);
        Assert.Equal("242", options[0].Format.Id);
        Assert.Equal("278", options[1].Format.Id);
        Assert.All(options, o => Assert.Equal(VideoCodecFamily.Vp9, o.Codec));
    }

    [Fact]
    public void Premium_and_storyboard_formats_are_not_offered()
    {
        var options = FormatSelector.GetVideoOptions(Multi, CodecPreference.Efficient);
        Assert.Equal(new[] { 1080, 720, 480, 360, 240, 144 }, options.Select(o => o.Resolution));
        Assert.DoesNotContain(options, o => o.Format.Id == "616" || o.Format.Id.StartsWith("sb", StringComparison.Ordinal));
        Assert.Equal("248", options[0].Format.Id);

        var compatible = FormatSelector.GetVideoOptions(Multi, CodecPreference.Compatible);
        Assert.Equal("137", compatible[0].Format.Id);
        Assert.Equal("1080p (FHD) · H.264 · 약 583 MB", compatible[0].Label);
    }

    [Fact]
    public void High_frame_rate_and_hdr_are_separate_options()
    {
        var info = new VideoInfo
        {
            Id = "abcdefghijk",
            Title = "t",
            Duration = 10,
            Formats = new[]
            {
                Fmt("299", "avc1.64002a", 1920, 1080, fps: 60, size: 2000),
                Fmt("137", "avc1.640028", 1920, 1080, fps: 30, size: 1000),
                Fmt("337", "vp09.02.51.10", 3840, 2160, fps: 60, size: 9000, hdr: "HDR10"),
                Audio("140", "mp4a.40.2", abr: 128, size: 100),
            },
        };
        var options = FormatSelector.GetVideoOptions(info, CodecPreference.Compatible);
        Assert.Equal(3, options.Count);
        Assert.Equal("2160p60 HDR (4K) · VP9 · 약 8.9 KB", options[0].Label);
        Assert.Equal("1080p60 (FHD) · H.264 · 약 2.1 KB", options[1].Label);
        Assert.Equal("1080p (FHD) · H.264 · 약 1.1 KB", options[2].Label);
        Assert.True(options[1].HighFps);
        Assert.False(options[2].HighFps);
    }

    [Fact]
    public void Vertical_video_uses_short_side_as_resolution()
    {
        var f = Fmt("1", "avc1", 1080, 1920, fps: 30, size: 1);
        Assert.Equal(1080, f.Resolution);
    }

    [Theory]
    [InlineData(1080, 1080)]
    [InlineData(720, 720)]
    [InlineData(2160, 1080)] // 선호보다 높은 화질이 없으면 있는 것 중 최고
    [InlineData(0, 1080)]    // 0 = 최고 화질
    [InlineData(100, 144)]   // 선호보다 낮은 화질이 없으면 가장 낮은 화질
    public void Chooses_default_quality(int preferred, int expected)
    {
        var options = FormatSelector.GetVideoOptions(Multi, CodecPreference.Compatible);
        Assert.Equal(expected, FormatSelector.ChooseDefault(options, preferred)!.Resolution);
    }

    [Fact]
    public void Choose_default_of_empty_list_is_null()
        => Assert.Null(FormatSelector.ChooseDefault(Array.Empty<VideoOption>(), 1080));

    [Fact]
    public void Audio_tracks_list_original_first_then_korean()
    {
        var tracks = FormatSelector.GetAudioTracks(Multi);
        Assert.Equal(24, tracks.Count); // 음성 전용 형식의 언어 수(영상 합본 18의 'en'은 제외)
        Assert.Equal("en-US", tracks[0].Language);
        Assert.True(tracks[0].IsOriginal);
        Assert.Equal("영어(미국) (원본)", tracks[0].Label);
        Assert.Equal("ko", tracks[1].Language);
        Assert.Equal("한국어", tracks[1].Label);
        Assert.Single(tracks, t => t.IsOriginal);
        Assert.Equal(tracks.Count, tracks.Select(t => t.Language).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Single_language_video_has_no_audio_track_choice()
        => Assert.Empty(FormatSelector.GetAudioTracks(Zoo));

    [Theory]
    [InlineData(MediaKind.Video, null, "140-23")]  // 원본 언어, DRC 제외, AAC 우선
    [InlineData(MediaKind.Video, "ko", "140-11")]
    [InlineData(MediaKind.Video, "KO", "140-11")]  // 대소문자 무시
    [InlineData(MediaKind.Video, "en", "140-23")]  // 'en' → 'en-US'(언어 앞부분 일치)
    [InlineData(MediaKind.Video, "xx", "140-23")]  // 없는 언어 → 원본 언어(임의의 더빙 언어가 아님)
    [InlineData(MediaKind.Mp3, null, "140-23")]    // MP3는 원음 비트레이트가 높은 것
    [InlineData(MediaKind.M4a, "ja", "140-13")]
    public void Picks_audio_format(MediaKind kind, string? language, string expected)
        => Assert.Equal(expected, FormatSelector.PickAudio(Multi, kind, language)!.Id);

    [Fact]
    public void Picks_aac_for_mp4_and_best_bitrate_for_mp3()
    {
        var info = new VideoInfo
        {
            Id = "x",
            Title = "t",
            Formats = new[]
            {
                Audio("140", "mp4a.40.2", abr: 128, size: 100),
                Audio("251", "opus", abr: 160, size: 120),
                Audio("251-drc", "opus", abr: 170, size: 130),
            },
        };
        Assert.Equal("140", FormatSelector.PickAudio(info, MediaKind.Video, null)!.Id);
        Assert.Equal("140", FormatSelector.PickAudio(info, MediaKind.M4a, null)!.Id);
        Assert.Equal("251", FormatSelector.PickAudio(info, MediaKind.Mp3, null)!.Id); // DRC는 높은 비트레이트여도 제외
    }

    [Fact]
    public void Pick_audio_returns_null_without_audio()
    {
        var info = new VideoInfo { Id = "x", Title = "t", Formats = new[] { Fmt("137", "avc1", 1920, 1080, 30, 1) } };
        Assert.Null(FormatSelector.PickAudio(info, MediaKind.Video, null));
    }

    [Fact]
    public void Plans_video_with_selected_audio_and_fallbacks()
    {
        var option = FormatSelector.GetVideoOptions(Multi, CodecPreference.Compatible)[0];
        var plan = FormatSelector.PlanVideo(Multi, option, CodecPreference.Compatible, "ko");
        Assert.Equal(MediaKind.Video, plan.Kind);
        Assert.Equal("137+140-11/bv*+ba[language^=ko]/bv*+ba/b", plan.FormatSpec);
        Assert.Equal("lang,res:1080,fps,+hdr,vcodec:h264,acodec:aac", plan.SortSpec);
        Assert.Equal(586770055L + 24944752L, plan.EstimatedSize);
        Assert.Equal("1080p · H.264 · 한국어", plan.QualityLabel);
        Assert.Equal(new[] { new PlannedPart("137", 586770055), new PlannedPart("140-11", 24944752) }, plan.Parts);
    }

    [Fact]
    public void Plans_video_with_original_audio_when_language_is_unsafe_or_missing()
    {
        var option = FormatSelector.GetVideoOptions(Zoo, CodecPreference.Compatible)[0];
        var plan = FormatSelector.PlanVideo(Zoo, option, CodecPreference.Compatible, null);
        Assert.Equal("133+140/bv*+ba/b", plan.FormatSpec);
        Assert.Equal("240p · H.264", plan.QualityLabel);
        Assert.Equal(2, plan.Parts.Count);

        var multiOption = FormatSelector.GetVideoOptions(Multi, CodecPreference.Compatible)[0];
        var unsafePlan = FormatSelector.PlanVideo(Multi, multiOption, CodecPreference.Compatible, "ko]/b");
        Assert.Equal("137+140-23/bv*+ba/b", unsafePlan.FormatSpec);
        Assert.DoesNotContain("]", unsafePlan.QualityLabel);
    }

    [Fact]
    public void Plans_video_that_already_has_audio()
    {
        var f18 = Multi.Formats.Single(f => f.Id == "18");
        var option = new VideoOption(360, false, 24, false, f18, VideoCodecFamily.H264, 134040684, "");
        var plan = FormatSelector.PlanVideo(Multi, option, CodecPreference.Compatible, "ko");
        Assert.Equal("18/bv*+ba/b", plan.FormatSpec);
        Assert.Single(plan.Parts);
    }

    [Fact]
    public void Plans_video_without_any_audio_format()
    {
        var info = new VideoInfo { Id = "x", Title = "t", Duration = 10, Formats = new[] { Fmt("137", "avc1", 1920, 1080, 30, 1000) } };
        var option = FormatSelector.GetVideoOptions(info, CodecPreference.Compatible)[0];
        var plan = FormatSelector.PlanVideo(info, option, CodecPreference.Compatible, null);
        Assert.Equal("137+ba/bv*+ba/b", plan.FormatSpec);
        Assert.Equal(1000, plan.EstimatedSize);
    }

    [Fact]
    public void Plans_mp3()
    {
        var plan = FormatSelector.PlanAudio(Multi, MediaKind.Mp3, 320, null);
        Assert.Equal("140-23/ba/b", plan.FormatSpec);
        Assert.Null(plan.SortSpec);
        Assert.Equal("MP3 · 320kbps", plan.QualityLabel);
        Assert.Equal(1541L * 320 * 1000 / 8, plan.EstimatedSize); // 결과 MP3 크기 = 길이 × 비트레이트
        Assert.Equal(new[] { new PlannedPart("140-23", 24944676) }, plan.Parts); // 진행률은 받는 원본 크기 기준
    }

    [Fact]
    public void Plans_m4a_with_language()
    {
        var plan = FormatSelector.PlanAudio(Multi, MediaKind.M4a, 192, "ko");
        Assert.Equal("140-11/ba[language^=ko]/ba/b", plan.FormatSpec);
        Assert.Equal("lang,acodec:aac", plan.SortSpec);
        Assert.Equal("M4A · AAC 129kbps · 한국어", plan.QualityLabel);
        Assert.Equal(24944752, plan.EstimatedSize);
    }

    [Fact]
    public void M4a_from_non_aac_source_says_it_converts()
    {
        var info = new VideoInfo { Id = "x", Title = "t", Formats = new[] { Audio("251", "opus", abr: 160, size: 120) } };
        Assert.Equal("M4A · AAC 변환", FormatSelector.PlanAudio(info, MediaKind.M4a, 192, null).QualityLabel);
    }

    [Fact]
    public void Plans_audio_without_audio_formats_generically()
    {
        var info = new VideoInfo { Id = "x", Title = "t", Duration = 60, Formats = new[] { Fmt("137", "avc1", 1920, 1080, 30, 1) } };
        var plan = FormatSelector.PlanAudio(info, MediaKind.Mp3, 128, null);
        Assert.Equal("ba/b", plan.FormatSpec);
        Assert.Equal(60L * 128 * 1000 / 8, plan.EstimatedSize);
        Assert.Empty(plan.Parts);
        Assert.Throws<ArgumentException>(() => FormatSelector.PlanAudio(info, MediaKind.Video, 128, null));
    }

    [Theory]
    [InlineData(MediaKind.Mp3, 0, CodecPreference.Compatible, "ba/b", null, "MP3 · 192kbps")]
    [InlineData(MediaKind.M4a, 0, CodecPreference.Compatible, "ba/b", "lang,acodec:aac", "M4A · AAC")]
    [InlineData(MediaKind.Video, 1080, CodecPreference.Compatible, "bv*+ba/b", "lang,res:1080,fps,+hdr,vcodec:h264,acodec:aac", "최대 1080p")]
    [InlineData(MediaKind.Video, 0, CodecPreference.Efficient, "bv*+ba/b", "lang,fps,+hdr,vcodec:vp9,acodec:aac", "최고 화질")]
    public void Generic_plans(MediaKind kind, int res, CodecPreference pref, string spec, string? sort, string label)
    {
        var plan = FormatSelector.GenericPlan(kind, res, pref, 192);
        Assert.Equal(spec, plan.FormatSpec);
        Assert.Equal(sort, plan.SortSpec);
        Assert.Equal(label, plan.QualityLabel);
        Assert.Null(plan.EstimatedSize);
    }

    [Theory]
    [InlineData("ko", "ko")]
    [InlineData(" en-US ", "en-US")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("en_US", null)]
    [InlineData("ko]", null)]
    [InlineData("ko,en", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("abcdefghijklmnopqrstu", null)]
    public void Safe_language_allows_only_simple_codes(string? input, string? expected)
        => Assert.Equal(expected, FormatSelector.SafeLanguage(input));

    [Theory]
    [InlineData(4320, "8K")]
    [InlineData(2160, "4K")]
    [InlineData(1440, "QHD")]
    [InlineData(1080, "FHD")]
    [InlineData(720, "HD")]
    [InlineData(480, "")]
    public void Resolution_tags(int res, string tag) => Assert.Equal(tag, FormatSelector.ResolutionTag(res));

    private static MediaFormat Fmt(string id, string vcodec, int w, int h, double fps, long size, string hdr = "SDR")
        => new() { Id = id, Ext = "mp4", Protocol = "https", VCodec = vcodec, ACodec = "none", Width = w, Height = h, Fps = fps, FileSize = size, DynamicRange = hdr };

    private static MediaFormat Audio(string id, string acodec, double abr, long size)
        => new() { Id = id, Ext = acodec.StartsWith("mp4a", StringComparison.Ordinal) ? "m4a" : "webm", Protocol = "https", VCodec = "none", ACodec = acodec, Abr = abr, FileSize = size };
}
