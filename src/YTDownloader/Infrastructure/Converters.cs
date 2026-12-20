using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using YTDownloader.Core;

namespace YTDownloader;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is true;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value == null || value is string { Length: 0 } ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>다운로드 상태 → 상태 글자 색.</summary>
public sealed class StatusToBrushConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            DownloadStatus.Completed => "SystemFillColorSuccessBrush",
            DownloadStatus.Failed => "SystemFillColorCriticalBrush",
            DownloadStatus.Interrupted => "SystemFillColorCautionBrush",
            DownloadStatus.Running or DownloadStatus.Processing => "AccentTextFillColorPrimaryBrush",
            _ => "TextFillColorSecondaryBrush",
        };
        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
