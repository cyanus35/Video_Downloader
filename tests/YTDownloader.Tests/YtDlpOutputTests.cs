namespace YTDownloader.Tests;

public class YtDlpOutputTests
{
    [Fact]
    public void Parses_progress_line()
    {
        var e = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse(
            "__YTD_P__|downloading|1048576|4194304|NA|524288.5|6|137|3|12"));
        Assert.Equal("downloading", e.Status);
        Assert.Equal(1048576, e.Downloaded);
        Assert.Equal(4194304, e.Total);
        Assert.Equal(524288.5, e.Speed);
        Assert.Equal(6, e.Eta);
        Assert.Equal("137", e.FormatId);
        Assert.Equal(3, e.FragmentIndex);
        Assert.Equal(12, e.FragmentCount);
    }

    [Fact]
    public void Uses_estimate_when_total_is_missing_and_tolerates_none_values()
    {
        var e = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse("[download] __YTD_P__|downloading|10|NA|2000.7|None|NA|null|NA|NA"));
        Assert.Equal(2000, e.Total);
        Assert.Null(e.Speed);
        Assert.Null(e.Eta);
        Assert.Null(e.FormatId);
        Assert.Null(e.FragmentIndex);
    }

    [Theory]
    [InlineData("__YTD_P__|downloading|nan|inf|-5|x|y")]
    [InlineData("__YTD_P__|downloading|1e30|NA|NA|NA|NA")]
    public void Invalid_numbers_become_null(string line)
    {
        var e = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse(line));
        Assert.Null(e.Downloaded);
        Assert.Null(e.Speed);
    }

    [Fact]
    public void Parses_postprocess_and_final_file()
    {
        var pp = Assert.IsType<PostProcessEvent>(YtDlpOutput.Parse("__YTD_PP__|started|Merger"));
        Assert.Equal("started", pp.Status);
        Assert.Equal("Merger", pp.Processor);

        var f = Assert.IsType<FinalFileEvent>(YtDlpOutput.Parse(@"__YTD_F__|C:\dl\.ytdl-staging\abc\jNQXAC9IVRw.mp4"));
        Assert.Equal(@"C:\dl\.ytdl-staging\abc\jNQXAC9IVRw.mp4", f.Path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[youtube] Extracting URL")]
    [InlineData("__YTD_F__|NA")]
    [InlineData("__YTD_P__|too|few")]
    [InlineData("__YTD_PP__|onlystatus")]
    public void Ignores_other_lines(string? line) => Assert.Null(YtDlpOutput.Parse(line));
}
