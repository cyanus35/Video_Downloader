using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using YTDownloader.Core;

namespace YTDownloader;

public enum SettingsTab { Download, Playback, Advanced, Diagnostics }

/// <summary>설정 창. 확인을 누르면 <see cref="Result"/>에 바뀐 설정 사본이 담긴다(적용은 호출한 쪽에서).</summary>
public partial class SettingsWindow : Window
{
    private static readonly (int Kbps, string Label)[] RatePresets =
    {
        (0, L.T("제한 없음")), (512, "512 KB/s"), (1024, "1 MB/s"), (2048, "2 MB/s"), (5120, "5 MB/s"), (10240, "10 MB/s"), (20480, "20 MB/s"),
    };

    private static readonly ToolKind[] ToolKinds = { ToolKind.YtDlp, ToolKind.Ffmpeg, ToolKind.Deno };

    private readonly AppSettings _working;
    private readonly CancellationTokenSource _cts = new();
    private readonly ObservableCollection<ToolRow> _tools = new();
    private IReadOnlyList<SelfTestResult>? _selfTest;
    private bool _diagnosticsLoaded;
    private bool _closed;

    public SettingsWindow(AppSettings workingCopy, SettingsTab initialTab)
    {
        InitializeComponent();
        TitleBar.Attach(this);
        _working = workingCopy;
        FillChoices();
        LoadFrom(_working);

        ToolList.ItemsSource = _tools;
        foreach (var kind in ToolKinds)
        {
            var row = new ToolRow(kind, "");
            RefreshToolRow(row);
            _tools.Add(row);
        }
        DataFolderText.Text = L.T("데이터 폴더: ") + AppPaths.DataDir + (AppPaths.IsPortable ? L.T(" (포터블 모드)") : "");
        MemoryText.Text = BuildMemoryText();
        Tabs.SelectedIndex = Math.Clamp((int)initialTab, 0, Tabs.Items.Count - 1);

        AppServices.Tools.Changed += OnToolsChanged;
        Loaded += (_, _) =>
        {
            MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);
            if (ActualHeight > MaxHeight) Height = MaxHeight;
            if (Tabs.SelectedIndex == (int)SettingsTab.Diagnostics) LoadDiagnostics();
        };
        Closing += (_, _) =>
        {
            _closed = true;
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        };
        Closed += (_, _) => AppServices.Tools.Changed -= OnToolsChanged;
    }

    /// <summary>확인으로 닫혔을 때의 새 설정.</summary>
    public AppSettings? Result { get; private set; }

    // ───────────── 값 채우기·읽기 ─────────────

    private void FillChoices()
    {
        KindCombo.ItemsSource = new[]
        {
            new Choice<MediaKind>(MediaKind.Video, L.T("동영상 (MP4)")),
            new Choice<MediaKind>(MediaKind.Mp3, L.T("MP3 (음악·음성)")),
            new Choice<MediaKind>(MediaKind.M4a, L.T("M4A (원음 AAC, 변환 없음)")),
        };
        ResolutionCombo.ItemsSource = AppSettings.ResolutionChoices.Select(r =>
        {
            if (r == 0) return new Choice<int>(0, L.T("가장 좋은 화질"));
            var tag = FormatSelector.ResolutionTag(r);
            return new Choice<int>(r, $"{r}p" + (tag.Length > 0 ? $" ({tag})" : "") + (r == 1080 ? L.T(" · 권장") : ""));
        }).ToList();
        CodecCombo.ItemsSource = new[]
        {
            new Choice<CodecPreference>(CodecPreference.Compatible, L.T("호환성 우선 (H.264)")),
            new Choice<CodecPreference>(CodecPreference.Efficient, L.T("용량 우선 (VP9)")),
        };
        BitrateCombo.ItemsSource = AppSettings.Mp3BitrateChoices.Select(k => new Choice<int>(k, k switch
        {
            128 => L.T("128 kbps (작은 용량)"),
            192 => L.T("192 kbps (권장)"),
            320 => L.T("320 kbps (최고)"),
            _ => Fmt.Kbps(k),
        })).ToList();
        ConcurrentCombo.ItemsSource = Enumerable.Range(1, 4).Select(n => new Choice<int>(n, n == 2 ? L.T("2개 (권장)") : L.F("{0}개", n))).ToList();
        // 언어 이름은 그 언어로 표시(어느 언어 화면에서도 찾을 수 있도록)
        LanguageCombo.ItemsSource = L.Choices.Select(lang => new Choice<DisplayLanguage>(lang, L.NativeName(lang)))
            .Prepend(new Choice<DisplayLanguage>(DisplayLanguage.System,
                L.F("시스템 기본값 ({0})", L.NativeName(L.Resolve(DisplayLanguage.System)))))
            .ToList();
        PlaybackCodecCombo.ItemsSource = new[]
        {
            new Choice<PlaybackCodecMode>(PlaybackCodecMode.Auto, L.T("자동 (제한 없음)")),
            new Choice<PlaybackCodecMode>(PlaybackCodecMode.NoAv1, L.T("AV1 제외 (권장)")),
            new Choice<PlaybackCodecMode>(PlaybackCodecMode.H264Only, L.T("H.264만 (가장 가벼움, 최대 1080p)")),
        };
    }

    private static void Select<T>(ComboBox combo, T value)
    {
        var items = combo.Items.OfType<Choice<T>>().ToList();
        combo.SelectedItem = items.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value)) ?? items.FirstOrDefault();
    }

    private static T Selected<T>(ComboBox combo, T fallback) => combo.SelectedItem is Choice<T> c ? c.Value : fallback;

    private void LoadFrom(AppSettings s)
    {
        FolderBox.Text = s.DownloadFolder;
        Select(KindCombo, s.DefaultKind);
        Select(ResolutionCombo, s.PreferredResolution);
        Select(CodecCombo, s.VideoCodec);
        Select(BitrateCombo, s.Mp3Bitrate);
        EmbedThumbCheck.IsChecked = s.EmbedThumbnail;
        EmbedMetaCheck.IsChecked = s.EmbedMetadata;
        SubsCheck.IsChecked = s.DownloadSubtitles;
        AutoSubsCheck.IsChecked = s.IncludeAutoSubtitles;
        SubLangsBox.Text = s.EffectiveSubtitleLanguages;
        Select(ConcurrentCombo, s.MaxConcurrentDownloads);
        var rates = RatePresets.Select(p => new Choice<int>(p.Kbps, p.Label)).ToList();
        if (rates.All(r => r.Value != s.RateLimitKBps)) rates.Add(new Choice<int>(s.RateLimitKBps, L.F("{0} KB/s (사용자 지정)", s.RateLimitKBps)));
        RateCombo.ItemsSource = rates;
        Select(RateCombo, s.RateLimitKBps);
        LowPriorityCheck.IsChecked = s.LowPriorityDownloads;

        Select(LanguageCombo, s.Language);
        Select(PlaybackCodecCombo, s.PlaybackCodec);
        HwAccelCheck.IsChecked = s.HardwareAcceleration;
        SaveMemoryCheck.IsChecked = s.SaveMemoryWhenMinimized;
        ClipboardCheck.IsChecked = s.WatchClipboard;

        (s.Cookies switch { CookieSource.WebView => CookieWebView, CookieSource.Firefox => CookieFirefox, _ => CookieNone }).IsChecked = true;
        AutoUpdateCheck.IsChecked = s.AutoUpdateYtDlp;
        VerboseCheck.IsChecked = s.VerboseLogging;
        UpdateSubsUi();
    }

    private void SaveTo(AppSettings s, string folder)
    {
        s.DownloadFolder = folder;
        s.DefaultKind = Selected(KindCombo, s.DefaultKind);
        s.PreferredResolution = Selected(ResolutionCombo, s.PreferredResolution);
        s.VideoCodec = Selected(CodecCombo, s.VideoCodec);
        s.Mp3Bitrate = Selected(BitrateCombo, s.Mp3Bitrate);
        s.EmbedThumbnail = EmbedThumbCheck.IsChecked == true;
        s.EmbedMetadata = EmbedMetaCheck.IsChecked == true;
        s.DownloadSubtitles = SubsCheck.IsChecked == true;
        s.IncludeAutoSubtitles = AutoSubsCheck.IsChecked == true;
        // 표시 언어 기본값과 같으면 비워 둬서, 나중에 표시 언어를 바꿔도 따라가게 한다
        var subLangs = SanitizeLanguages(SubLangsBox.Text);
        s.SubtitleLanguages = subLangs == L.DefaultSubtitleLanguages() ? "" : subLangs;
        s.MaxConcurrentDownloads = Selected(ConcurrentCombo, s.MaxConcurrentDownloads);
        s.RateLimitKBps = Selected(RateCombo, s.RateLimitKBps);
        s.LowPriorityDownloads = LowPriorityCheck.IsChecked == true;

        s.Language = Selected(LanguageCombo, s.Language);
        s.PlaybackCodec = Selected(PlaybackCodecCombo, s.PlaybackCodec);
        s.HardwareAcceleration = HwAccelCheck.IsChecked == true;
        s.SaveMemoryWhenMinimized = SaveMemoryCheck.IsChecked == true;
        s.WatchClipboard = ClipboardCheck.IsChecked == true;

        s.Cookies = CookieWebView.IsChecked == true ? CookieSource.WebView : CookieFirefox.IsChecked == true ? CookieSource.Firefox : CookieSource.None;
        s.AutoUpdateYtDlp = AutoUpdateCheck.IsChecked == true;
        s.VerboseLogging = VerboseCheck.IsChecked == true;
    }

    /// <summary>"ko, en;ja" → "ko,en,ja" (언어 코드 형태만 남김).</summary>
    internal static string SanitizeLanguages(string? text)
    {
        var parts = (text ?? "").Split(new[] { ',', ' ', ';', '，', '、' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length is > 0 and <= 12 && p.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        return parts.Count == 0 ? L.DefaultSubtitleLanguages() : string.Join(",", parts);
    }

    private void Subs_Changed(object sender, RoutedEventArgs e) => UpdateSubsUi();

    private void UpdateSubsUi() => AutoSubsCheck.IsEnabled = SubsCheck.IsChecked == true;

    // ───────────── 확인·취소·기본값 ─────────────

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var folder = ValidateFolder();
        if (folder == null) return;
        SaveTo(_working, folder);
        Result = _working;
        Log.Info($"설정 저장: 폴더={folder}, 형식={_working.DefaultKind}, 화질={_working.PreferredResolution}, 코덱={_working.VideoCodec}, " +
                 $"동시={_working.MaxConcurrentDownloads}, 제한={_working.RateLimitKBps}KB/s, 재생={_working.PlaybackCodec}, 가속={_working.HardwareAcceleration}, 쿠키={_working.Cookies}");
        DialogResult = true;
    }

    private string? ValidateFolder()
    {
        var folder = FolderBox.Text.Trim().Trim('"');
        string? problem = null;
        try
        {
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
            {
                problem = L.T("저장 폴더는 D:\\동영상 처럼 드라이브부터 시작하는 전체 경로로 입력하세요.");
            }
            else
            {
                folder = Path.GetFullPath(folder);
                if (!AppPaths.TryEnsureWritable(folder))
                    problem = L.F("저장 폴더를 만들거나 파일을 쓸 수 없습니다.\n{0}\n\n다른 폴더를 선택하세요. 백신의 '랜섬웨어 보호(폴더 접근 제어)'가 막는 경우도 있습니다.", folder);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            problem = L.T("저장 폴더 경로가 올바르지 않습니다: ") + ex.Message;
        }
        if (problem == null) return folder;
        Tabs.SelectedIndex = (int)SettingsTab.Download;
        ErrorDialog.ShowMessage(this, L.T("저장 폴더를 사용할 수 없습니다"), problem);
        FolderBox.Focus();
        return null;
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (!ErrorDialog.Confirm(this, L.T("기본값으로 되돌릴까요?"), L.T("모든 설정을 처음 상태로 되돌립니다. [확인]을 눌러야 저장됩니다."), L.T("되돌리기"))) return;
        var d = new AppSettings();
        d.Normalize();
        LoadFrom(d);
    }

    // ───────────── 저장 폴더 ─────────────

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("저장 폴더 선택"), Multiselect = false };
        var start = DownloadDialog.ExistingAncestor(FolderBox.Text.Trim());
        if (start != null) dlg.InitialDirectory = start;
        try
        {
            if (dlg.ShowDialog(this) == true) FolderBox.Text = dlg.FolderName;
        }
        catch (Exception ex)
        {
            Log.Warn("폴더 선택 창 오류", ex);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim().Trim('"');
        bool ok;
        try { ok = Path.IsPathFullyQualified(folder) && Shell.OpenFolder(folder); }
        catch { ok = false; }
        if (!ok) ErrorDialog.ShowMessage(this, L.T("폴더를 열 수 없습니다"), folder.Length > 0 ? folder : L.T("저장 폴더가 지정되지 않았습니다."));
    }

    // ───────────── 구성 요소 ─────────────

    private void RefreshToolRow(ToolRow row)
    {
        var t = AppServices.Tools;
        var info = t.Get(row.Kind);
        if (info.IsInstalled)
        {
            row.Description = $"{ToolManager.Description(row.Kind)} · {info.OriginText} · {info.Path}";
            row.ActionText = L.T("다시 설치");
            row.SetReady(info.Version ?? L.T("버전 알 수 없음"));
        }
        else if (row.Kind == ToolKind.Deno && t.NodePath != null)
        {
            row.Description = L.F("{0} · Node.js {1} 사용 중({2})", ToolManager.Description(row.Kind), t.NodeVersion, t.NodePath);
            row.ActionText = L.T("설치");
            row.SetReady(L.T("Node.js로 대체"));
        }
        else
        {
            row.Description = ToolManager.Description(row.Kind);
            row.ActionText = L.T("설치");
            row.SetPending(L.T("설치되어 있지 않음"));
        }
    }

    private void OnToolsChanged()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_closed) return;
            // 진행 중이거나 결과(완료/실패)를 보여 주는 줄은 그대로 둔다
            foreach (var row in _tools.Where(r => r.State is ToolRowState.Ready or ToolRowState.Pending)) RefreshToolRow(row);
        });
    }

    private async void ToolUpdate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ToolRow row) await UpdateToolAsync(row);
    }

    private async void ToolReinstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ToolRow row || !row.IsIdle) return;
        try
        {
            await InstallToolAsync(row);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"{row.Name} 설치 실패", ex);
            if (_closed) return;
            RefreshToolRow(row);
            row.SetFailed(ToolRow.Describe(ex));
        }
    }

    private async void UpdateAll_Click(object sender, RoutedEventArgs e)
    {
        UpdateAllButton.IsEnabled = false;
        try
        {
            foreach (var row in _tools.ToList())
            {
                if (_closed) return;
                if (row.IsIdle && (AppServices.Tools.Get(row.Kind).IsInstalled || row.State == ToolRowState.Pending))
                    await UpdateToolAsync(row);
            }
        }
        finally
        {
            if (!_closed) UpdateAllButton.IsEnabled = true;
        }
    }

    private async Task UpdateToolAsync(ToolRow row)
    {
        if (!row.IsIdle) return;
        row.SetWorking(L.T("새 버전 확인 중…"));
        try
        {
            var info = await AppServices.Tools.CheckUpdateAsync(row.Kind, _cts.Token);
            if (!info.UpdateAvailable)
            {
                RefreshToolRow(row);
                row.SetDone(L.F("최신 버전입니다 ({0})", info.CurrentVersion ?? info.LatestVersion));
                return;
            }
            Log.Info($"{row.Name} 업데이트: {info.CurrentVersion} → {info.LatestVersion}");
            await InstallToolAsync(row);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Warn($"{row.Name} 업데이트 실패", ex);
            if (_closed) return;
            RefreshToolRow(row);
            row.SetFailed(ToolRow.Describe(ex));
        }
    }

    private async Task InstallToolAsync(ToolRow row)
    {
        row.SetWorking(L.T("준비 중…"));
        await AppServices.Tools.InstallAsync(row.Kind, new Progress<ToolProgress>(row.Report), _cts.Token);
        if (row.Kind == ToolKind.YtDlp) AppServices.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
        if (_closed) return;
        RefreshToolRow(row);
        row.SetDone(L.T("설치 완료 · ") + (AppServices.Tools.Get(row.Kind).Version ?? ""));
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var size = await Task.Run(Maintenance.ClearYtDlpCache);
            CacheText.Text = size > 0 ? L.F("yt-dlp 캐시 {0}를 비웠습니다.", Fmt.Bytes(size)) : L.T("비울 캐시가 없습니다.");
        }
        catch (Exception ex)
        {
            Log.Warn("캐시 비우기 실패", ex);
            CacheText.Text = L.T("캐시를 비우지 못했습니다: ") + ex.Message;
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.DataDir);

    private static string BuildMemoryText()
    {
        var (total, avail, load) = SystemInfo.GetMemoryStatus();
        long app = 0;
        try
        {
            using var p = Process.GetCurrentProcess();
            app = p.PrivateMemorySize64;
        }
        catch { }
        return L.F("시스템 메모리 {0} 중 {1} 사용 가능(사용률 {2}%) · 이 앱 {3}(내장 브라우저 제외)\n", Fmt.Bytes((long)total), Fmt.Bytes((long)avail), load, Fmt.Bytes(app)) +
               L.T("내장 브라우저는 별도 프로세스(msedgewebview2.exe)로 실행됩니다. 최소화 시 메모리 절약을 켜 두면 사용량이 줄어듭니다.");
    }

    // ───────────── 진단 ─────────────

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 안쪽 콤보 상자의 SelectionChanged도 올라오므로 탭 자체의 변경만 처리
        if (!ReferenceEquals(e.OriginalSource, Tabs) || !IsLoaded) return;
        if (Tabs.SelectedIndex == (int)SettingsTab.Diagnostics && !_diagnosticsLoaded) LoadDiagnostics();
        if (Tabs.SelectedIndex == (int)SettingsTab.Playback) MemoryText.Text = BuildMemoryText();
    }

    private void LoadDiagnostics()
    {
        _diagnosticsLoaded = true;
        SystemInfoBox.Text = BuildSystemText();
        RefreshLog();
    }

    private void RefreshLog()
    {
        var lines = Log.GetRecentLines();
        LogBox.Text = string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Count - 300)));
        LogBox.ScrollToEnd();
    }

    private void RefreshLog_Click(object sender, RoutedEventArgs e)
    {
        SystemInfoBox.Text = BuildSystemText();
        RefreshLog();
    }

    internal static string BuildSystemText()
    {
        var sb = new StringBuilder(SystemInfo.GetSummary());
        var t = AppServices.Tools;
        foreach (var kind in ToolKinds)
        {
            var i = t.Get(kind);
            sb.AppendLine($"{i.DisplayName}: " + (i.IsInstalled ? $"{i.Version} ({i.OriginText})" : L.T("없음")));
        }
        if (t.NodePath != null) sb.AppendLine($"Node.js: {t.NodeVersion}");
        sb.AppendLine(L.T("WebView2 런타임: ") + WebViewVersion());
        var s = AppServices.Settings;
        sb.AppendLine(L.F("설정: 동시 {0}개, 선호 화질 {1}, 코덱 {2}, 재생 제한 {3}, ", s.MaxConcurrentDownloads, s.PreferredResolution, s.VideoCodec, s.PlaybackCodec) +
                      L.F("가속 {0}, 쿠키 {1}, 속도 제한 {2}KB/s", (s.HardwareAcceleration ? L.T("켬") : L.T("끔")), s.Cookies, s.RateLimitKBps));
        return sb.ToString().TrimEnd();
    }

    private static string WebViewVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString() ?? L.T("없음");
        }
        catch (Exception)
        {
            return L.T("없음(설치 필요)");
        }
    }

    private async void SelfTest_Click(object sender, RoutedEventArgs e)
    {
        SelfTestButton.IsEnabled = false;
        SelfTestBar.Visibility = Visibility.Visible;
        SelfTestList.ItemsSource = null;
        SelfTestStatus.Text = L.T("시작하는 중…");
        var progress = new Progress<string>(text =>
        {
            if (!_closed) SelfTestStatus.Text = text;
        });
        try
        {
            var results = await SelfTest.RunAsync(AppServices.Tools, AppServices.Settings, progress, _cts.Token);
            if (_closed) return;
            _selfTest = results;
            SelfTestList.ItemsSource = results;
            int failed = results.Count(r => !r.Ok);
            SelfTestStatus.Text = failed == 0 ? L.T("모든 항목이 정상입니다.") : L.F("문제가 있는 항목: {0}개", failed);
            SystemInfoBox.Text = BuildSystemText();
            foreach (var row in _tools.Where(r => r.IsIdle)) RefreshToolRow(row);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error("자가 진단 오류", ex);
            if (!_closed) SelfTestStatus.Text = L.T("자가 진단 중 오류: ") + ex.Message;
        }
        finally
        {
            if (!_closed)
            {
                SelfTestButton.IsEnabled = true;
                SelfTestBar.Visibility = Visibility.Collapsed;
                RefreshLog();
            }
        }
    }

    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T("=== Video Downloader 진단 정보 ==="));
        sb.AppendLine(BuildSystemText());
        if (_selfTest != null)
        {
            sb.AppendLine().AppendLine(L.T("--- 자가 진단 ---"));
            foreach (var r in _selfTest) sb.AppendLine(L.F("{0} {1}: {2}", (r.Ok ? L.T("[정상]") : L.T("[문제]")), r.Name, r.Detail));
        }
        sb.AppendLine().AppendLine(L.T("--- 최근 기록 ---"));
        var lines = Log.GetRecentLines();
        foreach (var l in lines.Skip(Math.Max(0, lines.Count - 150))) sb.AppendLine(l);
        if (!ClipboardUtil.TrySetText(sb.ToString())) return;
        CopyDiagButton.Content = L.T("복사했습니다");
        CopyDiagButton.IsEnabled = false;
        await Task.Delay(2500);
        if (_closed) return;
        CopyDiagButton.Content = L.T("진단 정보 복사");
        CopyDiagButton.IsEnabled = true;
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.LogsDir);

    private void OpenCrash_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppPaths.CrashDir);
}
