namespace YTDownloader.Core;

public enum DownloadPhase { Starting, Downloading, Processing }

public readonly record struct ProgressSnapshot(
    DownloadPhase Phase, double Fraction, long? Downloaded, long? Total, double? Speed, double? Eta, string? Processor);

/// <summary>
/// 영상+오디오처럼 여러 부분을 차례로 받는 다운로드의 전체 진행률 계산.
/// 부분별 크기(보고값 → 예상값 → 평균) 가중 평균을 쓰고, 화면 값은 뒤로 가지 않게 유지한다.
/// stdout/stderr 읽기 스레드에서 동시에 호출되므로 내부 잠금 사용.
/// </summary>
public sealed class ProgressTracker
{
    private sealed class Part
    {
        public required string Id;
        public long Downloaded;
        public long? Total;
        public bool Finished;
        public int? FragIndex;
        public int? FragCount;
    }

    private readonly object _lock = new();
    private readonly List<PlannedPart> _planned;
    private readonly List<Part> _parts = new();
    private DownloadPhase _phase = DownloadPhase.Starting;
    private string? _processor;
    private double? _speed;
    private double? _eta;
    private double _shown;
    private long _lastActivityTicks;

    public ProgressTracker(IReadOnlyList<PlannedPart>? planned)
    {
        _planned = planned?.ToList() ?? new List<PlannedPart>();
        Touch();
    }

    public DateTime LastActivityUtc => new(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc);

    public DownloadPhase Phase
    {
        get { lock (_lock) return _phase; }
    }

    public void Touch() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    /// <returns>단계가 바뀌었으면 true</returns>
    public bool OnProgress(ProgressEvent e)
    {
        lock (_lock)
        {
            Touch();
            var id = e.FormatId ?? "?";
            var part = _parts.Find(p => p.Id == id);
            if (part == null)
            {
                part = new Part { Id = id };
                _parts.Add(part);
            }
            if (e.Downloaded is { } d) part.Downloaded = d;
            if (e.Total is > 0) part.Total = e.Total;
            if (e.FragmentIndex != null) part.FragIndex = e.FragmentIndex;
            if (e.FragmentCount != null) part.FragCount = e.FragmentCount;

            if (e.Status == "finished")
            {
                part.Finished = true;
                if (part.Total is { } t) part.Downloaded = Math.Max(part.Downloaded, t);
                else if (part.Downloaded > 0) part.Total = part.Downloaded;
                _speed = null;
                _eta = null;
            }
            else
            {
                _speed = e.Speed;
                _eta = e.Eta;
            }

            if (_phase == DownloadPhase.Starting)
            {
                _phase = DownloadPhase.Downloading;
                return true;
            }
            return false;
        }
    }

    /// <returns>표시할 후처리 이름이 바뀌었으면 true</returns>
    public bool OnPostProcess(PostProcessEvent e)
    {
        lock (_lock)
        {
            Touch();
            var changed = _phase != DownloadPhase.Processing;
            _phase = DownloadPhase.Processing;
            _speed = null;
            _eta = null;
            if (e.Status is "started" or "processing" && _processor != e.Processor)
            {
                _processor = e.Processor;
                changed = true;
            }
            return changed;
        }
    }

    public ProgressSnapshot Snapshot()
    {
        lock (_lock)
        {
            if (_phase == DownloadPhase.Starting)
                return new ProgressSnapshot(DownloadPhase.Starting, 0, null, null, null, null, null);

            int expected = Math.Min(32, Math.Max(1, Math.Max(_planned.Count, _parts.Count)));
            Span<double> weights = stackalloc double[expected];
            Span<double> fractions = stackalloc double[expected];
            bool allKnown = true;
            double knownSum = 0;
            int knownCount = 0;
            long downloaded = 0;

            for (int i = 0; i < expected; i++)
            {
                long? size;
                double f;
                if (i < _parts.Count)
                {
                    var p = _parts[i];
                    size = p.Total ?? PlannedSize(i);
                    if (p.Finished) f = 1;
                    else if (size is > 0) f = Math.Clamp((double)p.Downloaded / size.Value, 0, 1);
                    else if (p.FragCount is > 0 && p.FragIndex is { } fi) f = Math.Clamp((double)fi / p.FragCount.Value, 0, 1);
                    else f = 0;
                    downloaded += p.Finished && p.Total is { } t ? t : p.Downloaded;
                }
                else
                {
                    size = PlannedSize(i);
                    f = 0;
                }

                if (size is > 0)
                {
                    weights[i] = size.Value;
                    knownSum += size.Value;
                    knownCount++;
                }
                else
                {
                    weights[i] = double.NaN;
                    allKnown = false;
                }
                fractions[i] = f;
            }

            double avg = knownCount > 0 ? knownSum / knownCount : 1;
            double sumW = 0, sumDone = 0;
            for (int i = 0; i < expected; i++)
            {
                var w = double.IsNaN(weights[i]) ? avg : weights[i];
                sumW += w;
                sumDone += w * fractions[i];
            }

            double fraction = sumW > 0 ? sumDone / sumW : 0;
            if (_phase == DownloadPhase.Processing) fraction = 1;
            else fraction = Math.Min(fraction, 0.999);
            _shown = Math.Max(_shown, fraction);

            long? total = allKnown ? (long)sumW : null;
            double? eta = _eta;
            if (_speed is > 0 && total is { } tb && tb >= downloaded)
                eta = (tb - downloaded) / _speed.Value;

            return new ProgressSnapshot(_phase, _shown, downloaded, total, _speed, eta, _processor);
        }
    }

    private long? PlannedSize(int index) => index < _planned.Count ? _planned[index].Size : null;

    /// <summary>yt-dlp 후처리기 이름 → 화면 문구.</summary>
    public static string ProcessorText(string? processor, MediaKind kind)
    {
        if (string.IsNullOrEmpty(processor)) return L.T("마무리하는 중…");
        if (processor == "Merger") return L.T("영상과 소리를 합치는 중…");
        if (processor == "ExtractAudio") return kind == MediaKind.Mp3 ? L.T("MP3로 변환하는 중…") : L.T("오디오를 추출하는 중…");
        if (processor == "EmbedThumbnail") return L.T("썸네일을 넣는 중…");
        if (processor == "Metadata") return L.T("제목·채널 정보를 기록하는 중…");
        if (processor == "EmbedSubtitle") return L.T("자막을 넣는 중…");
        if (processor.StartsWith("Fixup", StringComparison.Ordinal)) return L.T("파일을 보정하는 중…");
        if (processor.Contains("Subtitles", StringComparison.Ordinal)) return L.T("자막을 변환하는 중…");
        if (processor.Contains("Thumbnails", StringComparison.Ordinal)) return L.T("썸네일을 변환하는 중…");
        if (processor.StartsWith("Video", StringComparison.Ordinal)) return L.T("형식을 변환하는 중…");
        return L.T("마무리하는 중…");
    }
}
