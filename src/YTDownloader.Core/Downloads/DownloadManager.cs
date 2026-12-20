using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace YTDownloader.Core;

/// <summary>다운로드 요청(대화상자 → 관리자).</summary>
public sealed class DownloadRequest
{
    public required string Url { get; init; }
    public string? VideoId { get; init; }
    public required string Title { get; init; }
    public string? Channel { get; init; }
    public double? Duration { get; init; }
    public string? ThumbnailUrl { get; init; }
    public string? PlaylistTitle { get; init; }
    public required DownloadOptions Options { get; init; }
    public IReadOnlyList<PlannedPart>? Parts { get; init; }
    public long? EstimatedSize { get; init; }
    public required string TargetFolder { get; init; }
    public string? InfoJsonPath { get; init; }
    public DateTime? InfoFetchedUtc { get; init; }
}

/// <summary>
/// 다운로드 대기열 관리.
/// - 동시 다운로드 수 제한, 오래된 대기 항목부터 시작
/// - 항목별 임시 폴더(대상 폴더\.ytdl-staging\…)에서 받은 뒤 최종 이름으로 이동 → 받다 만 파일이 목록에 섞이지 않음
/// - 취소: 임시 파일 삭제 / 앱 종료·실패: 임시 파일 유지(다시 시도하면 이어받기)
/// - 화면 객체(Items, DownloadItem)는 UI 스레드에서만 변경(작업 스레드는 UI 컨텍스트로 Post)
/// </summary>
public sealed partial class DownloadManager : IDisposable
{
    public const string StagingFolderName = ".ytdl-staging";
    private static readonly TimeSpan StallLimitDownloading = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StallLimitProcessing = TimeSpan.FromMinutes(45);

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "m4a", "mp3", "webm", "mkv", "mov", "opus", "ogg", "oga", "flac", "wav", "aac", "m4v", "3gp", "ts", "flv", "avi", "wmv", "mpg", "mpeg", "alac",
    };

    private readonly ToolManager _tools;
    private readonly Func<AppSettings> _settings;
    private readonly SynchronizationContext? _ui;
    private readonly string _historyPath;
    private readonly object _inlineLock = new();
    private readonly Dictionary<DownloadItem, RunState> _running = new();
    private readonly object _writeLock = new();
    private Timer? _saveTimer;
    private bool _saveDirty;
    private long _saveSeq;
    private long _writtenSeq;
    private bool _shuttingDown;
    private bool _disposed;

    public DownloadManager(ToolManager tools, Func<AppSettings> settings, SynchronizationContext? uiContext, string historyPath)
    {
        _tools = tools;
        _settings = settings;
        _ui = uiContext;
        _historyPath = historyPath;
    }

    public ObservableCollection<DownloadItem> Items { get; } = new();

    /// <summary>WebView2 쿠키를 파일로 내보내는 함수(UI 쪽에서 설정).</summary>
    public Func<CancellationToken, Task<string?>>? CookieExporter { get; set; }

    public event Action<DownloadItem>? ItemCompleted;
    public event Action<DownloadItem>? ItemFailed;
    /// <summary>진행 중/대기 개수가 바뀜(UI 스레드).</summary>
    public event Action? QueueChanged;

    public int ActiveCount => _running.Count;
    public int QueuedCount => Items.Count(i => i.Status == DownloadStatus.Queued);
    public bool IsBusy => _running.Count > 0 || Items.Any(i => i.Status == DownloadStatus.Queued);

    private enum CancelReason { None = 0, User = 1, Shutdown = 2, Stalled = 3 }

    private sealed class RunState
    {
        public readonly CancellationTokenSource Cts = new();
        private int _reason;
        public Task? Task;
        public CancelReason Reason => (CancelReason)Volatile.Read(ref _reason);
        public void Cancel(CancelReason reason)
        {
            Interlocked.CompareExchange(ref _reason, (int)reason, 0);
            try { Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>작업 스레드가 시작 시 복사해 가는 불변 정보.</summary>
    private sealed record Job(
        string RecordId, string Url, string? VideoId, string Title, DownloadOptions Options,
        IReadOnlyList<PlannedPart>? Parts, string TargetFolder, string? StagingDir,
        string? InfoJsonPath, DateTime? InfoFetchedUtc, long? EstimatedSize);

    private sealed record Outcome(
        DownloadStatus Status, string? FilePath = null, long? FileSize = null, ErrorInfo? Error = null,
        string? Warning = null, string? StagingDir = null, bool ClearInfoJson = false);

    private sealed record AttemptResult(bool Success, string? FilePath, ErrorInfo? Error, string? Warning);

    // ───────────── 공개 동작(UI 스레드) ─────────────

    /// <summary>
    /// 저장된 기록 불러오기. 지난번에 끝나지 않은 작업은 '중단됨'으로 표시(자동 재시작 안 함 → 충돌 반복 방지).
    /// 반환값은 이어받을 수 있는 '중단됨' 항목 수: 비정상 종료로 멈춘 것뿐 아니라
    /// 종료 확인 창에서 '종료'를 골라 멈춘 것도 포함한다(그때 "다음에 이어받을 수 있다"고 안내했으므로).
    /// </summary>
    public int LoadHistory()
    {
        int unclean = 0;
        var records = HistoryStore.Load(_historyPath);
        foreach (var r in records.OrderByDescending(r => r.CreatedUtc))
        {
            if (r.Status is DownloadStatus.Running or DownloadStatus.Processing or DownloadStatus.Queued)
            {
                r.Status = DownloadStatus.Interrupted;
                unclean++;
            }
            Items.Add(new DownloadItem(r));
        }
        int interrupted = records.Count(r => r.Status == DownloadStatus.Interrupted);
        Log.Info($"다운로드 기록 {records.Count}개 불러옴(중단된 항목 {interrupted}개"
                 + (unclean > 0 ? $", 그중 비정상 종료로 멈춘 항목 {unclean}개)" : ")"));
        if (unclean > 0) RequestSave();
        return interrupted;
    }

    public DownloadItem? FindPending(string? videoId, MediaKind kind, DownloadOptions? clip = null)
    {
        if (string.IsNullOrEmpty(videoId)) return null;
        return Items.FirstOrDefault(i => i.Record.VideoId == videoId && i.Kind == kind
                                         && (clip == null || i.Record.Options.SameClip(clip))
                                         && i.Status is DownloadStatus.Queued or DownloadStatus.Running or DownloadStatus.Processing);
    }

    public DownloadItem Enqueue(DownloadRequest req)
    {
        ThrowIfDisposed();
        var record = new DownloadRecord
        {
            Url = req.Url,
            VideoId = req.VideoId,
            Title = string.IsNullOrWhiteSpace(req.Title) ? req.Url : req.Title.Trim(),
            Channel = req.Channel,
            Duration = req.Duration,
            ThumbnailUrl = req.ThumbnailUrl,
            PlaylistTitle = req.PlaylistTitle,
            Options = req.Options.Clone(),
            Parts = req.Parts?.ToList(),
            EstimatedSize = req.EstimatedSize,
            TargetFolder = req.TargetFolder,
            InfoJsonPath = req.InfoJsonPath,
            InfoFetchedUtc = req.InfoFetchedUtc,
            Status = DownloadStatus.Queued,
        };
        var item = new DownloadItem(record);
        Items.Insert(0, item);
        Log.Info($"다운로드 추가: [{record.VideoId}] \"{record.Title}\" {record.Options.Kind} {record.Options.QualityLabel} / -f {record.Options.FormatSpec} → {record.TargetFolder}");
        RequestSave();
        Pump();
        QueueChanged?.Invoke();
        return item;
    }

    public void Cancel(DownloadItem item)
    {
        if (_running.TryGetValue(item, out var rs))
        {
            Log.Info($"다운로드 취소 요청: \"{item.Title}\"");
            rs.Cancel(CancelReason.User);
        }
        else if (item.Status == DownloadStatus.Queued)
        {
            item.Record.Status = DownloadStatus.Cancelled;
            item.Record.CompletedUtc = DateTime.UtcNow;
            item.RefreshState();
            RequestSave();
            QueueChanged?.Invoke();
        }
    }

    public void CancelAll()
    {
        foreach (var item in Items.Where(i => i.CanCancel).ToList()) Cancel(item);
    }

    public void Retry(DownloadItem item)
    {
        if (!item.CanRetry || _running.ContainsKey(item)) return;
        var r = item.Record;
        r.Status = DownloadStatus.Queued;
        r.ErrorMessage = null;
        r.ErrorDetail = null;
        r.ErrorHint = ErrorHint.None;
        r.Warning = null;
        r.CompletedUtc = null;
        item.ResetLiveState();
        item.RefreshState();
        Log.Info($"다시 시도: \"{r.Title}\"");
        RequestSave();
        Pump();
        QueueChanged?.Invoke();
    }

    public void RetryAllFailed()
    {
        foreach (var item in Items.Where(i => i.Status is DownloadStatus.Failed or DownloadStatus.Interrupted).Reverse().ToList())
            Retry(item);
    }

    /// <summary>'중단됨' 항목만 이어받기(시작 안내의 '모두 이어받기'). 실패한 항목은 그대로 둔다.</summary>
    public void ResumeInterrupted()
    {
        foreach (var item in Items.Where(i => i.Status == DownloadStatus.Interrupted).Reverse().ToList())
            Retry(item);
    }

    /// <summary>목록에서 제거(파일은 그대로). 실패/중단 항목의 임시 파일은 삭제.</summary>
    public void Remove(DownloadItem item)
    {
        if (_running.ContainsKey(item) || item.Status == DownloadStatus.Queued) return;
        Items.Remove(item);
        if (item.Status != DownloadStatus.Completed) DeleteStaging(item.Record.StagingDir);
        RequestSave();
        QueueChanged?.Invoke();
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(i => i.Status is DownloadStatus.Completed or DownloadStatus.Cancelled).ToList())
            Items.Remove(item);
        RequestSave();
        QueueChanged?.Invoke();
    }

    /// <summary>설정 변경(동시 다운로드 수 등) 후 대기열 다시 확인.</summary>
    public void Pump()
    {
        if (_shuttingDown || _disposed) return;
        int max = Math.Clamp(_settings().MaxConcurrentDownloads, 1, 4);
        while (_running.Count < max)
        {
            DownloadItem? next = null;
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                if (Items[i].Status == DownloadStatus.Queued && !_running.ContainsKey(Items[i]))
                {
                    next = Items[i];
                    break;
                }
            }
            if (next == null) break;
            Start(next);
        }
    }

    /// <summary>앱 종료: 진행 중 작업을 중단(임시 파일 유지 → 다음에 이어받기)하고 기록을 즉시 저장.</summary>
    public async Task ShutdownAsync(TimeSpan timeout)
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        var tasks = new List<Task>();
        foreach (var (item, rs) in _running.ToList())
        {
            Log.Info($"종료로 중단: \"{item.Title}\"");
            rs.Cancel(CancelReason.Shutdown);
            if (rs.Task != null) tasks.Add(rs.Task);
        }
        if (tasks.Count > 0)
        {
            try { await Task.WhenAll(tasks).WaitAsync(timeout).ConfigureAwait(true); }
            catch (Exception ex) { Log.Warn("종료 대기 중 오류/시간 초과", ex); }
        }
        foreach (var item in Items)
        {
            if (item.Record.IsActive) item.Record.Status = DownloadStatus.Interrupted;
        }
        SaveNow(synchronous: true);
    }

    /// <summary>Windows 종료 등 기다릴 수 없을 때: 즉시 중단 표시 후 동기 저장(프로세스는 작업 개체가 정리).</summary>
    public void EmergencyShutdown()
    {
        _shuttingDown = true;
        foreach (var rs in _running.Values) rs.Cancel(CancelReason.Shutdown);
        foreach (var item in Items)
        {
            if (item.Record.IsActive) item.Record.Status = DownloadStatus.Interrupted;
        }
        SaveNow(synchronous: true);
    }

    // ───────────── 실행 ─────────────

    private void Start(DownloadItem item)
    {
        var r = item.Record;
        var rs = new RunState();
        _running[item] = rs;
        r.Status = DownloadStatus.Running;
        r.Attempts++;
        r.StartedUtc = DateTime.UtcNow;
        item.ResetLiveState();
        item.RefreshState();

        var job = new Job(r.Id, r.Url, r.VideoId, r.Title, r.Options.Clone(), r.Parts?.ToList(), r.TargetFolder,
            r.StagingDir, r.InfoJsonPath, r.InfoFetchedUtc, r.EstimatedSize);
        var settings = _settings().Clone();
        rs.Task = Task.Run(() => RunGuardedAsync(item, job, settings, rs));
        RequestSave();
    }

    private async Task RunGuardedAsync(DownloadItem item, Job job, AppSettings settings, RunState rs)
    {
        Outcome outcome;
        string? staging = job.StagingDir;
        try
        {
            outcome = await RunAsync(item, job, settings, rs, s => staging = s).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (rs.Cts.IsCancellationRequested)
        {
            outcome = CancelledOutcome(job, rs.Reason, staging);
        }
        catch (Exception ex)
        {
            var info = YtDlpErrors.FromException(ex);
            if (ex is YtDlpException) Log.Warn($"다운로드 실패: \"{job.Title}\" — {info.Message}");
            else Log.Error($"다운로드 중 예외: \"{job.Title}\"", ex);
            outcome = new Outcome(DownloadStatus.Failed, Error: info, StagingDir: staging);
        }
        Post(() => Finish(item, rs, outcome));
    }

    private Outcome CancelledOutcome(Job job, CancelReason reason, string? staging)
    {
        switch (reason)
        {
            case CancelReason.Shutdown:
                return new Outcome(DownloadStatus.Interrupted, StagingDir: staging);
            case CancelReason.Stalled:
                Log.Warn($"응답 없음으로 중단: \"{job.Title}\"");
                return new Outcome(DownloadStatus.Failed, StagingDir: staging, Error: new ErrorInfo(
                    L.T("오랫동안 진행이 없어 중단했습니다. 네트워크를 확인한 뒤 다시 시도하면 받던 곳부터 이어받습니다."), ErrorHint.Retry));
            default:
                DeleteStaging(staging);
                return new Outcome(DownloadStatus.Cancelled, StagingDir: null);
        }
    }

    private void Finish(DownloadItem item, RunState rs, Outcome o)
    {
        _running.Remove(item);
        rs.Cts.Dispose();
        var r = item.Record;
        r.Status = o.Status;
        r.StagingDir = o.StagingDir;
        if (o.ClearInfoJson) r.InfoJsonPath = null;
        switch (o.Status)
        {
            case DownloadStatus.Completed:
                r.FilePath = o.FilePath;
                r.FileSize = o.FileSize;
                r.CompletedUtc = DateTime.UtcNow;
                r.Warning = o.Warning;
                r.ErrorMessage = null;
                r.ErrorDetail = null;
                r.ErrorHint = ErrorHint.None;
                Log.Info($"다운로드 완료: \"{r.Title}\" → {r.FilePath} ({Fmt.Bytes(r.FileSize)}, {(DateTime.UtcNow - (r.StartedUtc ?? DateTime.UtcNow)).TotalSeconds:0.0}초)");
                break;
            case DownloadStatus.Failed:
                r.ErrorMessage = o.Error?.Message ?? L.T("알 수 없는 오류");
                r.ErrorHint = o.Error?.Hint ?? ErrorHint.Retry;
                r.ErrorDetail = o.Error?.Detail;
                break;
            case DownloadStatus.Cancelled:
                r.CompletedUtc = DateTime.UtcNow;
                break;
        }
        item.RefreshState();
        RequestSave();
        try
        {
            if (o.Status == DownloadStatus.Completed) ItemCompleted?.Invoke(item);
            else if (o.Status == DownloadStatus.Failed) ItemFailed?.Invoke(item);
        }
        catch (Exception ex)
        {
            Log.Error("다운로드 완료 알림 처리 오류", ex);
        }
        if (!_shuttingDown) Pump();
        QueueChanged?.Invoke();
    }

    private async Task<Outcome> RunAsync(DownloadItem item, Job job, AppSettings settings, RunState rs, Action<string> setStaging)
    {
        var ct = rs.Cts.Token;
        using var lease = await _tools.AcquireLeaseAsync(ct).ConfigureAwait(false);
        var ctx = _tools.CreateContext(settings);
        if (_tools.FfmpegDir == null)
            return new Outcome(DownloadStatus.Failed, StagingDir: job.StagingDir,
                Error: new ErrorInfo(L.T("FFmpeg가 설치되어 있지 않습니다. 구성 요소를 설치하세요."), ErrorHint.InstallTools));

        try
        {
            Directory.CreateDirectory(job.TargetFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Log.Warn($"저장 폴더 생성 실패: {job.TargetFolder}", ex);
            return new Outcome(DownloadStatus.Failed, StagingDir: job.StagingDir, Error: new ErrorInfo(
                L.F("저장 폴더를 만들 수 없습니다: {0}\n설정에서 다른 폴더를 선택하세요.", job.TargetFolder), ErrorHint.PathProblem, ex.Message));
        }

        var staging = job.StagingDir is { } existing && Directory.Exists(existing) ? existing : NewStagingDir(job);
        CreateStaging(staging);
        setStaging(staging);
        Post(() =>
        {
            if (_running.ContainsKey(item)) item.Record.StagingDir = staging;
        });

        CheckDiskSpace(job.TargetFolder, job.EstimatedSize);

        string? cookieFile = null;
        try
        {
            if (settings.Cookies == CookieSource.WebView && CookieExporter != null)
            {
                try { ctx.CookieFile = cookieFile = await CookieExporter(ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("쿠키 내보내기 실패(쿠키 없이 진행)", ex); }
            }

            bool useInfo = job.InfoJsonPath != null && job.InfoFetchedUtc is { } fetched
                           && DateTime.UtcNow - fetched < VideoInfoService.InfoJsonMaxAge && File.Exists(job.InfoJsonPath);
            bool clearInfo = false;
            var attempt = await RunYtDlpAsync(item, job, ctx, settings, staging, useInfo ? job.InfoJsonPath : null, rs).ConfigureAwait(false);
            if (!attempt.Success && useInfo && attempt.Error!.Hint is ErrorHint.UpdateYtDlp or ErrorHint.Retry or ErrorHint.ChangeFormat or ErrorHint.Network)
            {
                // 저장된 스트림 주소가 만료·변경되었을 수 있음 → 새로 추출해 한 번 더
                Log.Info($"저장된 정보로 실패 → 새로 추출해 다시 시도: \"{job.Title}\"");
                clearInfo = true;
                attempt = await RunYtDlpAsync(item, job, ctx, settings, staging, null, rs).ConfigureAwait(false);
            }

            if (!attempt.Success)
                return new Outcome(DownloadStatus.Failed, Error: attempt.Error, StagingDir: staging, ClearInfoJson: clearInfo);

            var final = await MoveToTargetAsync(attempt.FilePath!, job, ct).ConfigureAwait(false);
            long size = 0;
            try { size = new FileInfo(final).Length; } catch { }
            DeleteStaging(staging);
            return new Outcome(DownloadStatus.Completed, final, size, Warning: attempt.Warning, StagingDir: null, ClearInfoJson: true);
        }
        finally
        {
            CookieHelper.TryDelete(cookieFile);
        }
    }

    private async Task<AttemptResult> RunYtDlpAsync(DownloadItem item, Job job, YtDlpContext ctx, AppSettings settings,
        string staging, string? infoJson, RunState rs)
    {
        var ct = rs.Cts.Token;
        // 구간 받기는 ffmpeg가 영상·소리를 한 번에 받고 진행률을 알려주지 않음 → 받는 중 파일 크기로 계산
        bool clip = job.Options.IsClip;
        var tracker = new ProgressTracker(clip ? new[] { new PlannedPart(ClipPartId, job.EstimatedSize) } : job.Parts);
        Post(() =>
        {
            if (!_running.ContainsKey(item)) return;
            item.ResetLiveState();
            item.ApplyProgress(tracker.Snapshot());
        });

        string? finalPath = null;
        var errors = new List<string>();
        var warnings = new List<string>();
        long lastUi = 0;
        bool clipFinished = false;
        bool verbose = settings.VerboseLogging;

        void Handle(string line, bool isErr)
        {
            var ev = YtDlpOutput.Parse(line);
            bool force;
            switch (ev)
            {
                case ProgressEvent p:
                    if (clip)
                    {
                        Volatile.Write(ref clipFinished, p.Status == "finished" || Volatile.Read(ref clipFinished));
                        p = p with { FormatId = ClipPartId };
                    }
                    force = tracker.OnProgress(p);
                    break;
                case PostProcessEvent pp:
                    force = tracker.OnPostProcess(pp);
                    if (verbose) Log.Debug($"[yt-dlp] 후처리 {pp.Processor} {pp.Status}");
                    break;
                case FinalFileEvent f:
                    finalPath = f.Path;
                    tracker.Touch();
                    return;
                default:
                    tracker.Touch();
                    if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                    {
                        lock (errors) errors.Add(line);
                        Log.Warn("[yt-dlp] " + line);
                    }
                    else if (line.StartsWith("WARNING:", StringComparison.Ordinal))
                    {
                        lock (warnings) if (warnings.Count < 50) warnings.Add(line);
                        Log.Info("[yt-dlp] " + line);
                    }
                    else if (verbose && line.Length > 0)
                    {
                        Log.Debug((isErr ? "[yt-dlp:err] " : "[yt-dlp] ") + line);
                    }
                    return;
            }

            long now = Environment.TickCount64;
            if (force || now - Interlocked.Read(ref lastUi) >= 250)
            {
                Interlocked.Exchange(ref lastUi, now);
                var snap = tracker.Snapshot();
                Post(() => ApplySnapshot(item, snap));
            }
        }

        using var watchdog = new Timer(_ =>
        {
            var idle = DateTime.UtcNow - tracker.LastActivityUtc;
            var limit = tracker.Phase == DownloadPhase.Processing ? StallLimitProcessing : StallLimitDownloading;
            if (idle > limit)
            {
                Log.Warn($"{idle.TotalMinutes:0}분 동안 출력이 없어 중단합니다: \"{job.Title}\"");
                rs.Cancel(CancelReason.Stalled);
            }
        }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));

        long clipLast = 0;
        long clipLastTicks = Environment.TickCount64;
        double? clipSpeed = null;
        using var clipPoll = !clip ? null : new Timer(_ =>
        {
            if (Volatile.Read(ref clipFinished) || tracker.Phase == DownloadPhase.Processing) return;
            long size = PartialFilesSize(staging);
            long now = Environment.TickCount64;
            if (size <= clipLast) return;
            double sec = (now - clipLastTicks) / 1000.0;
            if (sec > 0 && clipLast > 0)
            {
                double inst = (size - clipLast) / sec;
                clipSpeed = clipSpeed is { } prev ? prev * 0.6 + inst * 0.4 : inst;
            }
            clipLast = size;
            clipLastTicks = now;
            tracker.OnProgress(new ProgressEvent("downloading", size, job.EstimatedSize, clipSpeed, null, ClipPartId, null, null));
            var snap = tracker.Snapshot();
            Post(() => ApplySnapshot(item, snap));
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        var args = YtDlpArgs.Download(ctx, job.Options, staging, infoJson, job.Url, settings.RateLimitKBps);
        Log.Info($"yt-dlp 시작: \"{job.Title}\" ({(infoJson != null ? "저장된 정보 사용" : "새로 추출")})");
        var result = await ProcessRunner.RunAsync(new ProcessRunOptions
        {
            FileName = ctx.YtDlpPath,
            Arguments = args,
            LowPriority = settings.LowPriorityDownloads,
            OnStdOutLine = l => Handle(l, false),
            OnStdErrLine = l => Handle(l, true),
            DisplayName = L.T("yt-dlp 다운로드"),
            StdErrTailLines = 300,
        }, ct).ConfigureAwait(false);

        var file = ResolveOutputFile(finalPath, staging, job.Options.Kind);
        if (file != null)
        {
            string? warning = null;
            List<string> errs;
            lock (errors) errs = errors.ToList();
            if (result.ExitCode != 0 || errs.Count > 0)
            {
                warning = SummarizeNonFatal(errs);
                Log.Warn($"파일은 저장되었지만 일부 오류가 있었습니다(종료 코드 {result.ExitCode}): {warning}");
            }
            return new AttemptResult(true, file, null, warning);
        }

        var err = YtDlpErrors.Classify(result.StdErr, result.ExitCode);
        Log.Warn($"yt-dlp 실패(종료 코드 {result.ExitCode}): \"{job.Title}\" — {err.Message}\n{err.Detail}");
        return new AttemptResult(false, null, err, null);
    }

    private void ApplySnapshot(DownloadItem item, ProgressSnapshot snap)
    {
        if (!_running.ContainsKey(item)) return;
        if (snap.Phase == DownloadPhase.Processing && item.Record.Status != DownloadStatus.Processing)
        {
            item.Record.Status = DownloadStatus.Processing;
            item.RefreshState();
        }
        item.ApplyProgress(snap);
    }

    // ───────────── 파일 처리 ─────────────

    private const string ClipPartId = "clip";

    /// <summary>임시 폴더에서 받는 중인 파일(*.part) 크기 합.</summary>
    private static long PartialFilesSize(string staging)
    {
        try
        {
            long sum = 0;
            foreach (var f in new DirectoryInfo(staging).EnumerateFiles("*.part"))
            {
                // 열려 있는 파일은 폴더 목록의 크기가 갱신되지 않으므로(NTFS) 파일 정보를 다시 읽는다
                try { f.Refresh(); sum += f.Length; } catch (IOException) { }
            }
            return sum;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string NewStagingDir(Job job)
    {
        var id = SafeIdRegex().Replace(job.VideoId ?? "", "");
        if (id.Length == 0) id = "item";
        if (id.Length > 24) id = id[..24];
        return Path.Combine(job.TargetFolder, StagingFolderName, $"{id}-{job.RecordId[..Math.Min(10, job.RecordId.Length)]}");
    }

    [GeneratedRegex("[^A-Za-z0-9_-]")]
    private static partial Regex SafeIdRegex();

    [GeneratedRegex(@"\.f[0-9A-Za-z_=\-]+$")]
    private static partial Regex IntermediateStemRegex();

    private static void CreateStaging(string staging)
    {
        Directory.CreateDirectory(staging);
        try
        {
            var root = Path.GetDirectoryName(staging)!;
            var attrs = File.GetAttributes(root);
            if ((attrs & FileAttributes.Hidden) == 0) File.SetAttributes(root, attrs | FileAttributes.Hidden);
        }
        catch
        {
            // 숨김 속성을 지원하지 않는 드라이브 등: 무시
        }
    }

    private static void CheckDiskSpace(string folder, long? estimated)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return;
            long free = drive.AvailableFreeSpace;
            // 합치기 동안 원본 부분 파일과 결과 파일이 함께 존재 → 약 2배
            long need = (estimated is > 0 ? estimated.Value * 2 : 0) + 50L * 1024 * 1024;
            if (free < need)
                throw new YtDlpException(new ErrorInfo(
                    L.F("저장 공간이 부족합니다. 약 {0}가 필요하지만 {1}만 남아 있습니다. 공간을 확보하거나 다른 저장 폴더를 선택하세요.", Fmt.Bytes(need), Fmt.Bytes(free)),
                    ErrorHint.DiskFull));
        }
        catch (YtDlpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Debug("남은 공간 확인 실패(무시): " + ex.Message);
        }
    }

    /// <summary>
    /// 결과 파일 결정: yt-dlp가 알려준 최종 경로 → 없으면 임시 폴더에서 완성된 미디어 파일 검색
    /// (받는 중 파일, 합치기 전 부분 파일, 썸네일·자막 등은 제외).
    /// </summary>
    internal static string? ResolveOutputFile(string? printedPath, string staging, MediaKind kind)
    {
        if (!string.IsNullOrWhiteSpace(printedPath))
        {
            try
            {
                var fi = new FileInfo(printedPath);
                if (fi.Exists && fi.Length > 0) return fi.FullName;
            }
            catch { }
        }

        try
        {
            if (!Directory.Exists(staging)) return null;
            var expected = kind switch { MediaKind.Mp3 => "mp3", MediaKind.M4a => "m4a", _ => "mp4" };
            var candidates = new DirectoryInfo(staging).EnumerateFiles()
                .Where(f => f.Length > 0 && IsFinalMediaName(f.Name))
                .Where(f => kind == MediaKind.Video || string.Equals(f.Extension.TrimStart('.'), expected, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => string.Equals(f.Extension.TrimStart('.'), expected, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Length)
                .ToList();
            return candidates.FirstOrDefault()?.FullName;
        }
        catch (Exception ex)
        {
            Log.Warn("임시 폴더 검색 실패", ex);
            return null;
        }
    }

    internal static bool IsFinalMediaName(string name)
    {
        var ext = Path.GetExtension(name).TrimStart('.');
        if (!MediaExtensions.Contains(ext)) return false;
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.EndsWith(".temp", StringComparison.OrdinalIgnoreCase) || stem.Contains(".temp.", StringComparison.OrdinalIgnoreCase)) return false;
        if (stem.Contains(".part", StringComparison.OrdinalIgnoreCase)) return false;
        if (IntermediateStemRegex().IsMatch(stem)) return false;
        return true;
    }

    private static string SummarizeNonFatal(IReadOnlyList<string> errors)
    {
        var all = string.Join("\n", errors).ToLowerInvariant();
        if (all.Contains("subtitle", StringComparison.Ordinal)) return L.T("자막을 받지 못했습니다.");
        if (all.Contains("thumbnail", StringComparison.Ordinal)) return L.T("썸네일을 넣지 못했습니다.");
        if (all.Contains("postprocessing", StringComparison.Ordinal)) return L.T("일부 후처리(정보 기록 등)를 하지 못했습니다.");
        return L.T("일부 작업 중 오류가 있었지만 파일은 저장되었습니다.");
    }

    private static async Task<string> MoveToTargetAsync(string source, Job job, CancellationToken ct)
    {
        var ext = Path.GetExtension(source);
        var baseName = FileNameSanitizer.Sanitize(job.Title, 150, job.VideoId ?? "video");
        // 긴 경로(260자) 제한을 넘지 않게 이름 길이 조절
        int budget = 250 - job.TargetFolder.Length - ext.Length - 1 - 8;
        if (budget < baseName.Length)
            baseName = FileNameSanitizer.TruncateTextElements(baseName, Math.Max(16, budget)).TrimEnd(' ', '.');

        for (int attempt = 1; ; attempt++)
        {
            var dest = FileNameSanitizer.UniquePath(job.TargetFolder, baseName, ext);
            try
            {
                File.Move(source, dest);
                return dest;
            }
            catch (IOException) when (File.Exists(dest) && attempt < 20)
            {
                // 동시에 같은 이름이 생김 → 다음 번호로
            }
            catch (IOException ex) when (attempt < 10 && !YtDlpErrors.IsDiskFull(ex))
            {
                Log.Debug($"파일 이동 재시도 {attempt}: {ex.Message}");
                await Task.Delay(300 * attempt, ct).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException ex) when (attempt < 10)
            {
                Log.Debug($"파일 이동 재시도 {attempt}: {ex.Message}");
                await Task.Delay(300 * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    internal static void DeleteStaging(string? staging)
    {
        if (string.IsNullOrEmpty(staging)) return;
        // 방금 종료된 프로세스가 핸들을 늦게 놓을 수 있어 몇 번 재시도
        for (int i = 0; i < 5; i++)
        {
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300 * (i + 1));
            }
        }
        try
        {
            var root = Path.GetDirectoryName(staging);
            if (root != null && Path.GetFileName(root) == StagingFolderName && Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
                Directory.Delete(root);
        }
        catch { }
    }

    // ───────────── 저장 ─────────────

    private void RequestSave()
    {
        if (_disposed) return;
        _saveDirty = true;
        _saveTimer ??= new Timer(_ => Post(() => { if (_saveDirty) SaveNow(false); }), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(1500, Timeout.Infinite);
    }

    /// <summary>기록 저장. 화면 객체에서 사본을 만든 뒤(UI 스레드) 백그라운드에서 쓴다.</summary>
    public void SaveNow(bool synchronous)
    {
        _saveDirty = false;
        var snapshot = Items.Select(i => i.Record.Clone()).ToList();
        var seq = ++_saveSeq;
        var path = _historyPath;
        void Write()
        {
            lock (_writeLock)
            {
                if (seq <= _writtenSeq) return;
                HistoryStore.Save(path, snapshot);
                _writtenSeq = seq;
            }
        }
        if (synchronous) Write();
        else _ = Task.Run(Write);
    }

    // ───────────── 기타 ─────────────

    private void Post(Action action)
    {
        if (_ui == null)
        {
            lock (_inlineLock)
            {
                try { action(); }
                catch (Exception ex) { Log.Error("다운로드 상태 갱신 오류", ex); }
            }
            return;
        }
        _ui.Post(static state =>
        {
            var a = (Action)state!;
            try { a(); }
            catch (Exception ex) { Log.Error("다운로드 상태 갱신 오류", ex); }
        }, action);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DownloadManager));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _saveTimer?.Dispose();
        foreach (var rs in _running.Values) rs.Cancel(CancelReason.Shutdown);
    }
}
