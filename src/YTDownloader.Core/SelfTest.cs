using System.Diagnostics;

namespace YTDownloader.Core;

public sealed record SelfTestResult(string Name, bool Ok, string Detail)
{
    public string Mark => Ok ? "✔" : "✖";
}

/// <summary>자가 진단: 폴더 권한, 구성 요소 실행, 네트워크, 실제 YouTube 정보 조회까지 확인.</summary>
public static class SelfTest
{
    /// <summary>진단용 영상(YouTube 최초 업로드 영상, 19초).</summary>
    public const string TestVideoUrl = "https://www.youtube.com/watch?v=jNQXAC9IVRw";

    public static async Task<IReadOnlyList<SelfTestResult>> RunAsync(ToolManager tools, AppSettings settings, IProgress<string>? progress, CancellationToken ct)
    {
        var results = new List<SelfTestResult>();
        Log.Info("자가 진단 시작");

        progress?.Report(L.T("폴더 확인 중…"));
        results.Add(new SelfTestResult(L.T("데이터 폴더 쓰기"), AppPaths.TryEnsureWritable(AppPaths.DataDir), AppPaths.DataDir));
        var dlOk = AppPaths.TryEnsureWritable(settings.DownloadFolder);
        results.Add(new SelfTestResult(L.T("저장 폴더 쓰기"), dlOk, settings.DownloadFolder + FreeSpaceText(settings.DownloadFolder)));

        progress?.Report(L.T("구성 요소 실행 확인 중…"));
        try
        {
            await tools.RefreshAsync(verify: true, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            results.Add(new SelfTestResult(L.T("구성 요소 확인"), false, ex.Message));
        }
        foreach (var kind in new[] { ToolKind.YtDlp, ToolKind.Ffmpeg, ToolKind.Deno })
        {
            var t = tools.Get(kind);
            if (kind == ToolKind.Deno && !t.IsInstalled && tools.NodePath != null)
            {
                results.Add(new SelfTestResult(L.T("JS 실행기"), true, $"Node {tools.NodeVersion} ({tools.NodePath})"));
                continue;
            }
            results.Add(new SelfTestResult(t.DisplayName, t.IsInstalled,
                t.IsInstalled ? $"{t.Version} · {t.OriginText} · {t.Path}" : L.T("설치되어 있지 않음")));
        }

        progress?.Report(L.T("네트워크 확인 중…"));
        results.Add(await CheckUrlAsync(L.T("YouTube 연결"), "https://www.youtube.com/generate_204", ct).ConfigureAwait(false));
        results.Add(await CheckUrlAsync(L.T("GitHub 연결(업데이트용)"), "https://github.com/", ct).ConfigureAwait(false));

        if (tools.YtDlp.IsInstalled)
        {
            progress?.Report(L.T("YouTube 정보 조회 시험 중…"));
            results.Add(await TestExtractionAsync(tools, settings, ct).ConfigureAwait(false));
        }

        foreach (var r in results) Log.Info($"자가 진단 {r.Mark} {r.Name}: {r.Detail}");
        return results;
    }

    private static string FreeSpaceText(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return "";
            var d = new DriveInfo(root);
            return d.IsReady ? L.F(" (남은 공간 {0})", Fmt.Bytes(d.AvailableFreeSpace)) : "";
        }
        catch
        {
            return "";
        }
    }

    private static async Task<SelfTestResult> CheckUrlAsync(string name, string url, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return new SelfTestResult(name, resp.IsSuccessStatusCode, $"HTTP {(int)resp.StatusCode} · {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new SelfTestResult(name, false, ex.Message);
        }
    }

    private static async Task<SelfTestResult> TestExtractionAsync(ToolManager tools, AppSettings settings, CancellationToken ct)
    {
        var name = L.T("YouTube 정보 조회");
        var sw = Stopwatch.StartNew();
        try
        {
            using var lease = await tools.AcquireLeaseAsync(ct).ConfigureAwait(false);
            var ctx = tools.CreateContext(settings);
            ctx.CookieFile = null;
            var r = await ProcessRunner.RunAsync(new ProcessRunOptions
            {
                FileName = ctx.YtDlpPath,
                Arguments = YtDlpArgs.Info(ctx, TestVideoUrl),
                CaptureStdOut = true,
                Timeout = TimeSpan.FromMinutes(2),
                DisplayName = L.T("yt-dlp 진단"),
            }, ct).ConfigureAwait(false);
            var json = VideoInfoService.ExtractJson(r.StdOut);
            if (r.ExitCode != 0 || json == null)
            {
                var err = YtDlpErrors.Classify(r.StdErr, r.ExitCode);
                return new SelfTestResult(name, false, err.Message + Environment.NewLine + err.Detail);
            }
            var info = VideoInfoParser.Parse(json, TestVideoUrl);
            int formats = info.Video?.Formats.Count ?? 0;
            var warnings = r.StdErr.Count(l => l.StartsWith("WARNING:", StringComparison.Ordinal));
            var ok = formats > 0;
            var detail = L.F("형식 {0}개 · {1:0.0}초", formats, sw.Elapsed.TotalSeconds) + (warnings > 0 ? L.F(" · 경고 {0}개", warnings) : "");
            if (warnings > 0) detail += Environment.NewLine + string.Join(Environment.NewLine, r.StdErr.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Take(5));
            return new SelfTestResult(name, ok, detail);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new SelfTestResult(name, false, YtDlpErrors.FromException(ex).Message);
        }
    }
}
