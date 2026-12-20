using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace YTDownloader.Core;

/// <summary>
/// 영상/재생목록 정보 조회(yt-dlp -J).
/// 결과 JSON은 파일로 저장해 다운로드 때 --load-info-json으로 재사용 → 같은 정보를 두 번 추출하지 않아 빠르다.
/// </summary>
public sealed class VideoInfoService
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(20);
    /// <summary>저장된 정보 JSON을 다운로드에 재사용할 수 있는 최대 시간(YouTube 스트림 주소 만료 전).</summary>
    public static readonly TimeSpan InfoJsonMaxAge = TimeSpan.FromMinutes(90);
    private const int MaxCacheEntries = 30;

    private readonly ToolManager _tools;
    private readonly Func<AppSettings> _settings;
    private readonly string _infoDir;
    private readonly string _tempDir;
    private readonly object _lock = new();
    private readonly Dictionary<string, InfoResult> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<InfoResult>> _inflight = new(StringComparer.Ordinal);

    public VideoInfoService(ToolManager tools, Func<AppSettings> settings, string infoDir, string tempDir)
    {
        _tools = tools;
        _settings = settings;
        _infoDir = infoDir;
        _tempDir = tempDir;
    }

    /// <summary>WebView2 쿠키를 파일로 내보내는 함수(UI 쪽에서 설정). 반환값은 임시 파일 경로.</summary>
    public Func<CancellationToken, Task<string?>>? CookieExporter { get; set; }

    public static string NormalizeUrl(string url)
    {
        var u = url.Trim();
        if (YouTubeUrl.TryParse(u, out var link))
        {
            if (link.Kind == LinkKind.Video) return link.CanonicalVideoUrl!;
            if (link.Kind == LinkKind.Playlist) return link.CanonicalPlaylistUrl!;
        }
        return u;
    }

    public bool TryGetCached(string url, out InfoResult result)
    {
        var key = NormalizeUrl(url);
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var r) && DateTime.UtcNow - r.FetchedUtc < CacheDuration
                && (r.InfoJsonPath == null || File.Exists(r.InfoJsonPath)))
            {
                result = r;
                return true;
            }
        }
        result = null!;
        return false;
    }

    public void Invalidate(string url)
    {
        lock (_lock) _cache.Remove(NormalizeUrl(url));
    }

    /// <summary>
    /// 정보 조회. 같은 주소를 동시에 요청하면 한 번만 실행한다.
    /// 먼저 요청한 쪽이 취소해 공유 작업이 취소되면, 아직 기다리는 쪽은 새로 조회한다.
    /// </summary>
    public async Task<InfoResult> FetchAsync(string url, CancellationToken ct, bool bypassCache = false)
    {
        var key = NormalizeUrl(url);
        if (!bypassCache && TryGetCached(key, out var cached))
        {
            Log.Debug($"정보 캐시 사용: {key}");
            return cached;
        }

        for (int attempt = 0; ; attempt++)
        {
            Task<InfoResult> task;
            lock (_lock)
            {
                if (!_inflight.TryGetValue(key, out task!) || task.IsCompleted)
                {
                    task = FetchCoreAsync(key, ct);
                    _inflight[key] = task;
                    var registered = task;
                    _ = task.ContinueWith(_ =>
                    {
                        lock (_lock)
                        {
                            if (_inflight.TryGetValue(key, out var current) && current == registered) _inflight.Remove(key);
                        }
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            try
            {
                return await task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && attempt == 0)
            {
                // 다른 호출자가 취소한 공유 작업 → 내 요청으로 다시 실행
            }
        }
    }

    private async Task<InfoResult> FetchCoreAsync(string url, CancellationToken ct)
    {
        await Task.Yield();
        using var lease = await _tools.AcquireLeaseAsync(ct).ConfigureAwait(false);
        var settings = _settings();
        var ctx = _tools.CreateContext(settings);
        string? cookieFile = null;
        var sw = Stopwatch.StartNew();
        try
        {
            if (settings.Cookies == CookieSource.WebView && CookieExporter != null)
            {
                try { ctx.CookieFile = cookieFile = await CookieExporter(ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("쿠키 내보내기 실패(쿠키 없이 진행)", ex); }
            }

            var result = await ProcessRunner.RunAsync(new ProcessRunOptions
            {
                FileName = ctx.YtDlpPath,
                Arguments = YtDlpArgs.Info(ctx, url),
                CaptureStdOut = true,
                Timeout = TimeSpan.FromMinutes(3),
                DisplayName = L.T("yt-dlp 정보"),
                StdErrTailLines = 200,
            }, ct).ConfigureAwait(false);

            foreach (var w in result.StdErr.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).Take(10))
                Log.Info("[yt-dlp 정보] " + w);

            if (result.TimedOut)
                throw new YtDlpException(new ErrorInfo(L.T("정보를 가져오는 데 시간이 너무 오래 걸립니다. 인터넷 연결을 확인한 뒤 다시 시도하세요."),
                    ErrorHint.Network, string.Join(Environment.NewLine, result.StdErr.TakeLast(20))));

            var json = ExtractJson(result.StdOut);
            if (result.ExitCode != 0 || json == null)
            {
                var err = YtDlpErrors.Classify(result.StdErr, result.ExitCode);
                Log.Warn($"정보 조회 실패({result.ExitCode}): {url} — {err.Message}\n{err.Detail}");
                throw new YtDlpException(err);
            }

            InfoResult parsed;
            try
            {
                parsed = VideoInfoParser.Parse(json, url);
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                Log.Error("정보 JSON 해석 실패", ex);
                throw new YtDlpException(new ErrorInfo(L.T("yt-dlp가 알 수 없는 형식의 정보를 돌려주었습니다. yt-dlp를 업데이트하세요."), ErrorHint.UpdateYtDlp, ex.ToString()));
            }

            if (parsed.Video != null)
            {
                var path = SaveInfoJson(json, parsed.Video.Id);
                parsed = new InfoResult { SourceUrl = url, Video = parsed.Video, InfoJsonPath = path, FetchedUtc = DateTime.UtcNow };
                Log.Info($"정보 조회 완료: [{parsed.Video.Id}] 형식 {parsed.Video.Formats.Count}개, {sw.Elapsed.TotalSeconds:0.0}초");
            }
            else if (parsed.Playlist != null)
            {
                Log.Info($"재생목록 조회 완료: [{parsed.Playlist.Id}] 항목 {parsed.Playlist.Entries.Count}개, {sw.Elapsed.TotalSeconds:0.0}초");
            }

            lock (_lock)
            {
                _cache[url] = parsed;
                if (_cache.Count > MaxCacheEntries)
                {
                    foreach (var old in _cache.OrderBy(kv => kv.Value.FetchedUtc).Take(_cache.Count - MaxCacheEntries).Select(kv => kv.Key).ToList())
                        _cache.Remove(old);
                }
            }
            return parsed;
        }
        finally
        {
            CookieHelper.TryDelete(cookieFile);
        }
    }

    /// <summary>-J 출력은 JSON 한 줄. 혹시 다른 출력이 섞여도 JSON 줄만 고른다.</summary>
    internal static string? ExtractJson(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        var lines = stdout.Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            var l = lines[i].Trim();
            if (l.StartsWith('{') && l.EndsWith('}')) return l;
        }
        var t = stdout.Trim();
        return t.StartsWith('{') ? t : null;
    }

    private string? SaveInfoJson(string json, string id)
    {
        try
        {
            Directory.CreateDirectory(_infoDir);
            var safeId = FileNameSanitizer.Sanitize(id, 40, "video").Replace(' ', '_');
            var path = Path.Combine(_infoDir, $"{safeId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json");
            // 주의: BOM이 있으면 yt-dlp --load-info-json이 실패한다
            File.WriteAllText(path, json, new UTF8Encoding(false));
            return path;
        }
        catch (Exception ex)
        {
            Log.Warn("정보 JSON 저장 실패(다운로드 시 다시 추출)", ex);
            return null;
        }
    }
}
