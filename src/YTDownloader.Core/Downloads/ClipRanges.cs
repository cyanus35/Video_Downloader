namespace YTDownloader.Core;

/// <summary>받을 구간 하나(초). 값은 <see cref="ClipRanges"/>를 통해서만 바뀐다.</summary>
public sealed class ClipRange
{
    internal ClipRange(double start, double end, int color)
    {
        Start = start;
        End = end;
        Color = color;
    }

    public double Start { get; internal set; }
    public double End { get; internal set; }
    public double Length => End - Start;

    /// <summary>다른 구간과 구별하는 색 번호(0부터). 구간이 있는 동안 바뀌지 않는다.</summary>
    public int Color { get; }
}

/// <summary>
/// 한 영상에서 고른 구간들. 시간 순서로 늘어서고 서로 겹치지 않으며(맞닿는 것은 됨) 늘 하나 이상 있다.
/// 처음에는 영상 전체가 한 구간이고, 마지막 구간을 지우면 다시 전체가 된다.
/// 시각은 정수 초로 맞추되, 맨 끝은 영상 길이 그대로(소수 포함)이다.
/// </summary>
public sealed class ClipRanges
{
    /// <summary>한 번에 고를 수 있는 구간 수(서로 다른 색의 수와 같다).</summary>
    public const int MaxCount = 8;

    public const double MinLength = 1;

    /// <summary>색 번호별 계열. 같은 계열(파랑·보라 등)은 나란히 있으면 헷갈리므로 이웃한 구간에는 되도록 쓰지 않는다.</summary>
    /// <remarks>0 흰색 · 1 파랑 · 2 주황 · 3 청록 · 4 노랑 · 5 분홍 · 6 초록 · 7 보라</remarks>
    private static readonly int[] ColorFamily = { 0, 1, 2, 3, 2, 2, 3, 1 };

    private readonly List<ClipRange> _items = new();

    public ClipRanges(double duration)
    {
        if (!double.IsFinite(duration) || duration < MinLength * 2) throw new ArgumentOutOfRangeException(nameof(duration));
        Duration = duration;
        Active = Insert(0, duration);
    }

    public double Duration { get; }

    /// <summary>시간 순서.</summary>
    public IReadOnlyList<ClipRange> Items => _items;

    /// <summary>시각 칸과 손잡이로 고치고 있는 구간.</summary>
    public ClipRange Active { get; private set; }

    /// <summary>아무것도 자르지 않은 상태(영상 전체).</summary>
    public bool IsWhole => _items.Count == 1 && _items[0].Start <= 0 && _items[0].End >= Duration;

    public double TotalLength => _items.Sum(r => r.Length);

    public void Select(ClipRange range)
    {
        if (_items.Contains(range)) Active = range;
    }

    /// <summary>다시 영상 전체로.</summary>
    public void Reset()
    {
        _items.Clear();
        Active = Insert(0, Duration);
    }

    /// <summary>구간을 지운다. 하나뿐이면 다시 영상 전체가 된다.</summary>
    public void Remove(ClipRange range)
    {
        int i = _items.IndexOf(range);
        if (i < 0) return;
        if (_items.Count == 1)
        {
            Reset();
            return;
        }
        _items.RemoveAt(i);
        if (Active == range) Active = _items[Math.Min(i, _items.Count - 1)];
    }

    // ───────────── 만들기 ─────────────

    public bool CanAdd => _items.Count < MaxCount && (GapFits(LargestGap()) || CanSplit(Longest()));

    /// <summary>
    /// 구간을 하나 더 만든다. 가장 넓은 빈 곳의 가운데에 만들되, 빈 곳이 너무 좁으면(영상 전체일 때 등)
    /// 가장 긴 구간을 둘로 나눈다. 자리가 없으면 null.
    /// </summary>
    public ClipRange? Add()
    {
        if (!CanAdd) return null;
        var gap = LargestGap();
        var longest = Longest();
        if (CanSplit(longest) && (!GapFits(gap) || gap.To - gap.From < Duration / 12)) return Split(longest);

        double length = Math.Max(MinLength, Math.Round((gap.To - gap.From) / 3));
        double start = gap.From + Math.Floor((gap.To - gap.From - length) / 2);
        Active = Insert(start, SnapEnd(start + length));
        return Active;
    }

    /// <summary>막대를 끌어서 구간을 만들 수 있는지.</summary>
    public bool CanDraw(double anchor) => IsWhole || (_items.Count < MaxCount && GapFits(GapAt(anchor)));

    /// <summary>
    /// 막대를 끌어서 구간을 만든다. <paramref name="anchor"/>가 있는 빈 곳을 벗어나지 않는다. 자리가 없으면 null.
    /// 영상 전체가 골라져 있었으면 끈 부분만 고른 것으로 바뀐다.
    /// </summary>
    public ClipRange? Draw(double anchor, double value)
    {
        if (!CanDraw(anchor)) return null;
        var (from, to) = (0.0, Duration);
        if (IsWhole) _items.Clear();
        else (from, to) = GapAt(anchor);
        Active = Insert(from, to);
        Stretch(Active, anchor, value);
        return Active;
    }

    /// <summary>끌어서 만드는 중: 처음 누른 시각과 지금 시각 사이로 맞춘다(이웃 구간에서 멈춤).</summary>
    public bool Stretch(ClipRange range, double anchor, double value)
    {
        var (from, to) = Room(range);
        double start = Math.Clamp(Math.Round(Math.Min(anchor, value)), from, Math.Floor(to) - MinLength);
        double end = SnapEnd(Math.Clamp(Math.Round(Math.Max(anchor, value)), start + MinLength, to));
        return Set(range, start, end);
    }

    /// <summary>구간을 둘로 나누고 사이를 조금 비운다. 앞쪽이 원래 구간으로 남는다.</summary>
    private ClipRange Split(ClipRange range)
    {
        double end = range.End, last = Math.Floor(end);
        double length = Math.Max(MinLength, Math.Round((last - range.Start) * 0.4));
        range.End = range.Start + length;
        Active = Insert(last - length, end);
        return Active;
    }

    // ───────────── 고치기 ─────────────

    /// <summary>시작을 옮긴다(이웃 구간과 자기 끝에서 멈춤). 바뀌었으면 true.</summary>
    public bool MoveStart(ClipRange range, double value)
        => Set(range, Math.Clamp(Math.Round(value), Room(range).From, Math.Floor(range.End - MinLength)), range.End);

    /// <summary>끝을 옮긴다(자기 시작과 이웃 구간에서 멈춤). 바뀌었으면 true.</summary>
    public bool MoveEnd(ClipRange range, double value)
        => Set(range, range.Start, SnapEnd(Math.Clamp(Math.Round(value), range.Start + MinLength, Room(range).To)));

    /// <summary>시작과 끝 중 가까운 쪽을 이 시각으로 옮긴다. 시작 쪽이면 true.</summary>
    public bool MoveNearest(ClipRange range, double value)
    {
        bool isStart = Math.Abs(value - range.Start) < Math.Abs(value - range.End);
        if (isStart) MoveStart(range, value);
        else MoveEnd(range, value);
        return isStart;
    }

    /// <summary>길이를 그대로 두고 통째로 옮긴다(이웃 구간과 영상 끝에서 멈춤). 바뀌었으면 true.</summary>
    public bool Shift(ClipRange range, double start)
    {
        var (from, to) = Room(range);
        double length = Math.Max(MinLength, Math.Floor(range.End) - range.Start);
        start = Math.Clamp(Math.Round(start), from, Math.Floor(to) - length);
        return Set(range, start, SnapEnd(start + length));
    }

    /// <summary>직접 입력한 시각으로 바꾼다(다른 구간을 건너뛰어 옮길 수도 있다). 잘못된 값이거나 다른 구간과 겹치면 그대로 두고 false.</summary>
    public bool TrySet(ClipRange range, double start, double end, out bool overlaps)
    {
        end = SnapEnd(end);
        overlaps = false;
        if (start < 0 || end - start < MinLength) return false;
        overlaps = _items.Any(r => r != range && start < r.End && r.Start < end);
        if (overlaps) return false;
        Set(range, start, end);
        _items.Sort((a, b) => a.Start.CompareTo(b.Start));
        return true;
    }

    private static bool Set(ClipRange range, double start, double end)
    {
        if (range.Start == start && range.End == end) return false;
        range.Start = start;
        range.End = end;
        return true;
    }

    /// <summary>영상의 마지막 1초 안이거나 그 뒤면 정확히 영상 끝으로.</summary>
    private double SnapEnd(double value) => value >= Math.Floor(Duration) ? Duration : value;

    // ───────────── 자리 ─────────────

    /// <summary>이 구간이 이웃과 겹치지 않고 있을 수 있는 자리.</summary>
    private (double From, double To) Room(ClipRange range)
    {
        int i = _items.IndexOf(range);
        return (i > 0 ? _items[i - 1].End : 0, i + 1 < _items.Count ? _items[i + 1].Start : Duration);
    }

    private static bool GapFits((double From, double To) gap) => gap.To - gap.From >= MinLength;

    private static bool CanSplit(ClipRange range) => Math.Floor(range.End) - range.Start >= MinLength * 2;

    private ClipRange Longest() => _items.MaxBy(r => r.Length)!;

    private (double From, double To) GapAt(double value)
    {
        double from = 0;
        foreach (var r in _items)
        {
            if (value < r.Start) return (from, r.Start);
            from = r.End;
            if (value < r.End) return (from, from); // 구간 안
        }
        return (from, Duration);
    }

    private (double From, double To) LargestGap()
    {
        var best = (From: 0.0, To: 0.0);
        double from = 0;
        foreach (var r in _items)
        {
            if (r.Start - from > best.To - best.From) best = (from, r.Start);
            from = r.End;
        }
        return Duration - from > best.To - best.From ? (from, Duration) : best;
    }

    private ClipRange Insert(double start, double end)
    {
        int i = _items.FindIndex(r => r.Start >= end);
        if (i < 0) i = _items.Count;
        var range = new ClipRange(start, end, PickColor(i));
        _items.Insert(i, range);
        return range;
    }

    /// <summary>쓰지 않는 색 중 앞의 것. 이웃과 비슷한 색은 피한다.</summary>
    private int PickColor(int index)
    {
        var near = new[] { index - 1, index }.Where(i => i >= 0 && i < _items.Count).Select(i => ColorFamily[_items[i].Color]).ToList();
        var free = Enumerable.Range(0, MaxCount).Except(_items.Select(r => r.Color)).ToList();
        return free.Where(c => !near.Contains(ColorFamily[c])).Append(free[0]).First();
    }

    // ───────────── 표시·다운로드 요청 ─────────────

    /// <summary>화면에 보이는 시각. 맨 끝은 반올림한 영상 길이로 보인다.</summary>
    public string TimeText(double seconds) => TimeCode.Format(Shown(seconds), Duration);

    /// <summary>"1:00~3:00"</summary>
    public string Label(ClipRange range) => TimeText(range.Start) + "~" + TimeText(range.End);

    /// <summary>파일 이름에 붙이는 구간 표시: " (1.00-3.00)"</summary>
    public string FileSuffix(ClipRange range) => TimeCode.FileSuffix(range.Start, Shown(range.End), Duration);

    /// <summary>이 구간만 받는 옵션. 영상의 처음부터이거나 끝까지이면 그쪽은 비워 둔다.</summary>
    public DownloadOptions Apply(DownloadOptions options, ClipRange range)
    {
        var o = options.Clone();
        o.ClipStart = range.Start > 0 ? range.Start : null;
        o.ClipEnd = range.End < Duration ? range.End : null;
        return o;
    }

    /// <summary>영상 전체의 예상 크기 중 이 길이가 차지하는 몫.</summary>
    public long? Share(long? size, double length) => size is > 0 ? (long)(size.Value * (length / Duration)) : size;

    private double Shown(double seconds) => seconds >= Duration ? Math.Round(Duration) : seconds;
}
