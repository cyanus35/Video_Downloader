using System.Collections;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace YTDownloader;

/// <summary>
/// 내장 브라우저(WebView2) 위에 떠 있는 WPF 내용.
/// WebView2는 자체 창(HWND)이라 같은 창 안의 WPF 내용은 늘 그 아래에 가려진다. 그래서 내용을 투명한 자식 창에 따로 그려
/// WebView2 창보다 위에 둔다. 완전히 투명한 곳은 그려지지도 않고 마우스 입력도 아래 화면으로 지나간다.
/// 내용은 논리 트리로 이 요소에 이어져 있어 자원·글꼴·단축키(라우트 이벤트)가 창 안의 다른 내용처럼 동작하고,
/// 크기도 보통 요소처럼 내용에 맞춰진다.
/// </summary>
[ContentProperty(nameof(Child))]
public sealed class OverlayHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int WM_GETOBJECT = 0x003D;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;

    private readonly Root _root;
    private HwndSource? _source;

    public OverlayHost()
    {
        _root = new Root(this);
        AddLogicalChild(_root);
        // 숨긴 동안에는 안쪽도 숨겨, 보이지 않는 진행 막대 애니메이션 등을 그리지 않게 한다
        IsVisibleChanged += (_, _) => _root.Visibility = IsVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>떠 있는 내용.</summary>
    public UIElement? Child
    {
        get => _root.Child;
        set => _root.Child = value;
    }

    protected override IEnumerator LogicalChildren => new object[] { _root }.GetEnumerator();

    /// <summary>같은 부모 안의 다른 자식 창(WebView2)보다 위로. 새로 만든 창은 맨 위에 놓이므로, WebView2를 만들 때마다 부른다.</summary>
    public void BringToTop()
    {
        if (Handle != IntPtr.Zero) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    // ───────────── 창 ─────────────

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        var p = new HwndSourceParameters(string.Empty)
        {
            ParentWindow = hwndParent.Handle,
            WindowStyle = WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN, // 보이기·자리 잡기는 HwndHost가 한다
            UsesPerPixelTransparency = true,
        };
        p.SetPosition(0, 0);
        p.SetSize(1, 1);
        _source = new HwndSource(p);
        if (_source.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        ((IKeyboardInputSink)_source).KeyboardInputSite = new Site(this, _source);
        _source.RootVisual = _root;
        return new HandleRef(this, _source.Handle);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _source?.Dispose();
        _source = null;
    }

    // 화면 낭독기 등(UI 자동화)에는 안쪽 창이 직접 답하게 한다. 기본 동작은 안쪽 내용을 감춘다.
    // 이 요소까지 바깥 창의 목록에 넣으면 같은 창이 두 곳에 이어져 훑는 쪽이 끝없이 맴돌므로 빼 둔다.
    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        => msg == WM_GETOBJECT ? IntPtr.Zero : base.WndProc(hwnd, msg, wParam, lParam, ref handled);

    protected override AutomationPeer? OnCreateAutomationPeer() => null;

    // ───────────── 크기: 내용에 맞춘다 ─────────────

    /// <summary>바깥 배치가 내준 너비.</summary>
    private double _availableWidth;

    protected override Size MeasureOverride(Size constraint)
    {
        if (_availableWidth != constraint.Width)
        {
            _availableWidth = constraint.Width;
            _root.InvalidateMeasure();
        }
        _root.Measure(constraint);
        return _root.DesiredSize;
    }

    /// <summary>
    /// 자식 창의 뿌리. 내용을 창 크기가 아니라 바깥에서 내준 너비로, 높이는 제한 없이 잰다. 창 크기로 재면 창이 작아도 커져야 함을 알 수 없고,
    /// 픽셀에 맞춘 창 너비가 글보다 조금이라도 좁을 때 줄이 바뀌어 아래쪽이 잘린다.
    /// 원하는 크기가 달라지면 바깥 요소의 크기도 다시 정하게 한다.
    /// </summary>
    private sealed class Root(OverlayHost host) : Decorator
    {
        protected override Size MeasureOverride(Size constraint)
        {
            if (Child == null) return default;
            Child.Measure(new Size(host._availableWidth, double.PositiveInfinity));
            return Child.DesiredSize;
        }

        protected override void OnChildDesiredSizeChanged(UIElement child)
        {
            base.OnChildDesiredSizeChanged(child);
            host.InvalidateMeasure();
        }
    }

    // ───────────── 키보드: 안쪽 창에 포커스가 있으면 바깥 창이 받은 키를 넘겨준다 ─────────────

    private IKeyboardInputSink? Sink => _source is { IsDisposed: false } s ? s : null;

    // 안쪽에서 일어난 키 이벤트도 논리 트리를 따라 이 요소를 지나간다. 그것까지 HwndHost가 다시 안쪽으로 넘기면
    // 끝없이 맴돌므로(스택 넘침), 바깥 창이 이 요소에 직접 일으킨 것만 넘긴다.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, this)) base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, this)) base.OnKeyUp(e);
    }

    protected override bool TranslateAcceleratorCore(ref MSG msg, ModifierKeys modifiers)
        => Sink?.TranslateAccelerator(ref msg, modifiers) ?? false;

    protected override bool TranslateCharCore(ref MSG msg, ModifierKeys modifiers)
        => Sink?.TranslateChar(ref msg, modifiers) ?? false;

    protected override bool OnMnemonicCore(ref MSG msg, ModifierKeys modifiers)
        => Sink?.OnMnemonic(ref msg, modifiers) ?? false;

    protected override bool TabIntoCore(TraversalRequest request)
        => Sink?.TabInto(request) ?? false;

    /// <summary>안쪽의 마지막 항목에서 Tab을 누르면 바깥 창의 다음 항목으로 이어지게 한다.</summary>
    private sealed class Site(OverlayHost host, IKeyboardInputSink sink) : IKeyboardInputSite
    {
        public IKeyboardInputSink Sink { get; } = sink;

        public bool OnNoMoreTabStops(TraversalRequest request)
            => ((IKeyboardInputSink)host).KeyboardInputSite?.OnNoMoreTabStops(request) ?? false;

        public void Unregister() => Sink.KeyboardInputSite = null;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
