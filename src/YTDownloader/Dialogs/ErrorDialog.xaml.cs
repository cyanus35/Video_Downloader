using System.IO;
using System.Text;
using System.Windows;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>
/// 오류 안내 창: 한국어 설명 + 해결 동작 버튼 + 자세한 내용(복사 가능) + 로그 폴더 열기.
/// </summary>
public partial class ErrorDialog : Window
{
    private readonly string _copyText;
    private readonly string _folder;

    private ErrorDialog(string header, string? subHeader, string message, string? detail, string? actionText, string folder, bool warning)
    {
        InitializeComponent();
        TitleBar.Attach(this);
        HeaderText.Text = header;
        if (!string.IsNullOrWhiteSpace(subHeader))
        {
            SubHeaderText.Text = subHeader;
            SubHeaderText.Visibility = Visibility.Visible;
        }
        MessageText.Text = message;
        if (!string.IsNullOrWhiteSpace(detail))
        {
            DetailBox.Text = detail;
            DetailExpander.Visibility = Visibility.Visible;
        }
        if (actionText != null)
        {
            ActionButton.Content = actionText;
            ActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            CloseButton.IsDefault = true;
        }
        if (warning)
        {
            IconText.Text = "\uE7BA";
            IconText.SetResourceReference(ForegroundProperty, "SystemFillColorCautionBrush");
        }
        _folder = folder;
        FolderButton.Content = string.Equals(folder, AppPaths.LogsDir, StringComparison.OrdinalIgnoreCase) ? L.T("로그 폴더 열기") : L.T("보고서 폴더 열기");
        _copyText = BuildCopyText(header, subHeader, message, detail);
        Loaded += (_, _) => (ActionButton.IsDefault && ActionButton.Visibility == Visibility.Visible ? ActionButton : CloseButton).Focus();
    }

    /// <summary>예/아니요 확인(앱 테마에 맞춘 메시지 상자). 예를 누르면 true.</summary>
    public static bool Confirm(Window? owner, string header, string message, string yesText, string? noText = null, bool defaultYes = true)
    {
        noText ??= L.T("취소");
        var dlg = new ErrorDialog(header, null, message, null, yesText, AppPaths.LogsDir, warning: false);
        dlg.IconText.Text = "\uE9CE";
        dlg.IconText.SetResourceReference(ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        dlg.CopyButton.Visibility = Visibility.Collapsed;
        dlg.FolderButton.Visibility = Visibility.Collapsed;
        dlg.CloseButton.Content = noText;
        if (!defaultYes)
        {
            dlg.ActionButton.IsDefault = false;
            dlg.CloseButton.IsDefault = true;
        }
        return Show(dlg, owner);
    }

    /// <summary>해결 동작 버튼의 글자. null이면 버튼 없음.</summary>
    public static string? ActionTextFor(ErrorHint hint) => hint switch
    {
        ErrorHint.UpdateYtDlp => L.T("yt-dlp 업데이트 후 다시 시도"),
        ErrorHint.InstallTools => L.T("구성 요소 설치"),
        ErrorHint.UseCookies => L.T("쿠키 설정 열기"),
        ErrorHint.DiskFull or ErrorHint.PathProblem => L.T("저장 폴더 바꾸기"),
        ErrorHint.ChangeFormat => L.T("다른 화질로 다시 받기"),
        ErrorHint.Unavailable or ErrorHint.LiveStream or ErrorHint.None => null,
        _ => L.T("다시 시도"),
    };

    /// <summary>처리되지 않은 예외 안내(프로그램은 계속 실행).</summary>
    public static void ShowException(Window? owner, Exception ex, string? reportPath)
    {
        var detail = new StringBuilder();
        if (reportPath != null) detail.Append(L.T("오류 보고서: ")).AppendLine(reportPath).AppendLine();
        detail.Append(ex);
        var folder = reportPath != null ? Path.GetDirectoryName(reportPath) ?? AppPaths.LogsDir : AppPaths.LogsDir;
        var dlg = new ErrorDialog(
            L.T("예기치 않은 오류가 발생했습니다"),
            null,
            ex.Message + L.T("\n\n하던 작업은 계속할 수 있습니다. 같은 문제가 반복되면 프로그램을 다시 시작해 보세요. 오류 내용은 로그 폴더에 저장되었습니다."),
            detail.ToString(),
            null,
            folder,
            warning: false);
        Show(dlg, owner);
    }

    /// <summary>다운로드/정보 조회 실패 안내. 사용자가 해결 동작 버튼을 누르면 true.</summary>
    public static bool ShowDownloadError(Window owner, string title, string message, string? detail, ErrorHint hint)
    {
        var dlg = new ErrorDialog(
            L.T("다운로드하지 못했습니다"),
            title,
            message,
            detail,
            ActionTextFor(hint),
            AppPaths.LogsDir,
            warning: hint is ErrorHint.Unavailable or ErrorHint.LiveStream);
        return Show(dlg, owner);
    }

    /// <summary>제목과 내용을 직접 지정하는 일반 안내(해결 동작 없음).</summary>
    public static void ShowMessage(Window? owner, string header, string message, string? detail = null, bool warning = true)
    {
        var dlg = new ErrorDialog(header, null, message, detail, null, AppPaths.LogsDir, warning);
        if (string.IsNullOrWhiteSpace(detail))
        {
            // 단순 안내: 복사·로그 단추는 필요 없음
            dlg.CopyButton.Visibility = Visibility.Collapsed;
            dlg.FolderButton.Visibility = Visibility.Collapsed;
        }
        Show(dlg, owner);
    }

    private static bool Show(ErrorDialog dlg, Window? owner)
    {
        // 활성 창(다른 대화상자일 수 있음)을 우선 소유자로: 뒤에 숨는 것을 방지
        var active = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w != dlg);
        var o = active ?? owner;
        if (o != null && o.IsLoaded && PresentationSource.FromVisual(o) != null)
        {
            dlg.Owner = o;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = true;
        }
        return dlg.ShowDialog() == true;
    }

    private static string BuildCopyText(string header, string? subHeader, string message, string? detail)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[Video Downloader {SystemInfo.AppVersion} / {SystemInfo.OsDescription}]");
        sb.AppendLine(header);
        if (!string.IsNullOrWhiteSpace(subHeader)) sb.AppendLine(subHeader);
        sb.AppendLine();
        sb.AppendLine(message);
        if (!string.IsNullOrWhiteSpace(detail))
        {
            sb.AppendLine();
            sb.AppendLine(L.T("--- 자세한 내용 ---"));
            sb.AppendLine(detail);
        }
        return sb.ToString();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (ClipboardUtil.TrySetText(_copyText))
        {
            CopyButton.Content = L.T("복사했습니다");
            CopyButton.IsEnabled = false;
        }
    }

    private void Folder_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(_folder);

    private void Action_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
