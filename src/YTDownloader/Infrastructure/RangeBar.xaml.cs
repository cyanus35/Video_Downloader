using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YTDownloader.Core;
using Handle = System.Windows.Controls.Primitives.Thumb; // 이 앱의 Thumb(미리보기 그림)와 이름이 같다

namespace YTDownloader;

/// <summary>
/// 한 영상에서 받을 구간들을 서로 다른 색의 막대로 보여 주고 고르는 막대.
/// - 손잡이를 끌면 시작·끝이, 막대를 끌면 구간이 통째로 움직이고, 빈 곳을 끌면 새 구간이 생긴다.
/// - 구간을 오른쪽 클릭하거나 손잡이에서 Delete를 누르면 지워진다.
/// - 구간이 하나뿐이면 막대를 누른 곳으로 가까운 손잡이가 옮겨 간다.
/// 손잡이는 고른 구간(과 마우스를 올린 구간)에만 보인다.
/// </summary>
public partial class RangeBar : UserControl
{
    private const double FillHeight = 8;

    /// <summary>아주 짧은 구간도 보이도록 하는 최소 너비.</summary>
    private const double MinFillWidth = 4;

    /// <summary>손잡이를 잡을 수 있는 거리.</summary>
    private const double GripReach = 9;

    /// <summary>이보다 가까이 겹친 손잡이들은 끄는 방향을 보고 고른다.</summary>
    private const double SameSpot = 3;

    /// <summary>구간 색 번호별 색. 창 바탕 위에서 서로, 그리고 색각 이상에서도 이웃한 번호끼리 구별되는 순서.</summary>
    private static readonly Brush[] Palette =
        new uint[] { 0xFFFFFF, 0x338CED, 0xE76624, 0x00A888, 0xD28E05, 0xE24D8B, 0x0AAC23, 0x9887EF }.Select(ToBrush).ToArray();

    private enum Drag { None, Pressed, Edge, Body, Draw, Ignored }

    private sealed record Segment(ClipRange Range, Border Area, Handle Start, Handle End);

    private readonly List<Segment> _segments = new();
    private readonly List<(ClipRange Range, bool IsStart)> _grips = new();
    private ClipRanges? _ranges;
    private ClipRange? _hot;
    private ClipRange? _rightPressed;

    // 왼쪽 단추를 누르고 있는 동안
    private Drag _drag;
    private double _pressX;
    private ClipRange? _target;
    private bool _targetIsStart;
    private double _origin;

    public RangeBar() => InitializeComponent();

    /// <summary>사용자가 구간을 고치거나 만들거나 지우거나 다른 구간을 고름.</summary>
    public event EventHandler? Changed;

    /// <summary>보여 줄 구간들. 코드에서 내용을 바꾼 뒤에는 <see cref="Refresh"/>를 부른다.</summary>
    public ClipRanges? Ranges
    {
        get => _ranges;
        set
        {
            EndDrag();
            _ranges = value;
            Refresh();
        }
    }

    public static Brush BrushOf(ClipRange range) => Palette[range.Color];

    private static Brush ToBrush(uint rgb)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return b;
    }

    // ───────────── 그리기 ─────────────

    /// <summary>지금 구간들에 맞춰 다시 그린다(이벤트 없음).</summary>
    public void Refresh()
    {
        var items = _ranges?.Items ?? Array.Empty<ClipRange>();
        bool lostFocus = false;
        for (int i = _segments.Count - 1; i >= 0; i--)
        {
            var s = _segments[i];
            if (items.Contains(s.Range)) continue;
            lostFocus |= s.Start.IsKeyboardFocused || s.End.IsKeyboardFocused;
            Layer.Children.Remove(s.Area);
            Layer.Children.Remove(s.Start);
            Layer.Children.Remove(s.End);
            _segments.RemoveAt(i);
        }
        foreach (var r in items)
            if (Find(r) == null) _segments.Add(CreateSegment(r));

        if (_hot != null && Find(_hot) == null) _hot = null;
        Place();
        UpdateHandles();
        if (_drag == Drag.None) Root.Cursor = IdleCursor;
        if (lostFocus && _ranges != null) FocusHandle(_ranges.Active, isStart: true);
    }

    private Segment CreateSegment(ClipRange range)
    {
        var brush = BrushOf(range);
        var fill = new Border { Height = FillHeight, CornerRadius = new CornerRadius(FillHeight / 2), Background = brush, VerticalAlignment = VerticalAlignment.Center };
        var area = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = fill };
        var s = new Segment(range, area, CreateHandle(brush, L.T("시작 시각")), CreateHandle(brush, L.T("끝 시각")));
        Layer.Children.Add(s.Area);
        Layer.Children.Add(s.Start);
        Layer.Children.Add(s.End);
        return s;
    }

    private Handle CreateHandle(Brush brush, string name)
    {
        var t = new Handle { Style = (Style)Resources["RangeHandle"], Foreground = brush };
        AutomationProperties.SetName(t, name);
        t.KeyDown += Handle_KeyDown;
        t.GotKeyboardFocus += Handle_GotKeyboardFocus;
        return t;
    }

    private void Layer_SizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void Place()
    {
        double w = Layer.ActualWidth, h = Layer.ActualHeight;
        if (w <= 0 || h <= 0 || _ranges == null) return;
        Track.Width = w;
        Canvas.SetTop(Track, (h - Track.Height) / 2);
        for (int i = 0; i < _ranges.Items.Count; i++)
        {
            var r = _ranges.Items[i];
            var s = Find(r)!;
            double x1 = X(r.Start), x2 = X(r.End);
            double width = Math.Max(MinFillWidth, x2 - x1);
            Canvas.SetLeft(s.Area, Math.Clamp((x1 + x2 - width) / 2, 0, Math.Max(0, w - width)));
            s.Area.Width = width;
            s.Area.Height = h;
            PlaceHandle(s.Start, x1, h, i * 2);
            PlaceHandle(s.End, x2, h, i * 2 + 1);
            s.Area.ToolTip = s.Start.ToolTip = s.End.ToolTip = _ranges.IsWhole ? null : L.F("{0} (오른쪽 클릭: 삭제)", _ranges.Label(r));
        }
    }

    private static void PlaceHandle(Handle t, double x, double height, int tabIndex)
    {
        Canvas.SetLeft(t, x - t.Width / 2);
        Canvas.SetTop(t, (height - t.Height) / 2);
        t.TabIndex = tabIndex; // 만든 순서가 아니라 시간 순서로 넘어가게
    }

    private void UpdateHandles()
    {
        foreach (var s in _segments)
        {
            bool active = s.Range == _ranges?.Active;
            double opacity = active || s.Range == _hot ? 1 : 0; // 0이어도 끌고 포커스를 받을 수 있다
            foreach (var t in new[] { s.Start, s.End })
            {
                t.Opacity = opacity;
                Panel.SetZIndex(t, active ? 2 : 1);
            }
        }
    }

    // ───────────── 자리 ─────────────

    private double X(double seconds) => seconds / _ranges!.Duration * Layer.ActualWidth;

    private double Seconds(double x) => Layer.ActualWidth <= 0 ? 0 : x / Layer.ActualWidth * _ranges!.Duration;

    private Segment? Find(ClipRange range) => _segments.Find(s => s.Range == range);

    /// <summary>이 자리의 구간. 손잡이가 삐져나온 만큼은 구간 밖이어도 가장 가까운 구간으로 본다.</summary>
    private ClipRange? RangeAt(double x)
    {
        ClipRange? best = null;
        double bestDistance = GripReach;
        foreach (var r in _ranges!.Items)
        {
            double a = X(r.Start), b = X(r.End);
            double distance = x < a ? a - x : x > b ? x - b : 0;
            if (distance < bestDistance || (distance == bestDistance && best == null)) (best, bestDistance) = (r, distance);
        }
        return best;
    }

    /// <summary>이 자리에서 잡을 수 있는 손잡이들(시간 순서). 거의 같은 자리에 겹쳐 있으면 둘 이상이다.</summary>
    private void FindGrips(double x)
    {
        _grips.Clear();
        double best = GripReach;
        foreach (var r in _ranges!.Items) best = Math.Min(best, Math.Min(Math.Abs(x - X(r.Start)), Math.Abs(x - X(r.End))));
        double reach = Math.Min(GripReach, best + SameSpot);
        foreach (var r in _ranges.Items)
        {
            if (Math.Abs(x - X(r.Start)) <= reach) _grips.Add((r, true));
            if (Math.Abs(x - X(r.End)) <= reach) _grips.Add((r, false));
        }
    }

    // ───────────── 마우스 ─────────────

    private bool Single => _ranges!.Items.Count == 1;

    /// <summary>빈 곳의 커서: 구간이 하나면 누르는 곳, 여럿이면 끌어서 새 구간을 만드는 곳.</summary>
    private Cursor? IdleCursor
        => _ranges == null ? null : Single ? Cursors.Hand : _ranges.Items.Count < ClipRanges.MaxCount ? Cursors.Cross : null;

    private void Root_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_ranges == null || _drag != Drag.None) return;
        e.Handled = true;
        _pressX = e.GetPosition(Layer).X;
        _drag = Drag.Pressed;
        FindGrips(_pressX);
        if (_grips.Count > 0)
        {
            int active = _grips.FindIndex(g => g.Range == _ranges.Active);
            Grab(_grips[Math.Max(0, active)]);
        }
        else
        {
            _target = RangeAt(_pressX);
            if (_target != null && !Single) FocusHandle(_target, isStart: _pressX - X(_target.Start) < X(_target.End) - _pressX);
        }
        Root.CaptureMouse();
    }

    private void Grab((ClipRange Range, bool IsStart) grip)
    {
        (_target, _targetIsStart) = grip;
        _origin = grip.IsStart ? grip.Range.Start : grip.Range.End;
        FocusHandle(grip.Range, grip.IsStart);
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        if (_ranges == null) return;
        double x = e.GetPosition(Layer).X;
        if (_drag == Drag.None)
        {
            SetHot(RangeAt(x));
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }
        if (_drag == Drag.Pressed && !BeginDrag(x)) return;

        double moved = _origin + Seconds(x - _pressX);
        bool changed = _drag switch
        {
            Drag.Edge => _targetIsStart ? _ranges.MoveStart(_target!, moved) : _ranges.MoveEnd(_target!, moved),
            Drag.Body => _ranges.Shift(_target!, moved),
            Drag.Draw => _ranges.Stretch(_target!, _origin, moved),
            _ => false,
        };
        if (changed) OnChanged();
    }

    /// <summary>누른 뒤 처음 움직일 때 무엇을 끄는지 정한다. 아직 끄는 것이 아니면 false.</summary>
    private bool BeginDrag(double x)
    {
        double dx = x - _pressX;
        if (_grips.Count > 0)
        {
            if (dx == 0) return false;
            if (_grips.Count > 1) Grab(dx < 0 ? _grips[0] : _grips[^1]);
            StartDrag(Drag.Edge, Cursors.SizeWE);
            (_targetIsStart ? Find(_target!)!.Start : Find(_target!)!.End).Tag = "drag";
            return true;
        }
        if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance) return false;
        if (_target != null && !_ranges!.IsWhole)
        {
            _origin = _target.Start;
            StartDrag(Drag.Body, Cursors.SizeWE);
            return true;
        }
        _origin = Seconds(Math.Clamp(_pressX, 0, Layer.ActualWidth));
        _target = _ranges!.Draw(_origin, _origin + Seconds(dx));
        if (_target == null)
        {
            StartDrag(Drag.Ignored, null);
            return true;
        }
        StartDrag(Drag.Draw, Cursors.Cross);
        OnChanged();
        FocusHandle(_target, isStart: dx < 0);
        return true;
    }

    private void StartDrag(Drag drag, Cursor? cursor)
    {
        _drag = drag;
        Root.Cursor = cursor;
        if (_target != null) SetHot(_target);
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == Drag.None) return;
        bool click = _drag == Drag.Pressed && _grips.Count == 0;
        EndDrag();
        if (!click || !Single) return;
        bool isStart = _ranges!.MoveNearest(_ranges.Active, Seconds(_pressX));
        FocusHandle(_ranges.Active, isStart);
        OnChanged();
    }

    private void Root_LostMouseCapture(object sender, MouseEventArgs e) => EndDrag();

    private void EndDrag()
    {
        if (_drag == Drag.None) return;
        _drag = Drag.None;
        foreach (var s in _segments) s.Start.Tag = s.End.Tag = null;
        Root.Cursor = IdleCursor;
        Root.ReleaseMouseCapture();
    }

    private void Root_MouseLeave(object sender, MouseEventArgs e)
    {
        _rightPressed = null;
        if (_drag == Drag.None) SetHot(null);
    }

    private void SetHot(ClipRange? range)
    {
        if (range == _hot) return;
        _hot = range;
        UpdateHandles();
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        => _rightPressed = _ranges != null && _drag == Drag.None ? RangeAt(e.GetPosition(Layer).X) : null;

    private void Root_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var range = _rightPressed;
        _rightPressed = null;
        if (range == null || _drag != Drag.None || RangeAt(e.GetPosition(Layer).X) != range) return;
        e.Handled = true;
        Remove(range);
        SetHot(RangeAt(e.GetPosition(Layer).X));
    }

    private void Remove(ClipRange range)
    {
        if (_ranges!.IsWhole) return;
        _ranges.Remove(range);
        OnChanged();
    }

    private void OnChanged()
    {
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ───────────── 키보드 ─────────────

    /// <summary>손잡이에 포커스를 준다. 그 구간이 고른 구간이 된다.</summary>
    private void FocusHandle(ClipRange range, bool isStart)
    {
        if (Find(range) is not { } s) return;
        (isStart ? s.Start : s.End).Focus();
        Select(range); // 창이 비활성이라 포커스 이벤트가 오지 않아도
    }

    private void Select(ClipRange range)
    {
        if (_ranges == null || _ranges.Active == range) return;
        _ranges.Select(range);
        OnChanged();
    }

    private void Handle_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_segments.Find(s => s.Start == sender || s.End == sender) is { } seg) Select(seg.Range);
    }

    private void Handle_KeyDown(object sender, KeyEventArgs e)
    {
        if (_ranges == null || _drag != Drag.None || _segments.Find(s => s.Start == sender || s.End == sender) is not { } seg) return;
        var range = seg.Range;
        bool isStart = sender == seg.Start;
        double cur = Math.Floor(isStart ? range.Start : range.End);
        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
        double? next = e.Key switch
        {
            Key.Left or Key.Down => cur - step,
            Key.Right or Key.Up => cur + step,
            Key.PageDown => cur - 10,
            Key.PageUp => cur + 10,
            Key.Home => 0,
            Key.End => _ranges.Duration,
            _ => null,
        };
        if (next is { } n)
        {
            if (isStart ? _ranges.MoveStart(range, n) : _ranges.MoveEnd(range, n)) OnChanged();
        }
        else if (e.Key == Key.Delete)
        {
            Remove(range);
        }
        else
        {
            return;
        }
        e.Handled = true;
    }
}
