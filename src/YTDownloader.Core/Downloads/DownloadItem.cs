using System.Globalization;
using System.Text;

namespace YTDownloader.Core;

/// <summary>
/// 다운로드 목록의 한 항목(화면 바인딩용). 모든 변경은 UI 스레드에서만 일어난다(DownloadManager가 보장).
/// </summary>
public sealed class DownloadItem : ObservableObject
{
    private double _progress;
    private bool _isIndeterminate;
    private string _statusText = "";
    private string _detailText = "";
    private DownloadPhase _phase;

    public DownloadItem(DownloadRecord record)
    {
        Record = record;
        RefreshState();
    }

    public DownloadRecord Record { get; }
    public string Id => Record.Id;
    public string Title => Record.Title;
    public string? Channel => Record.Channel;
    public string? ThumbnailUrl => Record.ThumbnailUrl;
    public string QualityLabel => Record.Options.QualityLabel;
    public MediaKind Kind => Record.Options.Kind;
    public string KindLabel => Record.Options.Kind switch
    {
        MediaKind.Mp3 => "MP3",
        MediaKind.M4a => "M4A",
        _ => L.T("동영상"),
    };
    /// <summary>목록에 보이는 형식 줄. 오디오 화질 이름이 이미 "MP3 · …"로 시작하면 종류를 두 번 쓰지 않는다.</summary>
    public string FormatLabel
    {
        get
        {
            var q = Record.Options.QualityLabel;
            var label = string.IsNullOrEmpty(q) ? KindLabel
                : q.StartsWith(KindLabel + " ", StringComparison.Ordinal) || q == KindLabel ? q : KindLabel + " · " + q;
            return ClipLabel is { } clip ? label + " · " + clip : label;
        }
    }

    /// <summary>일부 구간만 받는 항목이면 "1:00~3:00".</summary>
    public string? ClipLabel
    {
        get
        {
            var o = Record.Options;
            if (!o.IsClip) return null;
            var d = Record.Duration;
            var end = o.ClipEnd ?? (d is { } full ? Math.Round(full) : null);
            return TimeCode.Format(o.ClipStart ?? 0, d) + "~" + (end is { } e ? TimeCode.Format(e, d) : "");
        }
    }
    public string? PlaylistTitle => Record.PlaylistTitle;
    public DownloadStatus Status => Record.Status;
    public string? FilePath => Record.FilePath;
    public string? ErrorMessage => Record.ErrorMessage;
    public ErrorHint ErrorHint => Record.ErrorHint;
    public string? ErrorDetail => Record.ErrorDetail;
    public string? Warning => Record.Warning;
    public bool HasWarning => !string.IsNullOrEmpty(Record.Warning) && Record.Status == DownloadStatus.Completed;

    public bool IsActive => Record.Status is DownloadStatus.Running or DownloadStatus.Processing;
    public bool IsQueued => Record.Status == DownloadStatus.Queued;
    public bool IsCompleted => Record.Status == DownloadStatus.Completed;
    public bool IsFailed => Record.Status == DownloadStatus.Failed;
    public bool CanCancel => Record.Status is DownloadStatus.Queued or DownloadStatus.Running or DownloadStatus.Processing;
    public bool CanRetry => Record.Status is DownloadStatus.Failed or DownloadStatus.Cancelled or DownloadStatus.Interrupted;
    public bool CanRemove => !CanCancel;
    public bool ShowProgress => Record.Status is DownloadStatus.Running or DownloadStatus.Processing or DownloadStatus.Queued;

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => Set(ref _isIndeterminate, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string DetailText
    {
        get => _detailText;
        private set => Set(ref _detailText, value);
    }

    public string ToolTipText
    {
        get
        {
            var sb = new StringBuilder(Record.Title);
            if (!string.IsNullOrEmpty(Record.Channel)) sb.Append('\n').Append(Record.Channel);
            sb.Append('\n').Append(FormatLabel);
            if (!string.IsNullOrEmpty(Record.FilePath)) sb.Append('\n').Append(Record.FilePath);
            if (!string.IsNullOrEmpty(Record.ErrorMessage) && Record.Status == DownloadStatus.Failed) sb.Append("\n\n").Append(Record.ErrorMessage);
            if (HasWarning) sb.Append(L.T("\n\n주의: ")).Append(Record.Warning);
            return sb.ToString();
        }
    }

    /// <summary>상태가 바뀐 뒤 호출: 모든 바인딩 갱신.</summary>
    internal void RefreshState()
    {
        switch (Record.Status)
        {
            case DownloadStatus.Queued:
                StatusText = L.T("대기 중");
                DetailText = Record.EstimatedSize is > 0 ? L.T("예상 ") + Fmt.Bytes(Record.EstimatedSize) : "";
                Progress = 0;
                IsIndeterminate = false;
                break;
            case DownloadStatus.Running:
                if (_phase == DownloadPhase.Starting)
                {
                    StatusText = L.T("준비 중…");
                    DetailText = "";
                }
                IsIndeterminate = false;
                break;
            case DownloadStatus.Processing:
                IsIndeterminate = true;
                Progress = 100;
                break;
            case DownloadStatus.Completed:
                StatusText = L.T("완료");
                DetailText = BuildCompletedText();
                Progress = 100;
                IsIndeterminate = false;
                break;
            case DownloadStatus.Failed:
                StatusText = L.T("실패");
                DetailText = Record.ErrorMessage ?? "";
                IsIndeterminate = false;
                break;
            case DownloadStatus.Cancelled:
                StatusText = L.T("취소됨");
                DetailText = "";
                Progress = 0;
                IsIndeterminate = false;
                break;
            case DownloadStatus.Interrupted:
                StatusText = L.T("중단됨");
                DetailText = L.T("다시 시도하면 받던 곳부터 이어받습니다.");
                IsIndeterminate = false;
                break;
        }
        OnPropertyChanged(string.Empty);
    }

    internal void ResetLiveState()
    {
        _phase = DownloadPhase.Starting;
        Progress = 0;
        IsIndeterminate = false;
    }

    internal void ApplyProgress(ProgressSnapshot s)
    {
        _phase = s.Phase;
        switch (s.Phase)
        {
            case DownloadPhase.Starting:
                StatusText = L.T("준비 중…");
                DetailText = L.T("영상 정보를 확인하는 중");
                IsIndeterminate = false;
                Progress = 0;
                break;
            case DownloadPhase.Downloading:
                Progress = Math.Round(s.Fraction * 1000) / 10;
                StatusText = Fmt.Percent(Progress);
                DetailText = BuildDownloadingText(s);
                IsIndeterminate = false;
                break;
            case DownloadPhase.Processing:
                Progress = 100;
                IsIndeterminate = true;
                StatusText = ProgressTracker.ProcessorText(s.Processor, Record.Options.Kind);
                DetailText = s.Total is > 0 ? Fmt.Bytes(s.Total) : s.Downloaded is > 0 ? Fmt.Bytes(s.Downloaded) : "";
                break;
        }
    }

    private static string BuildDownloadingText(ProgressSnapshot s)
    {
        var sb = new StringBuilder();
        if (s.Downloaded is { } d)
        {
            sb.Append(Fmt.Bytes(d));
            if (s.Total is > 0) sb.Append(" / ").Append(Fmt.Bytes(s.Total));
        }
        var speed = Fmt.Speed(s.Speed);
        if (speed.Length > 0) sb.Append(sb.Length > 0 ? " · " : "").Append(speed);
        var eta = Fmt.Eta(s.Eta);
        if (eta.Length > 0) sb.Append(sb.Length > 0 ? " · " : "").Append(eta);
        return sb.ToString();
    }

    private string BuildCompletedText()
    {
        var sb = new StringBuilder();
        if (Record.FileSize is > 0) sb.Append(Fmt.Bytes(Record.FileSize));
        if (Record.CompletedUtc is { } c)
        {
            var local = c.ToLocalTime();
            var text = local.Date == DateTime.Today
                ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
                : Fmt.MonthDayTime(local);
            sb.Append(sb.Length > 0 ? " · " : "").Append(text);
        }
        if (HasWarning) sb.Append(sb.Length > 0 ? " · " : "").Append(L.T("일부 부가 기능 실패"));
        return sb.ToString();
    }

    public override string ToString() => $"{Record.Title} [{Record.Status}]";
}
