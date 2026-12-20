using System.Diagnostics;

namespace YTDownloader.Tests;

/// <summary>
/// 실제 yt-dlp/FFmpeg로 짧은 영상(19초)을 받아 보는 통합 테스트.
/// 앱(Debug, 포터블 모드)이 설치해 둔 구성 요소를 그대로 쓰고, 없으면 건너뛴다(통과로 표시).
/// 인터넷 없이 돌릴 때는 환경 변수 YTD_SKIP_NETWORK_TESTS=1.
/// </summary>
public class RealDownloadTests
{
    [Fact]
    public async Task Downloads_short_video_end_to_end()
    {
        using var dir = new TestData.TempDir();
        var tools = await FindToolsAsync(dir.Path);
        if (tools == null) return;

        var target = Path.Combine(dir.Path, "받은 영상");
        var (manager, done) = CreateManager(tools, dir.Path);
        using (manager)
        {
            // 144p 영상 + 48kbps 오디오를 받아 FFmpeg로 합친다(형식이 바뀌면 가장 작은 것으로 대체)
            var item = manager.Enqueue(new DownloadRequest
            {
                Url = "https://www.youtube.com/watch?v=jNQXAC9IVRw",
                VideoId = "jNQXAC9IVRw",
                Title = "Me at the zoo: 테스트/다운로드?",
                TargetFolder = target,
                Parts = new[] { new PlannedPart("160", 195278), new PlannedPart("139", 117526) },
                Options = new DownloadOptions
                {
                    Kind = MediaKind.Video,
                    FormatSpec = "160+139/wv*+wa/w",
                    QualityLabel = "144p · H.264",
                    EmbedThumbnail = true,
                    EmbedMetadata = true,
                },
            });

            var finished = await done.Task.WaitAsync(TimeSpan.FromMinutes(4));
            await manager.ShutdownAsync(TimeSpan.FromSeconds(10));
            Assert.Same(item, finished);
            Assert.True(finished.Status == DownloadStatus.Completed, $"{finished.Status}: {finished.ErrorMessage}\n{finished.ErrorDetail}");

            var path = Assert.IsType<string>(finished.FilePath);
            Assert.True(File.Exists(path));
            Assert.Equal("Me at the zoo： 테스트⧸다운로드？.mp4", Path.GetFileName(path)); // 금지 문자는 비슷한 전각 문자로
            Assert.Equal(target, Path.GetDirectoryName(path));
            Assert.True(new FileInfo(path).Length > 50_000);
            Assert.Equal(new FileInfo(path).Length, finished.Record.FileSize);
            Assert.Null(finished.Record.StagingDir);
            Assert.False(Directory.Exists(Path.Combine(target, DownloadManager.StagingFolderName))); // 빈 임시 폴더까지 정리
            Assert.Equal(new[] { path }, Directory.GetFiles(target)); // 썸네일·자막 등 부산물이 남지 않는다
            Assert.Equal(100, finished.Progress); // 화면 진행률은 퍼센트

            // ffprobe로 영상·오디오 스트림 확인
            var ffprobe = Path.Combine(tools.FfmpegDir!, "ffprobe.exe");
            var (code, output) = await ProcessRunner.RunSimpleAsync(ffprobe,
                new[] { "-v", "error", "-show_entries", "stream=codec_type", "-of", "csv=p=0", path }, TimeSpan.FromSeconds(30));
            Assert.Equal(0, code);
            Assert.Contains("video", output);
            Assert.Contains("audio", output);
        }

        // 기록 파일에 완료 상태로 남는다
        var history = HistoryStore.Load(Path.Combine(dir.Path, "downloads.json"));
        Assert.Equal(DownloadStatus.Completed, Assert.Single(history).Status);
    }

    [Fact]
    public async Task Downloads_only_the_chosen_range()
    {
        using var dir = new TestData.TempDir();
        var tools = await FindToolsAsync(dir.Path);
        if (tools == null) return;

        var target = Path.Combine(dir.Path, "구간");
        var (manager, done) = CreateManager(tools, dir.Path);
        using (manager)
        {
            var item = manager.Enqueue(new DownloadRequest
            {
                Url = "https://www.youtube.com/watch?v=jNQXAC9IVRw",
                VideoId = "jNQXAC9IVRw",
                Title = "zoo" + TimeCode.FileSuffix(5, 12),
                Duration = 19,
                TargetFolder = target,
                EstimatedSize = 120_000,
                Options = new DownloadOptions
                {
                    Kind = MediaKind.Video,
                    FormatSpec = "160+139/wv*+wa/w",
                    QualityLabel = "144p",
                    EmbedThumbnail = true,
                    EmbedMetadata = true,
                    ClipStart = 5,
                    ClipEnd = 12,
                },
            });

            var finished = await done.Task.WaitAsync(TimeSpan.FromMinutes(4));
            await manager.ShutdownAsync(TimeSpan.FromSeconds(10));
            Assert.Same(item, finished);
            Assert.True(finished.Status == DownloadStatus.Completed, $"{finished.Status}: {finished.ErrorMessage}\n{finished.ErrorDetail}");
            var path = Assert.IsType<string>(finished.FilePath);
            Assert.Equal("zoo (0.05-0.12).mp4", Path.GetFileName(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(target));
            Assert.Equal(100, finished.Progress);
            Assert.Contains("0:05~0:12", finished.FormatLabel);

            var ffprobe = Path.Combine(tools.FfmpegDir!, "ffprobe.exe");
            var (code, output) = await ProcessRunner.RunSimpleAsync(ffprobe,
                new[] { "-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "csv=p=0", path }, TimeSpan.FromSeconds(30));
            Assert.Equal(0, code);
            Assert.Contains("video", output);
            Assert.Contains("audio", output);
            var duration = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => double.TryParse(l, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : (double?)null)
                .Last(d => d != null)!.Value;
            Assert.InRange(duration, 6, 8.5); // 19초 영상 중 7초만
        }
    }

    [Fact]
    public async Task Unavailable_video_fails_with_explanation()
    {
        using var dir = new TestData.TempDir();
        var tools = await FindToolsAsync(dir.Path);
        if (tools == null) return;

        var (manager, done) = CreateManager(tools, dir.Path);
        using (manager)
        {
            manager.Enqueue(new DownloadRequest
            {
                Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa",
                VideoId = "aaaaaaaaaaa",
                Title = "없는 영상",
                TargetFolder = Path.Combine(dir.Path, "dl"),
                Options = new DownloadOptions(),
            });

            var finished = await done.Task.WaitAsync(TimeSpan.FromMinutes(3));
            await manager.ShutdownAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(DownloadStatus.Failed, finished.Status);
            Assert.Equal(ErrorHint.Unavailable, finished.ErrorHint);
            Assert.False(string.IsNullOrWhiteSpace(finished.ErrorMessage));
            Assert.Contains("(종료 코드", finished.ErrorDetail);
            Assert.True(finished.CanRetry);
        }
    }

    /// <summary>설정 창 '자가 진단 실행' 버튼이 부르는 진단 전체: 폴더 쓰기·구성 요소 실행·네트워크·실제 정보 조회.</summary>
    [Fact]
    public async Task Self_test_reports_every_check_ok()
    {
        using var dir = new TestData.TempDir();
        var tools = await FindToolsAsync(dir.Path);
        if (tools == null) return;
        if (!tools.Deno.IsInstalled && tools.NodePath == null) return; // JS 실행기가 없으면 진단이 문제를 보고하는 게 맞다

        AppPaths.Initialize(Path.Combine(dir.Path, "data")); // '데이터 폴더 쓰기' 검사는 테스트 전용 폴더에서
        var settings = new AppSettings { DownloadFolder = Path.Combine(dir.Path, "dl") };
        settings.Normalize();
        var steps = new List<string>();
        var results = await SelfTest.RunAsync(tools, settings, new ListProgress(steps), CancellationToken.None)
            .WaitAsync(TimeSpan.FromMinutes(4));

        Assert.All(results, r => Assert.True(r.Ok, $"{r.Name}: {r.Detail}"));
        Assert.All(results, r => Assert.Equal("✔", r.Mark));
        Assert.Equal(new[] { "데이터 폴더 쓰기", "저장 폴더 쓰기" }, results.Take(2).Select(r => r.Name));
        Assert.Contains(results, r => r.Name == "YouTube 연결");
        Assert.Contains(results, r => r.Name == "GitHub 연결(업데이트용)");
        Assert.Matches(@"^형식 \d+개 · ", Assert.Single(results, r => r.Name == "YouTube 정보 조회").Detail);
        Assert.Equal(new[] { "폴더 확인 중…", "구성 요소 실행 확인 중…", "네트워크 확인 중…", "YouTube 정보 조회 시험 중…" }, steps);
    }

    private sealed class ListProgress(List<string> list) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (list) list.Add(value);
        }
    }

    private static (DownloadManager Manager, TaskCompletionSource<DownloadItem> Done) CreateManager(ToolManager tools, string root)
    {
        var settings = new AppSettings { DownloadFolder = root, MaxConcurrentDownloads = 1, LowPriorityDownloads = false };
        settings.Normalize();
        var manager = new DownloadManager(tools, () => settings, null, Path.Combine(root, "downloads.json"));
        var done = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.ItemCompleted += i => done.TrySetResult(i);
        manager.ItemFailed += i => done.TrySetResult(i);
        return (manager, done);
    }

    /// <summary>앱이 설치해 둔 포터블 데이터 폴더의 구성 요소(캐시·임시 폴더는 테스트 전용).</summary>
    private static async Task<ToolManager?> FindToolsAsync(string scratch)
    {
        if (Environment.GetEnvironmentVariable("YTD_SKIP_NETWORK_TESTS") == "1") return null;
        var dataDir = FindPortableDataDir();
        if (dataDir == null)
        {
            Trace.WriteLine("포터블 데이터 폴더가 없어 실제 다운로드 테스트를 건너뜁니다.");
            return null;
        }
        var tools = new ToolManager(Path.Combine(dataDir, "tools"), Path.Combine(scratch, "bundled"),
            Path.Combine(scratch, "temp"), Path.Combine(scratch, "cache"));
        await tools.RefreshAsync();
        if (!tools.IsReady)
        {
            Trace.WriteLine("구성 요소가 설치되어 있지 않아 실제 다운로드 테스트를 건너뜁니다.");
            return null;
        }
        return tools;
    }

    private static string? FindPortableDataDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "YTDownloader.sln"))) dir = dir.Parent;
        if (dir == null) return null;
        var data = Path.Combine(dir.FullName, "src", "YTDownloader", "bin", "Debug", "net10.0-windows", "data");
        return Directory.Exists(Path.Combine(data, "tools")) ? data : null;
    }
}
