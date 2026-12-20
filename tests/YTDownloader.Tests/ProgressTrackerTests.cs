namespace YTDownloader.Tests;

public class ProgressTrackerTests
{
    private static ProgressEvent P(string formatId, long? downloaded, long? total, string status = "downloading",
        double? speed = null, double? eta = null, int? fragIndex = null, int? fragCount = null)
        => new(status, downloaded, total, speed, eta, formatId, fragIndex, fragCount);

    [Fact]
    public void Starts_in_starting_phase()
    {
        var t = new ProgressTracker(null);
        var s = t.Snapshot();
        Assert.Equal(DownloadPhase.Starting, s.Phase);
        Assert.Equal(0, s.Fraction);
        Assert.Null(s.Total);
    }

    [Fact]
    public void Weights_parts_by_reported_size()
    {
        var t = new ProgressTracker(new[] { new PlannedPart("137", 900), new PlannedPart("140", 100) });
        Assert.True(t.OnProgress(P("137", 450, 900)));   // 첫 진행 → 단계 변경
        Assert.False(t.OnProgress(P("137", 450, 900)));
        var s = t.Snapshot();
        Assert.Equal(DownloadPhase.Downloading, s.Phase);
        Assert.Equal(0.45, s.Fraction, 6);
        Assert.Equal(1000, s.Total);
        Assert.Equal(450, s.Downloaded);

        t.OnProgress(P("137", 900, 900, "finished"));
        t.OnProgress(P("140", 50, 100));
        s = t.Snapshot();
        Assert.Equal(0.95, s.Fraction, 6);
        Assert.Equal(950, s.Downloaded);
    }

    [Fact]
    public void Uses_planned_size_when_size_is_not_reported()
    {
        var t = new ProgressTracker(new[] { new PlannedPart("137", 800), new PlannedPart("140", 200) });
        t.OnProgress(P("137", 400, null));
        var s = t.Snapshot();
        Assert.Equal(0.4, s.Fraction, 6);
        Assert.Equal(1000, s.Total);
    }

    [Fact]
    public void Uses_average_and_fragments_when_sizes_are_unknown()
    {
        var t = new ProgressTracker(null);
        t.OnProgress(P("a", 100, 100, "finished"));
        t.OnProgress(P("b", 12345, null, fragIndex: 5, fragCount: 10));
        var s = t.Snapshot();
        Assert.Equal(0.75, s.Fraction, 6); // (100×1 + 평균100×0.5) / 200
        Assert.Null(s.Total);              // 전체 크기를 모르면 표시하지 않는다
    }

    [Fact]
    public void Shown_value_never_goes_backwards()
    {
        var t = new ProgressTracker(null);
        t.OnProgress(P("137", 90, 100));
        Assert.Equal(0.9, t.Snapshot().Fraction, 6);
        t.OnProgress(P("140", 0, 100)); // 예상하지 못한 두 번째 부분 → 실제 계산값은 0.45
        Assert.Equal(0.9, t.Snapshot().Fraction, 6);
        t.OnProgress(P("140", 100, 100));
        Assert.Equal(0.95, t.Snapshot().Fraction, 6);
    }

    [Fact]
    public void Download_stays_below_100_percent_until_processing()
    {
        var t = new ProgressTracker(null);
        t.OnProgress(P("18", 100, 100));
        Assert.Equal(0.999, t.Snapshot().Fraction, 6);

        Assert.True(t.OnPostProcess(new PostProcessEvent("started", "Merger")));
        var s = t.Snapshot();
        Assert.Equal(DownloadPhase.Processing, s.Phase);
        Assert.Equal(1, s.Fraction);
        Assert.Equal("Merger", s.Processor);
        Assert.Null(s.Speed);
        Assert.Null(s.Eta);
    }

    [Fact]
    public void Post_process_reports_only_real_changes()
    {
        var t = new ProgressTracker(null);
        Assert.True(t.OnPostProcess(new PostProcessEvent("started", "Merger")));
        Assert.False(t.OnPostProcess(new PostProcessEvent("processing", "Merger")));
        Assert.False(t.OnPostProcess(new PostProcessEvent("finished", "Merger")));
        Assert.True(t.OnPostProcess(new PostProcessEvent("started", "EmbedThumbnail")));
        Assert.False(t.OnPostProcess(new PostProcessEvent("finished", "MoveFiles")));
        Assert.Equal("EmbedThumbnail", t.Snapshot().Processor);
    }

    [Fact]
    public void Eta_is_computed_from_speed_and_remaining_bytes()
    {
        var t = new ProgressTracker(null);
        t.OnProgress(P("18", 250, 1000, speed: 50, eta: 99));
        var s = t.Snapshot();
        Assert.Equal(15, s.Eta!.Value, 6);
        Assert.Equal(50, s.Speed);

        var unknown = new ProgressTracker(null);
        unknown.OnProgress(P("18", 250, null, speed: 50, eta: 99, fragIndex: 1, fragCount: 4));
        Assert.Equal(99, unknown.Snapshot().Eta); // 전체 크기를 모르면 yt-dlp가 알려준 값
    }

    [Fact]
    public void Finished_part_without_size_counts_its_bytes()
    {
        var t = new ProgressTracker(null);
        t.OnProgress(P("18", 500, null, "finished", speed: 10));
        var s = t.Snapshot();
        Assert.Equal(500, s.Total);
        Assert.Equal(500, s.Downloaded);
        Assert.Null(s.Speed); // 끝난 부분의 속도는 지운다
    }

    [Fact]
    public void Touch_updates_last_activity()
    {
        var t = new ProgressTracker(null);
        var before = t.LastActivityUtc;
        Thread.Sleep(20);
        t.Touch();
        Assert.True(t.LastActivityUtc > before);
        Assert.Equal(DateTimeKind.Utc, t.LastActivityUtc.Kind);
    }

    [Fact]
    public void Is_safe_under_concurrent_updates()
    {
        var t = new ProgressTracker(new[] { new PlannedPart("137", 1000), new PlannedPart("140", 1000) });
        Parallel.For(0, 2000, i =>
        {
            if (i % 3 == 0) t.Snapshot();
            else t.OnProgress(P(i % 2 == 0 ? "137" : "140", i % 1000, 1000));
        });
        var s = t.Snapshot();
        Assert.InRange(s.Fraction, 0, 0.999);
    }

    [Theory]
    [InlineData("Merger", MediaKind.Video, "영상과 소리를 합치는 중…")]
    [InlineData("ExtractAudio", MediaKind.Mp3, "MP3로 변환하는 중…")]
    [InlineData("ExtractAudio", MediaKind.M4a, "오디오를 추출하는 중…")]
    [InlineData("EmbedThumbnail", MediaKind.Video, "썸네일을 넣는 중…")]
    [InlineData("FixupM3u8", MediaKind.Video, "파일을 보정하는 중…")]
    [InlineData("FFmpegSubtitlesConvertor", MediaKind.Video, "자막을 변환하는 중…")]
    [InlineData(null, MediaKind.Video, "마무리하는 중…")]
    [InlineData("SomethingNew", MediaKind.Video, "마무리하는 중…")]
    public void Processor_names_are_shown_in_korean(string? processor, MediaKind kind, string expected)
        => Assert.Equal(expected, ProgressTracker.ProcessorText(processor, kind));
}
