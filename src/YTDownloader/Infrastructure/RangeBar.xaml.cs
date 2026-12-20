using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>
/// 시작·끝 두 손잡이로 구간을 고르는 막대(초 단위).
/// 끝 손잡이를 맨 오른쪽에 두면 End == Maximum(영상 끝까지).
/// </summary>
public partial class RangeBar : UserControl
{
    private const double MinGap = 1;
    private double _max = 1;
    private double _start;
    private double _end = 1;

    public RangeBar()
    {
        InitializeComponent();
        AutomationProperties.SetName(StartThumb, L.T("시작 시각"));
        AutomationProperties.SetName(EndThumb, L.T("끝 시각"));
    }

    /// <summary>사용자가 손잡이를 움직여 구간이 바뀜.</summary>
    public event EventHandler? RangeChanged;

    public double Maximum => _max;
    public double Start => _start;
    public double End => _end;

    /// <summary>코드에서 값 설정(이벤트 없음).</summary>
    public void SetRange(double maximum, double start, double end)
    {
        _max = Math.Max(MinGap * 2, maximum);
        _end = Math.Clamp(end, MinGap, _max);
        _start = Math.Clamp(start, 0, Math.Max(0, _end - MinGap));
        Arrange();
    }

    private void Layer_SizeChanged(object sender, SizeChangedEventArgs e) => Arrange();

    private double X(double v) => Layer.ActualWidth <= 0 ? 0 : v / _max * Layer.ActualWidth;

    private void Arrange()
    {
        double w = Layer.ActualWidth, h = Layer.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double barTop = (h - 4) / 2, thumbTop = (h - StartThumb.Height) / 2;
        Track.Width = w;
        Canvas.SetTop(Track, barTop);
        double x1 = X(_start), x2 = X(_end);
        Canvas.SetLeft(Fill, x1);
        Canvas.SetTop(Fill, barTop);
        Fill.Width = Math.Max(0, x2 - x1);
        Canvas.SetLeft(StartThumb, x1 - StartThumb.Width / 2);
        Canvas.SetTop(StartThumb, thumbTop);
        Canvas.SetLeft(EndThumb, x2 - EndThumb.Width / 2);
        Canvas.SetTop(EndThumb, thumbTop);
    }

    /// <summary>화면 위치 → 초(정수로 맞추고, 오른쪽 끝 근처는 정확히 끝).</summary>
    private double ValueAt(double x)
    {
        double w = Layer.ActualWidth;
        if (w <= 0) return 0;
        double v = Math.Clamp(x / w, 0, 1) * _max;
        v = Math.Round(v);
        return v >= Math.Floor(_max) ? _max : v;
    }

    private void Move(bool isStart, double value)
    {
        if (isStart) value = Math.Clamp(value, 0, Math.Max(0, _end - MinGap));
        else value = Math.Clamp(value, Math.Min(_max, _start + MinGap), _max);
        if (isStart ? value == _start : value == _end) return;
        if (isStart) _start = value; else _end = value;
        Arrange();
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Thumb_DragDelta(object sender, DragDeltaEventArgs e)
        => Move(sender == StartThumb, ValueAt(Mouse.GetPosition(Layer).X));

    private void Track_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && (IsInside(d, StartThumb) || IsInside(d, EndThumb))) return;
        double v = ValueAt(e.GetPosition(Layer).X);
        bool start = Math.Abs(v - _start) < Math.Abs(v - _end) || (v < _start);
        Move(start, v);
        (start ? StartThumb : EndThumb).Focus();
        e.Handled = true;
    }

    private static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (var cur = d; cur != null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            if (cur == parent) return true;
        return false;
    }

    private void Thumb_KeyDown(object sender, KeyEventArgs e)
    {
        bool start = sender == StartThumb;
        double cur = start ? _start : _end;
        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
        double? next = e.Key switch
        {
            Key.Left or Key.Down => Math.Ceiling(cur) - step,
            Key.Right or Key.Up => Math.Floor(cur) + step >= Math.Floor(_max) ? _max : Math.Floor(cur) + step,
            Key.PageDown => cur - 10,
            Key.PageUp => cur + 10 >= Math.Floor(_max) ? _max : cur + 10,
            Key.Home => 0,
            Key.End => _max,
            _ => null,
        };
        if (next is { } n)
        {
            Move(start, n);
            e.Handled = true;
        }
    }
}
