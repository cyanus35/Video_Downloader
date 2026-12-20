using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace YTDownloader;

/// <summary>창 제목 표시줄 색을 앱 배경색에 맞춘다(Windows 11 22000 이상, 그 밖에는 아무 일도 하지 않음).</summary>
internal static class TitleBar
{
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Attach(Window window) => window.SourceInitialized += (_, _) => Apply(window);

    private static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var caption = (Application.Current?.TryFindResource("AppBackgroundBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x26, 0x26, 0x24);
            int c = ColorRef(caption), t = ColorRef(Color.FromRgb(0xF5, 0xF4, 0xEF));
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref c, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref t, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // DWM 없음: 기본 제목 표시줄 유지
        }
    }

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
}
