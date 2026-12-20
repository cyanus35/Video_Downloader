using System.ComponentModel;
using System.Net;

namespace YTDownloader.Tests;

public class YtDlpErrorsTests
{
    [Theory]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm your age. This video may be inappropriate for some users.", ErrorHint.UseCookies)]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm you’re not a bot.", ErrorHint.UseCookies)]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access to this video", ErrorHint.Unavailable)]
    [InlineData("ERROR: [youtube] abc: Video unavailable. This video has been removed by the uploader", ErrorHint.Unavailable)]
    [InlineData("ERROR: [youtube] abc: This live event will begin in 3 hours.", ErrorHint.LiveStream)]
    [InlineData("ERROR: [youtube] abc: Requested format is not available. Use --list-formats", ErrorHint.ChangeFormat)]
    [InlineData("ERROR: unable to download video data: HTTP Error 403: Forbidden", ErrorHint.UpdateYtDlp)]
    [InlineData("ERROR: unable to download video data: HTTP Error 429: Too Many Requests", ErrorHint.Retry)]
    [InlineData("ERROR: [Errno 28] No space left on device", ErrorHint.DiskFull)]
    [InlineData("ERROR: unable to open for writing: [WinError 206] The filename or extension is too long", ErrorHint.PathProblem)]
    [InlineData("ERROR: [WinError 5] Access is denied: 'D:\\x'", ErrorHint.PathProblem)]
    [InlineData("ERROR: You have requested merging of multiple formats but ffmpeg is not installed.", ErrorHint.InstallTools)]
    [InlineData("ERROR: [youtube] abc: Unable to download API page: <urlopen error [Errno 11001] getaddrinfo failed>", ErrorHint.Network)]
    [InlineData("ERROR: [youtube] abc: Unable to extract initial player response; please report this issue", ErrorHint.UpdateYtDlp)]
    [InlineData("ERROR: [download] Got error: The read operation timed out", ErrorHint.Network)]
    [InlineData("ERROR: Postprocessing: Conversion failed!", ErrorHint.ChangeFormat)]
    public void Classifies_common_errors(string line, ErrorHint expected)
    {
        var info = YtDlpErrors.Classify(new[] { "[youtube] Extracting URL", line }, 1);
        Assert.Equal(expected, info.Hint);
        Assert.False(string.IsNullOrWhiteSpace(info.Message));
        Assert.Contains(line, info.Detail);
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: No supported JavaScript runtime could be found")]
    [InlineData("ERROR: [youtube] abc: n challenge solving failed: Some formats may be missing. See https://github.com/yt-dlp/yt-dlp/wiki/EJS")]
    [InlineData("ERROR: [jsc] Remote components challenge solver script (deno) were skipped. Use --remote-components ejs:github")]
    public void Javascript_challenge_problems_ask_for_update(string line)
        => Assert.Equal(ErrorHint.UpdateYtDlp, YtDlpErrors.Classify(new[] { line }, 1).Hint);

    [Theory]
    [InlineData("ERROR: [youtube] xEjSabcdefg: unable to download video data: HTTP Error 429: Too Many Requests", ErrorHint.Retry)]
    [InlineData("ERROR: [youtube] xEjSabcdefg: [Errno 28] No space left on device", ErrorHint.DiskFull)]
    [InlineData("ERROR: [youtube] abcdefgxejs: Got error: The read operation timed out", ErrorHint.Network)]
    public void Video_id_containing_ejs_is_not_mistaken_for_js_runtime_problem(string line, ErrorHint expected)
        => Assert.Equal(expected, YtDlpErrors.Classify(new[] { line }, 1).Hint);

    [Fact]
    public void Warning_text_is_used_when_error_line_is_unknown()
    {
        var info = YtDlpErrors.Classify(new[]
        {
            "WARNING: [youtube] abc: Sign in to confirm you’re not a bot",
            "ERROR: [youtube] abc: something new",
        }, 1);
        Assert.Equal(ErrorHint.UseCookies, info.Hint);
    }

    [Fact]
    public void Error_lines_win_over_warnings()
    {
        var info = YtDlpErrors.Classify(new[]
        {
            "WARNING: [youtube] abc: Some formats may be missing",
            "ERROR: [youtube] abc: Private video",
        }, 1);
        Assert.Equal(ErrorHint.Unavailable, info.Hint);
    }

    [Fact]
    public void Unknown_error_keeps_short_original_text()
    {
        var info = YtDlpErrors.Classify(new[] { "ERROR: something completely new happened" }, 1);
        Assert.Equal(ErrorHint.Retry, info.Hint);
        Assert.Contains("something completely new happened", info.Message);
    }

    [Fact]
    public void Empty_output_mentions_exit_code()
    {
        var info = YtDlpErrors.Classify(Array.Empty<string>(), -1073741819);
        Assert.Contains("-1073741819", info.Message);
    }

    [Fact]
    public void Maps_exceptions()
    {
        Assert.Equal(ErrorHint.None, YtDlpErrors.FromException(new OperationCanceledException()).Hint);
        Assert.Equal(ErrorHint.PathProblem, YtDlpErrors.FromException(new UnauthorizedAccessException("x")).Hint);
        Assert.Equal(ErrorHint.Network, YtDlpErrors.FromException(new HttpRequestException("x", null, HttpStatusCode.BadGateway)).Hint);
        Assert.Equal(ErrorHint.DiskFull, YtDlpErrors.FromException(new IOException("full", unchecked((int)0x80070070))).Hint);
        var notFound = new ProcessStartException(@"C:\tools\yt-dlp.exe", new Win32Exception(2));
        Assert.Equal(ErrorHint.InstallTools, YtDlpErrors.FromException(notFound).Hint);
        Assert.Contains("yt-dlp.exe", YtDlpErrors.FromException(notFound).Message);
        Assert.Equal(ErrorHint.PathProblem, YtDlpErrors.FromException(new PathTooLongException()).Hint);
        Assert.Equal(ErrorHint.Retry, YtDlpErrors.FromException(new InvalidOperationException("x")).Hint);
        Assert.Equal(ErrorHint.Retry, YtDlpErrors.FromException(new IOException("other")).Hint);

        var custom = new ErrorInfo("직접 만든 오류", ErrorHint.ChangeFormat);
        Assert.Same(custom, YtDlpErrors.FromException(new YtDlpException(custom)));
    }

    [Theory]
    [InlineData(5, ErrorHint.Antivirus)]
    [InlineData(225, ErrorHint.Antivirus)]
    [InlineData(1260, ErrorHint.Antivirus)]
    [InlineData(193, ErrorHint.InstallTools)]
    [InlineData(3, ErrorHint.InstallTools)]
    [InlineData(1450, ErrorHint.InstallTools)]
    public void Maps_process_start_errors(int nativeCode, ErrorHint expected)
    {
        var ex = new ProcessStartException(@"C:\tools\ffmpeg\bin\ffmpeg.exe", new Win32Exception(nativeCode));
        Assert.Equal(nativeCode, ex.NativeErrorCode);
        Assert.Equal(expected, YtDlpErrors.FromException(ex).Hint);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), true)]  // ERROR_DISK_FULL
    [InlineData(unchecked((int)0x80070027), true)]  // ERROR_HANDLE_DISK_FULL
    [InlineData(unchecked((int)0x80070020), false)] // 공유 위반
    public void Detects_disk_full(int hresult, bool expected)
        => Assert.Equal(expected, YtDlpErrors.IsDiskFull(new IOException("x", hresult)));
}
