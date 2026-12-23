using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using YTDownloader.Core;

namespace YTDownloader;

public partial class MainWindow : Window
{
    private const string HomeUrl = "https://www.youtube.com/";

    /// <summary>내장 브라우저 오른쪽 클릭 메뉴에서 뺄 항목(저장·인쇄 등 이 앱에 맞지 않는 것).</summary>
    private static readonly HashSet<string> RemovedMenuItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "saveAs", "print", "createQrCode", "share", "webCapture", "openLinkInNewWindow", "saveLinkAs",
        "saveImageAs", "saveMediaAs", "copyLinkToHighlight", "inspectElement",
    };

    private static readonly string[] AllowedHostSuffixes =
    {
        "youtube.com", "youtu.be", "youtube-nocookie.com", "ytimg.com", "ggpht.com", "googlevideo.com",
        "google.com", "gstatic.com", "googleusercontent.com", "googleapis.com", "withgoogle.com", "google.co.kr",
    };

    private enum InfoKind { Info, Success, Warning, Error }

    private sealed record InfoMessage(
        string Text, InfoKind Kind, string? Action1, Action? OnAction1, string? Action2, Action? OnAction2,
        TimeSpan? AutoHide, string? Key);

    private WebView2? _webView;
    private CoreWebView2Environment? _env;
    private string? _codecScriptId;
    private string _currentUrl = HomeUrl;
    private YouTubeLink? _currentLink;
    private string? _pendingNavigation;
    private readonly string? _startupUrl;
    private readonly List<DateTime> _browserFailures = new();
    private readonly List<DateTime> _renderFailures = new();
    private bool _hwSuggestionShown;
    private bool _isFullScreen;
    private bool _floatInFullScreen;
    private WindowState _fsPrevState;
    private WindowStyle _fsPrevStyle;
    private ResizeMode _fsPrevResize;
    private WindowState _restoreState = WindowState.Normal;
    private string? _lastClipboardUrl;
    private bool _closingStarted;
    private bool _readyToClose;
    private bool _isLoading;
    private bool _dialogOpen;
    private bool _toolsChecked;
    private Task? _toolsCheckTask;
    private bool _updating;
    private int _initializingWebView;
    private DateTime _lastExternalOpen = DateTime.MinValue;
    private DateTime _nextUpdateAttemptUtc = DateTime.MinValue;
    private Action? _placeholderAction;
    private InfoMessage? _currentInfo;
    private readonly List<InfoMessage> _infoQueue = new();
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _infoTimer;
    private readonly DispatcherTimer _taskbarTimer;
    private readonly DispatcherTimer _updateTimer;

    public MainWindow(string? startupUrl)
    {
        InitializeComponent();
        TitleBar.Attach(this);
        _startupUrl = startupUrl;

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(8) };
        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); StatusText.Text = _isLoading ? L.T("불러오는 중…") : L.T("준비"); };
        _infoTimer = new DispatcherTimer(DispatcherPriority.Background);
        _infoTimer.Tick += (_, _) => { _infoTimer.Stop(); CloseInfo(); };
        _taskbarTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _taskbarTimer.Tick += (_, _) => UpdateTaskbarProgress();
        _updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(45) };
        _updateTimer.Tick += UpdateTimer_Tick;

        RestorePlacement();

        var dm = AppServices.Downloads;
        DownloadList.ItemsSource = dm.Items;
        dm.QueueChanged += UpdateDownloadSummary;
        dm.Items.CollectionChanged += (_, _) => UpdateDownloadSummary();
        dm.ItemCompleted += OnItemCompleted;
        dm.ItemFailed += OnItemFailed;
        AppServices.Tools.Changed += () => Dispatcher.BeginInvoke(UpdateToolState);
        ConfigureCookieExport();

        Loaded += OnLoaded;
        Activated += OnActivated;
        SourceInitialized += (_, _) =>
        {
            if (AppServices.Settings.WindowMaximized) WindowState = WindowState.Maximized;
        };
        Drop += OnDrop;
        DragOver += OnDragOver;
        UpdateAddressPlaceholder();
    }

    // ───────────── 시작 ─────────────

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            int interrupted = AppServices.Downloads.LoadHistory();
            UpdateDownloadSummary();
            // 목록은 YouTube 화면을 덮으므로, 보여 줄 것이 없으면 펼치지 않고 시작한다
            SetPanelVisible(AppServices.Settings.DownloadPanelVisible && AppServices.Downloads.Items.Count > 0, save: false);
            _ = InitializeWebViewAsync();

            if (App.PreviousSession is { UncleanExit: true } prev)
            {
                ShowInfo(L.T("지난번에 프로그램이 정상적으로 종료되지 않았습니다. 오류 보고서와 로그가 저장되어 있습니다."), InfoKind.Warning,
                    L.T("보고서 보기"), () => Shell.OpenFolder(prev.CrashReport != null ? Path.GetDirectoryName(prev.CrashReport)! : AppPaths.LogsDir),
                    key: "unclean");
            }
            if (interrupted > 0)
            {
                ShowInfo(L.F("끝나지 않은 다운로드가 {0}개 있습니다. 이어서 받을 수 있습니다.", interrupted), InfoKind.Info,
                    L.T("모두 이어받기"), () =>
                    {
                        if (!AppServices.Tools.IsReady && !EnsureToolsReady()) return;
                        AppServices.Downloads.ResumeInterrupted();
                        SetPanelVisible(true);
                    },
                    L.T("목록 보기"), () => SetPanelVisible(true), key: "interrupted");
            }

            _toolsCheckTask = CheckToolsAsync();
            await _toolsCheckTask;

            if (_startupUrl != null) HandleAddressInput(_startupUrl);
            ScheduleBackgroundMaintenance();
            _updateTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("시작 처리 중 오류", ex);
        }
    }

    private async Task CheckToolsAsync()
    {
        try
        {
            await AppServices.Tools.RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Error("구성 요소 확인 실패", ex);
        }
        _toolsChecked = true;
        if (!AppServices.Tools.IsReady) ShowSetupWindow();
        UpdateToolState();
    }

    private void UpdateToolState()
    {
        var t = AppServices.Tools;
        if (!_toolsChecked) return;
        if (!t.IsReady)
        {
            var missing = string.Join(", ", t.GetMissing().Select(ToolManager.DisplayName));
            ShowInfo(L.F("다운로드에 필요한 구성 요소({0})가 설치되어 있지 않습니다.", missing), InfoKind.Warning,
                L.T("설치하기"), ShowSetupWindow, key: "tools", replace: _currentInfo?.Key == "tools");
        }
        else if (_currentInfo?.Key == "tools")
        {
            CloseInfo();
        }
    }

    private void ScheduleBackgroundMaintenance()
    {
        var dm = AppServices.Downloads;
        var folders = dm.Items.Select(i => i.Record.TargetFolder).Append(AppServices.Settings.DownloadFolder)
            .Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var keep = dm.Items.Where(i => i.Record.StagingDir != null && i.Status != DownloadStatus.Completed && i.Status != DownloadStatus.Cancelled)
            .Select(i => i.Record.StagingDir!).ToList();
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            Maintenance.RunStartupCleanup(AppServices.Tools, folders, keep);
        });
    }

    // ───────────── 내장 브라우저 ─────────────

    private async Task InitializeWebViewAsync()
    {
        if (Interlocked.Exchange(ref _initializingWebView, 1) == 1) return;
        WebView2? wv = null;
        try
        {
            ShowPlaceholder(L.T("YouTube 화면을 준비하는 중…"));
            var s = AppServices.Settings;
            if (_env == null)
            {
                var args = new List<string>();
                if (!s.HardwareAcceleration) args.Add("--disable-gpu");
                var options = new CoreWebView2EnvironmentOptions(string.Join(" ", args), L.Culture.Name);
                _env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDir, options);
                Log.Info($"WebView2 런타임 {_env.BrowserVersionString} (하드웨어 가속 {(s.HardwareAcceleration ? "켬" : "끔")})");
            }

            wv = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 15, 15, 15),
            };
            BrowserHost.Children.Add(wv);
            // 새 브라우저 창은 맨 위에 만들어지므로, 떠 있는 것들을 다시 그 위로 올린다
            InfoLayer.BringToTop();
            ListLayer.BringToTop();
            await wv.EnsureCoreWebView2Async(_env);
            _webView = wv;
            await ConfigureCoreAsync(wv.CoreWebView2);
            wv.ZoomFactor = s.ZoomFactor;
            wv.ZoomFactorChanged += (_, _) =>
            {
                if (_webView != null) AppServices.Settings.ZoomFactor = _webView.ZoomFactor;
            };
            BrowserPlaceholder.Visibility = Visibility.Collapsed;
            await ApplyYouTubeCountryAsync(wv.CoreWebView2);

            var target = _pendingNavigation ?? (string.IsNullOrEmpty(_currentUrl) ? HomeUrl : _currentUrl);
            _pendingNavigation = null;
            wv.CoreWebView2.Navigate(target);
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            Log.Error("WebView2 런타임이 없습니다.", ex);
            RemoveWebView(wv);
            ShowPlaceholder(L.T("이 PC에 Microsoft Edge WebView2 런타임이 없어 YouTube 화면을 표시할 수 없습니다.\n") +
                            L.T("런타임을 설치한 뒤 다시 실행하세요. 링크를 주소창에 붙여 넣어 다운로드하는 기능은 그대로 쓸 수 있습니다."),
                L.T("WebView2 런타임 내려받기(Microsoft)"), () => Shell.OpenUrl("https://go.microsoft.com/fwlink/p/?LinkId=2124703"));
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 초기화 실패", ex);
            RemoveWebView(wv);
            _env = null;
            var inUse = ex is COMException { HResult: unchecked((int)0x8007139F) } || ex.HResult == unchecked((int)0x8007139F);
            ShowPlaceholder(inUse
                    ? L.T("내장 브라우저 데이터가 아직 사용 중입니다(이전 실행이 끝나는 중일 수 있음). 잠시 후 다시 시도하세요.")
                    : L.F("YouTube 화면을 준비하지 못했습니다.\n{0}", ex.Message),
                L.T("다시 시도"), () => _ = InitializeWebViewAsync());
        }
        finally
        {
            Interlocked.Exchange(ref _initializingWebView, 0);
        }
    }

    /// <summary>YouTube 국가(PREF 쿠키의 gl)를 Windows 국가 설정에 맞춘다. 사용자가 YouTube에서 고른 위치는 그대로 둔다.</summary>
    private static async Task ApplyYouTubeCountryAsync(CoreWebView2 core)
    {
        try
        {
            var country = YouTubeLocale.WindowsCountry();
            if (country == null) return;
            var cookies = await core.CookieManager.GetCookiesAsync(YouTubeLocale.CookieUrl);
            var pref = cookies.Where(c => c.Name == YouTubeLocale.PrefCookieName)
                .OrderByDescending(c => string.Equals(c.Domain, YouTubeLocale.CookieDomain, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            var settings = AppServices.Settings;
            var value = YouTubeLocale.DecidePref(pref?.Value, country, settings.YouTubeCountryApplied);
            if (value == null) return;

            var cookie = pref ?? core.CookieManager.CreateCookie(YouTubeLocale.PrefCookieName, value, YouTubeLocale.CookieDomain, "/");
            cookie.Value = value;
            cookie.IsSecure = true;
            cookie.Expires = DateTime.Now.AddYears(1);
            core.CookieManager.AddOrUpdateCookie(cookie);
            settings.YouTubeCountryApplied = country;
            AppServices.SaveSettings();
            Log.Info($"YouTube 국가를 {country}(으)로 설정했습니다.");
        }
        catch (Exception ex)
        {
            Log.Warn("YouTube 국가 설정 실패: " + ex.Message);
        }
    }

    private async Task ConfigureCoreAsync(CoreWebView2 core)
    {
        var st = core.Settings;
        st.AreDevToolsEnabled = AppServices.Settings.VerboseLogging;
        st.IsStatusBarEnabled = false;
        st.AreBrowserAcceleratorKeysEnabled = false; // 인쇄·저장 단축키 등 차단, 필요한 키는 앱이 처리
        st.IsZoomControlEnabled = true;
        st.AreDefaultContextMenusEnabled = true;
        st.IsBuiltInErrorPageEnabled = true;
        try { st.IsReputationCheckingRequired = false; } catch (Exception ex) { Log.Debug("평판 검사 설정 불가: " + ex.Message); }
        try { core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark; } catch (Exception ex) { Log.Debug("색 구성 설정 불가: " + ex.Message); }

        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.SourceChanged += OnSourceChanged;
        core.HistoryChanged += (_, _) => UpdateNavButtons();
        core.DocumentTitleChanged += (_, _) => UpdateTitle();
        core.NewWindowRequested += OnNewWindowRequested;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.PermissionRequested += OnPermissionRequested;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; Log.Info("내장 브라우저의 파일 다운로드 요청을 막았습니다."); };
        core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
        core.ProcessFailed += OnProcessFailed;

        await ApplyCodecScriptAsync(core, AppServices.Settings.PlaybackCodec);
    }

    private async Task ApplyCodecScriptAsync(CoreWebView2 core, PlaybackCodecMode mode)
    {
        if (_codecScriptId != null)
        {
            core.RemoveScriptToExecuteOnDocumentCreated(_codecScriptId);
            _codecScriptId = null;
        }
        var script = BrowserScripts.CodecFilter(mode);
        if (script != null) _codecScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        Log.Info($"재생 코덱 제한: {mode}");
    }

    private void RemoveWebView(WebView2? wv)
    {
        if (wv == null) return;
        try
        {
            BrowserHost.Children.Remove(wv);
            wv.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("WebView 정리 오류", ex);
        }
        if (ReferenceEquals(_webView, wv))
        {
            _webView = null;
            _codecScriptId = null;
        }
    }

    private void ShowPlaceholder(string text, string? buttonText = null, Action? action = null)
    {
        PlaceholderText.Text = text;
        _placeholderAction = action;
        PlaceholderButton.Content = buttonText;
        PlaceholderButton.Visibility = buttonText != null ? Visibility.Visible : Visibility.Collapsed;
        BrowserPlaceholder.Visibility = Visibility.Visible;
    }

    private void PlaceholderButton_Click(object sender, RoutedEventArgs e) => _placeholderAction?.Invoke();

    internal static bool IsAllowedHost(string host)
    {
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        foreach (var s in AllowedHostSuffixes)
            if (host == s || host.EndsWith("." + s, StringComparison.Ordinal)) return true;
        // 로그인 시 국가별 Google 도메인(accounts.google.co.jp 등)
        return Regex.IsMatch(host, @"(^|\.)google\.(com?\.)?[a-z]{2,3}$");
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "about" or "data" or "blob") return;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            e.Cancel = true;
            Log.Info($"허용하지 않는 주소 형식 차단: {uri.Scheme}:");
            return;
        }
        if (IsAllowedHost(uri.Host))
        {
            SetLoading(true);
            return;
        }

        // YouTube 밖의 사이트는 기본 브라우저로(사용자가 누른 링크만)
        e.Cancel = true;
        if ((e.IsUserInitiated || e.IsRedirected) && DateTime.UtcNow - _lastExternalOpen > TimeSpan.FromSeconds(2))
        {
            _lastExternalOpen = DateTime.UtcNow;
            Log.Info($"외부 링크를 기본 브라우저로 엽니다: {uri.Host}");
            Shell.OpenUrl(uri.AbsoluteUri);
            SetStatus(L.F("외부 링크를 기본 브라우저로 열었습니다: {0}", uri.Host));
        }
        else
        {
            Log.Info($"외부 사이트 자동 이동을 막았습니다: {uri.Host}");
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        SetLoading(false);
        UpdateNavButtons();
        if (e.IsSuccess) return;
        var status = e.WebErrorStatus;
        if (status is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted) return;
        Log.Warn($"페이지 불러오기 실패: {status} ({e.HttpStatusCode}) {_currentUrl}");
        var text = status switch
        {
            CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.HostNameNotResolved or
                CoreWebView2WebErrorStatus.Disconnected or CoreWebView2WebErrorStatus.ConnectionReset or
                CoreWebView2WebErrorStatus.Timeout => L.T("페이지를 불러오지 못했습니다. 인터넷 연결을 확인하세요."),
            CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired or
                CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or CoreWebView2WebErrorStatus.CertificateRevoked or
                CoreWebView2WebErrorStatus.CertificateIsInvalid => L.T("보안 인증서 오류로 페이지를 열 수 없습니다. PC의 날짜·시간이 맞는지 확인하세요."),
            _ => L.F("페이지를 불러오지 못했습니다({0}).", status),
        };
        ShowInfo(text, InfoKind.Warning, L.T("다시 시도"), Reload, key: "nav-error", replace: true);
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        var src = _webView?.CoreWebView2?.Source ?? "";
        if (string.IsNullOrEmpty(src) || src == "about:blank") return;
        _currentUrl = src;
        _currentLink = YouTubeUrl.TryParse(src, out var link) && link.Kind != LinkKind.None ? link : null;
        DownloadButton.IsEnabled = _currentLink != null;
        DownloadButton.ToolTip = _currentLink?.Kind == LinkKind.Playlist ? L.T("이 재생목록 다운로드 (Ctrl+D)") : L.T("지금 보는 영상 다운로드 (Ctrl+D)");
        if (!AddressBox.IsKeyboardFocusWithin) SetAddressText(DisplayUrl(src));
        if (_currentInfo?.Key == "nav-error") CloseInfo();
        UpdateNavButtons();
        UpdateTitle();
    }

    /// <summary>검색 결과 페이지에서는 주소 대신 검색어를 보여준다.</summary>
    private static string DisplayUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && YouTubeUrl.IsYouTubeHost(uri.Host)
            && uri.AbsolutePath.Equals("/results", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in uri.Query.TrimStart('?').Split('&'))
            {
                if (part.StartsWith("search_query=", StringComparison.Ordinal))
                    return Uri.UnescapeDataString(part["search_query=".Length..].Replace('+', ' '));
            }
        }
        return url;
    }

    private void UpdateTitle()
    {
        var title = YouTubeUrl.CleanPageTitle(_webView?.CoreWebView2?.DocumentTitle);
        Title = title == null ? "Video Downloader" : $"{title} - Video Downloader";
    }

    private void UpdateNavButtons()
    {
        var core = _webView?.CoreWebView2;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
    }

    private void SetLoading(bool loading)
    {
        _isLoading = loading;
        ReloadButton.Content = loading ? "\uE711" : "\uE72C";
        ReloadButton.ToolTip = loading ? L.T("멈추기 (Esc)") : L.T("새로고침 (F5)");
        if (loading)
        {
            StatusText.Text = L.T("불러오는 중…");
        }
        else if (!_statusTimer.IsEnabled)
        {
            StatusText.Text = L.T("준비");
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
        if (IsAllowedHost(uri.Host))
        {
            Navigate(uri.AbsoluteUri);
        }
        else if (e.IsUserInitiated)
        {
            Log.Info($"새 창 요청을 기본 브라우저로 엽니다: {uri.Host}");
            Shell.OpenUrl(uri.AbsoluteUri);
        }
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            var items = e.MenuItems;
            bool devTools = AppServices.Settings.VerboseLogging;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var name = items[i].Name;
                if (RemovedMenuItems.Contains(name) && !(devTools && name == "inspectElement")) items.RemoveAt(i);
            }

            string? target = null;
            string label = L.T("이 영상 다운로드");
            var t = e.ContextMenuTarget;
            if (t.HasLinkUri && YouTubeUrl.TryParse(t.LinkUri, out var link) && link.Kind != LinkKind.None)
            {
                target = t.LinkUri;
                label = link.Kind == LinkKind.Playlist ? L.T("이 재생목록 다운로드") : L.T("이 영상 다운로드");
            }
            else if (!t.HasLinkUri && _currentLink != null)
            {
                target = _currentUrl;
                label = _currentLink.Kind == LinkKind.Playlist ? L.T("현재 재생목록 다운로드") : L.T("현재 영상 다운로드");
            }

            if (target != null && _env != null)
            {
                var item = _env.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
                var captured = target;
                // 메뉴 이벤트 안에서 모달 창을 열면 안 되므로 미룬다
                item.CustomItemSelected += (_, _) => Dispatcher.BeginInvoke(() => OpenDownloadDialog(captured));
                items.Insert(0, item);
                if (items.Count > 1)
                    items.Insert(1, _env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("오른쪽 클릭 메뉴 구성 오류", ex);
        }
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // 알림·위치·카메라 등은 필요 없음
        e.State = CoreWebView2PermissionState.Deny;
        Log.Debug($"권한 요청 거부: {e.PermissionKind} ({e.Uri})");
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Error($"WebView2 프로세스 오류: {e.ProcessFailedKind}, 이유={e.Reason}, 종료 코드={e.ExitCode}, {e.ProcessDescription}");
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                switch (e.ProcessFailedKind)
                {
                    case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                        await RecreateWebViewAsync();
                        break;
                    case CoreWebView2ProcessFailedKind.RenderProcessExited:
                        CountRenderFailure();
                        ShowInfo(L.T("페이지가 비정상 종료되어 다시 불러왔습니다."), InfoKind.Warning, key: "render", replace: true, autoHide: TimeSpan.FromSeconds(10));
                        _webView?.CoreWebView2?.Reload();
                        break;
                    case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                        ShowInfo(L.T("페이지가 응답하지 않습니다."), InfoKind.Warning, L.T("새로고침"), Reload, key: "render", replace: true);
                        break;
                    case CoreWebView2ProcessFailedKind.GpuProcessExited:
                        CountRenderFailure();
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("WebView2 복구 실패", ex);
            }
        });
    }

    private void CountRenderFailure()
    {
        var now = DateTime.UtcNow;
        _renderFailures.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
        _renderFailures.Add(now);
        if (_renderFailures.Count >= 3) SuggestDisableHardwareAcceleration();
    }

    private void SuggestDisableHardwareAcceleration()
    {
        if (_hwSuggestionShown || !AppServices.Settings.HardwareAcceleration) return;
        _hwSuggestionShown = true;
        ShowInfo(L.T("화면 표시 오류가 반복되고 있습니다. 그래픽 드라이버 문제일 수 있어 하드웨어 가속을 끄면 안정될 수 있습니다."), InfoKind.Warning,
            L.T("가속 끄고 다시 시작"), () =>
            {
                AppServices.Settings.HardwareAcceleration = false;
                AppServices.SaveSettings();
                App.Restart();
            }, key: "hw", replace: true);
    }

    private async Task RecreateWebViewAsync()
    {
        var now = DateTime.UtcNow;
        _browserFailures.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
        _browserFailures.Add(now);
        RemoveWebView(_webView);
        _env = null;
        if (_browserFailures.Count >= 3)
        {
            ShowPlaceholder(L.T("내장 브라우저가 반복해서 종료되었습니다. 잠시 후 다시 시도하거나, 설정에서 하드웨어 가속을 꺼 보세요."),
                L.T("다시 시도"), () => _ = InitializeWebViewAsync());
            SuggestDisableHardwareAcceleration();
            return;
        }
        ShowInfo(L.T("내장 브라우저가 종료되어 다시 시작했습니다."), InfoKind.Warning, key: "browser", replace: true, autoHide: TimeSpan.FromSeconds(10));
        await Task.Delay(500);
        await InitializeWebViewAsync();
    }

    private void Navigate(string url)
    {
        var core = _webView?.CoreWebView2;
        if (core == null)
        {
            _pendingNavigation = url;
            _currentUrl = url;
            return;
        }
        try
        {
            core.Navigate(url);
        }
        catch (Exception ex)
        {
            Log.Warn($"이동 실패: {url}", ex);
        }
    }

    private void Reload()
    {
        try { _webView?.CoreWebView2?.Reload(); }
        catch (Exception ex) { Log.Warn("새로고침 실패", ex); }
    }

    private void FocusBrowser()
    {
        if (_webView != null) _webView.Focus();
    }

    // ───────────── 전체 화면 ─────────────

    private void SetFullScreen(bool on)
    {
        if (on == _isFullScreen) return;
        _isFullScreen = on;
        _floatInFullScreen = false;
        UpdateFloatArea();
        if (on)
        {
            _fsPrevState = WindowState;
            _fsPrevStyle = WindowStyle;
            _fsPrevResize = ResizeMode;
            ToolbarBorder.Visibility = Visibility.Collapsed;
            StatusBarBorder.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = _fsPrevStyle;
            ResizeMode = _fsPrevResize;
            WindowState = _fsPrevState;
            ToolbarBorder.Visibility = Visibility.Visible;
            StatusBarBorder.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// YouTube 화면 위에 떠 있는 것들(목록·알림)을 보일지 정한다. 전체 화면에서는 목록을 불러냈을 때만,
    /// 최소화한 동안에는 보이지 않는 진행 막대 등을 그리지 않도록 숨긴다.
    /// </summary>
    private void UpdateFloatArea()
        => FloatArea.Visibility = WindowState != WindowState.Minimized && (!_isFullScreen || _floatInFullScreen)
            ? Visibility.Visible
            : Visibility.Collapsed;

    // ───────────── 저사양: 최소화 시 메모리 절약 ─────────────

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized) _restoreState = WindowState;
        UpdateFloatArea();
        var core = _webView?.CoreWebView2;
        if (core == null || !AppServices.Settings.SaveMemoryWhenMinimized) return;
        try
        {
            if (WindowState == WindowState.Minimized)
            {
                _webView!.Visibility = Visibility.Hidden;
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                if (!core.IsDocumentPlayingAudio) _ = TrySuspendAsync(core);
            }
            else if (_webView!.Visibility != Visibility.Visible)
            {
                _webView.Visibility = Visibility.Visible;
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("메모리 절약 전환 오류: " + ex.Message);
        }
    }

    private static async Task TrySuspendAsync(CoreWebView2 core)
    {
        try
        {
            var ok = await core.TrySuspendAsync();
            Log.Debug($"최소화: 내장 브라우저 일시 중단 {(ok ? "성공" : "안 됨")}");
        }
        catch (Exception ex)
        {
            Log.Debug("일시 중단 실패: " + ex.Message);
        }
    }

    // ───────────── 주소창 ─────────────

    private void SetAddressText(string text)
    {
        AddressBox.Text = text;
        UpdateAddressPlaceholder();
    }

    private void UpdateAddressPlaceholder()
        => AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateAddressPlaceholder();

    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressBox.SelectAll();

    private void AddressBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            AddressBox.Focus();
            e.Handled = true;
        }
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            HandleAddressInput(AddressBox.Text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SetAddressText(DisplayUrl(_currentUrl));
            FocusBrowser();
        }
    }

    private void Go_Click(object sender, RoutedEventArgs e) => HandleAddressInput(AddressBox.Text);

    private void FocusAddress()
    {
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    /// <summary>
    /// 주소창 입력 처리: YouTube 주소 → 열기 / 다른 사이트 주소 → 바로 다운로드 창 / 그 외 → YouTube 검색.
    /// </summary>
    private void HandleAddressInput(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0) return;

        if (YouTubeUrl.TryParse(text, out var link) && link.Kind != LinkKind.None)
        {
            Navigate(link.BrowseUrl);
            FocusBrowser();
            return;
        }

        var candidate = text;
        if (!candidate.Contains("://", StringComparison.Ordinal) && !candidate.Contains(' ', StringComparison.Ordinal) &&
            (candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || candidate.Contains("youtube.", StringComparison.OrdinalIgnoreCase)))
        {
            candidate = "https://" + candidate;
        }
        if (YouTubeUrl.TryGetHttpUrl(candidate, out var uri))
        {
            if (IsAllowedHost(uri.Host))
            {
                Navigate(uri.AbsoluteUri);
                FocusBrowser();
            }
            else
            {
                OpenDownloadDialog(uri.AbsoluteUri);
            }
            return;
        }

        Navigate(YouTubeUrl.SearchUrl(text));
        FocusBrowser();
    }

    /// <summary>두 번째 실행에서 넘어온 요청(창 앞으로 + 주소).</summary>
    public void HandleExternalActivation(string? url)
    {
        BringToFront();
        if (!string.IsNullOrWhiteSpace(url)) HandleAddressInput(url);
    }

    private void BringToFront()
    {
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = _restoreState;
            Show();
            Activate();
            Topmost = true;
            Topmost = false;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) NativeMethods.SetForegroundWindow(hwnd);
        }
        catch (Exception ex)
        {
            Log.Debug("창 활성화 실패: " + ex.Message);
        }
    }

    // ───────────── 도구 모음 ─────────────

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => GoForward();

    private void GoBack()
    {
        if (_webView?.CoreWebView2?.CanGoBack == true) _webView.CoreWebView2.GoBack();
    }

    private void GoForward()
    {
        if (_webView?.CoreWebView2?.CanGoForward == true) _webView.CoreWebView2.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            try { _webView?.CoreWebView2?.Stop(); } catch { }
            SetLoading(false);
        }
        else
        {
            Reload();
        }
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        Navigate(HomeUrl);
        FocusBrowser();
    }

    private void Download_Click(object? sender, RoutedEventArgs? e)
    {
        if (_currentLink is { } link)
        {
            var titleHint = YouTubeUrl.CleanPageTitle(_webView?.CoreWebView2?.DocumentTitle);
            OpenDownloadDialog(link.Kind == LinkKind.Playlist ? link.CanonicalPlaylistUrl! : _currentUrl, link.Kind == LinkKind.Video ? titleHint : null);
        }
        else
        {
            ShowInfo(L.T("다운로드할 영상을 먼저 여세요. 목록의 영상 링크를 오른쪽 클릭해 '이 영상 다운로드'를 고를 수도 있습니다."),
                InfoKind.Info, key: "no-video", replace: true, autoHide: TimeSpan.FromSeconds(10));
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    // ───────────── 다운로드 목록(YouTube 화면 위에 떠 있음) ─────────────

    private const double MinPanelHeight = 90;

    private double _resizeStartHeight;
    private double _resizeStartY;

    private void PanelNotch_Click(object sender, RoutedEventArgs e) => TogglePanel();

    private void TogglePanel()
    {
        bool show = !DownloadPanel.IsVisible;
        SetPanelVisible(show);
        if (!_isFullScreen) return;
        _floatInFullScreen = show;
        UpdateFloatArea();
    }

    private void SetPanelVisible(bool visible, bool save = true)
    {
        FitPanel();
        DownloadPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // 접혔을 때는 노치가 상태 표시줄의 윗선을 덮어 하나로 이어져 보이게 한다
        ListLayer.Margin = new Thickness(0, 0, 0, visible ? 0 : -1);
        // 펼쳐져 있으면 아래 화살표(접기), 접혀 있으면 위 화살표(펼치기)
        PanelNotchGlyph.Text = visible ? "\uE70D" : "\uE70E";
        PanelNotch.ToolTip = visible ? L.T("다운로드 목록 접기 (Ctrl+J)") : L.T("다운로드 목록 펼치기 (Ctrl+J)");
        if (save) AppServices.Settings.DownloadPanelVisible = visible;
    }

    /// <summary>저장된 높이로 맞춘다. 창이 작으면 목록 위로 YouTube 화면(과 알림)이 보일 만큼 줄인다.</summary>
    private void FitPanel() => SetPanelHeight(AppServices.Settings.DownloadPanelHeight);

    private void SetPanelHeight(double height)
    {
        double above = PanelNotch.Height + (InfoLayer.IsVisible ? InfoLayer.ActualHeight + InfoLayer.Margin.Bottom + 8 : 48);
        double max = BrowserHost.ActualHeight - DownloadPanel.Margin.Bottom - above;
        DownloadPanel.Height = Math.Round(Math.Clamp(height, MinPanelHeight, Math.Max(MinPanelHeight, max)));
    }

    /// <summary>창 크기가 바뀌거나 알림이 뜨고 사라질 때.</summary>
    private void Float_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && !PanelResizer.IsDragging) FitPanel();
    }

    private void PanelResizer_DragStarted(object sender, DragStartedEventArgs e)
    {
        _resizeStartHeight = DownloadPanel.ActualHeight;
        _resizeStartY = Mouse.GetPosition(BrowserHost).Y;
    }

    private void PanelResizer_DragDelta(object sender, DragDeltaEventArgs e)
        => SetPanelHeight(_resizeStartHeight + _resizeStartY - Mouse.GetPosition(BrowserHost).Y);

    private void PanelResizer_DragCompleted(object sender, DragCompletedEventArgs e)
        => AppServices.Settings.DownloadPanelHeight = DownloadPanel.Height;

    // ───────────── 키보드 ─────────────

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool handled = true;

        if ((mods == ModifierKeys.Control && key == Key.L) || (mods == ModifierKeys.None && key == Key.F6) || (mods == ModifierKeys.Alt && key == Key.D))
            FocusAddress();
        else if (mods == ModifierKeys.Control && key == Key.D)
            Download_Click(null, null);
        else if (mods == ModifierKeys.Control && key == Key.J)
            TogglePanel();
        else if ((mods == ModifierKeys.None && key == Key.F5) || (mods == ModifierKeys.Control && key == Key.R))
            Reload();
        else if ((mods == ModifierKeys.Alt && key == Key.Left) || key == Key.BrowserBack)
            GoBack();
        else if ((mods == ModifierKeys.Alt && key == Key.Right) || key == Key.BrowserForward)
            GoForward();
        else if (mods == ModifierKeys.Control && key == Key.OemComma)
            OpenSettings();
        else if (mods == ModifierKeys.Control && (key == Key.OemPlus || key == Key.Add))
            Zoom(0.1);
        else if (mods == ModifierKeys.Control && (key == Key.OemMinus || key == Key.Subtract))
            Zoom(-0.1);
        else if (mods == ModifierKeys.Control && (key == Key.D0 || key == Key.NumPad0))
            Zoom(0);
        else if (key == Key.Escape && _isFullScreen)
            _ = _webView?.CoreWebView2?.ExecuteScriptAsync(BrowserScripts.ExitFullscreen);
        else
            handled = false;

        if (handled) e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    private void Zoom(double delta)
    {
        if (_webView == null) return;
        var z = delta == 0 ? 1.0 : Math.Clamp(Math.Round((_webView.ZoomFactor + delta) * 10) / 10, 0.5, 3.0);
        _webView.ZoomFactor = z;
        SetStatus(L.F("확대/축소 {0}%", Math.Round(z * 100)), 3);
    }

    // ───────────── 클립보드·끌어 놓기 ─────────────

    private void OnActivated(object? sender, EventArgs e)
    {
        if (!AppServices.Settings.WatchClipboard || _dialogOpen || _isFullScreen || _closingStarted) return;
        string? text = null;
        try
        {
            if (Clipboard.ContainsText()) text = Clipboard.GetText();
        }
        catch (Exception ex)
        {
            // 다른 프로그램이 클립보드를 잡고 있는 경우 등
            Log.Debug("클립보드 읽기 실패: " + ex.Message);
            return;
        }
        if (text == null || text.Length > 10_000) return;
        var url = YouTubeUrl.FindFirstYouTubeUrl(text);
        if (url == null || url == _lastClipboardUrl) return;
        _lastClipboardUrl = url;
        if (!YouTubeUrl.TryParse(url, out var link) || link.Kind == LinkKind.None) return;
        if (_currentLink != null && _currentLink.VideoId == link.VideoId && _currentLink.PlaylistId == link.PlaylistId) return;

        var shown = url.Length > 70 ? url[..70] + "…" : url;
        ShowInfo(L.F("복사한 YouTube 링크: {0}", shown), InfoKind.Info,
            L.T("바로 다운로드"), () => OpenDownloadDialog(url),
            link.Kind == LinkKind.Playlist ? L.T("재생목록 열기") : L.T("재생하기"), () => { Navigate(link.BrowseUrl); FocusBrowser(); },
            autoHide: TimeSpan.FromSeconds(25), key: "clipboard", replace: _currentInfo?.Key == "clipboard");
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        try
        {
            var text = e.Data.GetData(DataFormats.UnicodeText) as string ?? e.Data.GetData(DataFormats.Text) as string;
            if (!string.IsNullOrWhiteSpace(text)) HandleAddressInput(text.Trim().Split('\n')[0]);
        }
        catch (Exception ex)
        {
            Log.Debug("끌어 놓기 처리 실패: " + ex.Message);
        }
    }

    // ───────────── 다운로드 창 ─────────────

    private async void OpenDownloadDialog(string url, string? titleHint = null)
    {
        if (_dialogOpen || _closingStarted) return;
        _dialogOpen = true;
        try
        {
            if (!_toolsChecked && _toolsCheckTask != null) await _toolsCheckTask;
            if (!EnsureToolsReady()) return;

            var dlg = new DownloadDialog(url, titleHint) { Owner = this };
            var ok = dlg.ShowDialog() == true;
            if (dlg.RequestedSettingsTab is { } tab)
            {
                OpenSettings(tab);
                return;
            }
            if (!ok || dlg.Requests.Count == 0) return;

            foreach (var r in dlg.Requests) AppServices.Downloads.Enqueue(r);
            SetPanelVisible(true);
            SetStatus(dlg.Requests.Count == 1
                ? L.F("다운로드 목록에 추가했습니다: {0}", dlg.Requests[0].Title)
                : dlg.Requests[0].Options.IsClip
                    ? L.F("구간 {0}개를 다운로드 목록에 추가했습니다.", dlg.Requests.Count)
                    : L.F("{0}개 영상을 다운로드 목록에 추가했습니다.", dlg.Requests.Count));
        }
        catch (Exception ex)
        {
            Log.Error("다운로드 창 오류", ex);
            ErrorDialog.ShowException(this, ex, null);
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private bool EnsureToolsReady()
    {
        var t = AppServices.Tools;
        if (t.IsReady) return true;
        ShowSetupWindow();
        return t.YtDlp.IsInstalled && t.Ffmpeg.IsInstalled;
    }

    private void ShowSetupWindow()
    {
        if (OwnedWindows.OfType<SetupWindow>().Any()) return;
        var w = new SetupWindow { Owner = this };
        w.ShowDialog();
        UpdateToolState();
    }

    private void OpenSettings(SettingsTab tab = SettingsTab.Download)
    {
        if (OwnedWindows.OfType<SettingsWindow>().Any()) return;
        var old = AppServices.Settings;
        var w = new SettingsWindow(old.Clone(), tab) { Owner = this };
        if (w.ShowDialog() != true || w.Result == null) return;
        var neu = w.Result;
        // 창 상태 등 설정 창에서 다루지 않는 값은 현재 값 유지
        neu.WindowLeft = old.WindowLeft;
        neu.WindowTop = old.WindowTop;
        neu.WindowWidth = old.WindowWidth;
        neu.WindowHeight = old.WindowHeight;
        neu.WindowMaximized = old.WindowMaximized;
        neu.DownloadPanelHeight = old.DownloadPanelHeight;
        neu.DownloadPanelVisible = old.DownloadPanelVisible;
        neu.ZoomFactor = old.ZoomFactor;
        neu.LastUpdateCheckUtc = old.LastUpdateCheckUtc;
        AppServices.ReplaceSettings(neu);
        _ = ApplySettingsChangesAsync(old, neu);
    }

    private async Task ApplySettingsChangesAsync(AppSettings old, AppSettings neu)
    {
        try
        {
            if (old.Cookies != neu.Cookies) ConfigureCookieExport();
            var core = _webView?.CoreWebView2;
            if (core != null)
            {
                core.Settings.AreDevToolsEnabled = neu.VerboseLogging;
                if (old.PlaybackCodec != neu.PlaybackCodec)
                {
                    await ApplyCodecScriptAsync(core, neu.PlaybackCodec);
                    core.Reload();
                }
            }
            if (L.Resolve(neu.Language) != L.Current)
            {
                // 표시 언어는 시작할 때 정해지므로 바로 다시 시작한다(받는 중이면 종료 확인을 거침).
                App.Restart();
                return;
            }
            if (old.HardwareAcceleration != neu.HardwareAcceleration)
            {
                ShowInfo(L.T("하드웨어 가속 설정은 프로그램을 다시 시작하면 적용됩니다."), InfoKind.Info,
                    L.T("지금 다시 시작"), App.Restart, key: "restart", replace: true);
            }
            SetStatus(L.T("설정을 저장했습니다."));
        }
        catch (Exception ex)
        {
            Log.Error("설정 적용 오류", ex);
        }
    }

    // ───────────── 로그인 쿠키(내장 브라우저 → yt-dlp) ─────────────

    /// <summary>설정이 '내장 화면의 로그인 사용'이면 정보 조회·다운로드 때 쿠키를 임시 파일로 넘기게 한다.</summary>
    private void ConfigureCookieExport()
    {
        Func<CancellationToken, Task<string?>>? exporter =
            AppServices.Settings.Cookies == CookieSource.WebView ? ExportWebViewCookiesAsync : null;
        AppServices.Info.CookieExporter = exporter;
        AppServices.Downloads.CookieExporter = exporter;
        Log.Info($"로그인 쿠키 사용: {AppServices.Settings.Cookies}");
    }

    /// <summary>
    /// 작업 스레드에서 호출됨 → UI 스레드에서 WebView2 쿠키를 읽어 Netscape 형식 임시 파일로 쓴다.
    /// 파일은 호출한 쪽(Core)이 작업이 끝나면 즉시 지운다. 브라우저가 준비되지 않았으면 null(쿠키 없이 진행).
    /// </summary>
    private Task<string?> ExportWebViewCookiesAsync(CancellationToken ct)
    {
        if (Dispatcher.HasShutdownStarted) return Task.FromResult<string?>(null);
        return Dispatcher.InvokeAsync(() => ExportCookiesOnUiAsync(ct)).Task.Unwrap();
    }

    private async Task<string?> ExportCookiesOnUiAsync(CancellationToken ct)
    {
        var core = _webView?.CoreWebView2;
        if (core == null)
        {
            Log.Warn("내장 브라우저가 준비되지 않아 로그인 쿠키 없이 진행합니다.");
            return null;
        }
        var cookies = new List<CookieData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var uri in CookieHelper.Domains)
        {
            ct.ThrowIfCancellationRequested();
            List<CoreWebView2Cookie> list;
            try
            {
                list = await core.CookieManager.GetCookiesAsync(uri);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
            {
                Log.Warn($"쿠키를 읽지 못했습니다({uri})", ex);
                continue;
            }
            foreach (var c in list)
            {
                if (!CookieHelper.IsRelevantDomain(c.Domain)) continue;
                if (!seen.Add(c.Domain + "\t" + c.Path + "\t" + c.Name)) continue;
                DateTime? expires = c.IsSession ? null : c.Expires.ToUniversalTime();
                cookies.Add(new CookieData(c.Domain, c.Path, c.IsSecure, c.IsHttpOnly, expires, c.Name, c.Value));
            }
        }
        if (cookies.Count == 0)
        {
            Log.Info("내보낼 YouTube 쿠키가 없습니다(로그인하지 않음).");
            return null;
        }
        bool loggedIn = cookies.Any(c => c.Name is "SAPISID" or "__Secure-3PAPISID" or "LOGIN_INFO");
        Log.Debug($"WebView 쿠키 {cookies.Count}개 내보냄(로그인 {(loggedIn ? "됨" : "안 됨")})");
        var dir = AppPaths.TempDir;
        return await Task.Run(() => CookieHelper.WriteNetscapeFile(cookies, dir), ct);
    }

    // ───────────── 다운로드 목록 ─────────────

    private void UpdateDownloadSummary()
    {
        var dm = AppServices.Downloads;
        int active = dm.ActiveCount, queued = 0, failed = 0, completed = 0;
        foreach (var i in dm.Items)
        {
            switch (i.Status)
            {
                case DownloadStatus.Queued: queued++; break;
                case DownloadStatus.Failed:
                case DownloadStatus.Interrupted: failed++; break;
                case DownloadStatus.Completed: completed++; break;
            }
        }
        int pending = active + queued;
        PanelBadge.Text = pending.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PanelBadge.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;

        var parts = new List<string>();
        if (active > 0) parts.Add(L.F("받는 중 {0}", active));
        if (queued > 0) parts.Add(L.F("대기 {0}", queued));
        if (failed > 0) parts.Add(L.F("실패·중단 {0}", failed));
        if (completed > 0) parts.Add(L.F("완료 {0}", completed));
        PanelSummary.Text = string.Join(" · ", parts);
        RetryAllButton.Visibility = failed > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearFinishedButton.IsEnabled = dm.Items.Any(i => i.Status is DownloadStatus.Completed or DownloadStatus.Cancelled);
        EmptyListText.Visibility = dm.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusRight.Text = pending > 0 ? L.F("다운로드 중 {0} · 대기 {1}", active, queued) : "";

        if (active > 0)
        {
            if (!_taskbarTimer.IsEnabled) _taskbarTimer.Start();
            UpdateTaskbarProgress();
        }
        else
        {
            _taskbarTimer.Stop();
            TaskbarInfo.ProgressState = TaskbarItemProgressState.None;
        }
    }

    private void UpdateTaskbarProgress()
    {
        double sum = 0;
        int n = 0;
        bool processingOnly = true;
        foreach (var i in AppServices.Downloads.Items)
        {
            if (!i.IsActive) continue;
            sum += i.Progress;
            n++;
            if (i.Status != DownloadStatus.Processing) processingOnly = false;
        }
        if (n == 0)
        {
            TaskbarInfo.ProgressState = TaskbarItemProgressState.None;
            return;
        }
        TaskbarInfo.ProgressState = processingOnly ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.Normal;
        TaskbarInfo.ProgressValue = Math.Clamp(sum / n / 100.0, 0, 1);
    }

    private void OnItemCompleted(DownloadItem item)
    {
        SetStatus(L.F("다운로드 완료: {0}", item.Title), 15);
        if (DownloadPanel.Visibility != Visibility.Visible)
        {
            ShowInfo(L.F("다운로드 완료: {0}", item.Title), InfoKind.Success,
                L.T("재생"), () => OpenItemFile(item), L.T("폴더 열기"), () => ShowItemInFolder(item),
                autoHide: TimeSpan.FromSeconds(15), key: "completed", replace: _currentInfo?.Key == "completed");
        }
        if (!IsActive) NativeMethods.FlashTaskbar(new WindowInteropHelper(this).Handle);
    }

    private void OnItemFailed(DownloadItem item)
    {
        SetStatus(L.F("다운로드 실패: {0}", item.Title), 15);
        switch (item.ErrorHint)
        {
            case ErrorHint.UpdateYtDlp:
                ShowInfo(L.F("다운로드 실패: {0}", item.ErrorMessage), InfoKind.Error,
                    L.T("yt-dlp 업데이트 후 다시 시도"), () => _ = UpdateYtDlpAsync(item),
                    L.T("자세히"), () => ShowItemError(item), key: "failed", replace: true);
                break;
            case ErrorHint.InstallTools:
                ShowInfo(L.F("다운로드 실패: {0}", item.ErrorMessage), InfoKind.Error, L.T("구성 요소 설치"), ShowSetupWindow, key: "failed", replace: true);
                break;
            default:
                if (DownloadPanel.Visibility != Visibility.Visible)
                    ShowInfo(L.F("다운로드 실패: {0}", item.Title), InfoKind.Error, L.T("자세히"), () => ShowItemError(item), key: "failed", replace: true);
                break;
        }
        if (!IsActive) NativeMethods.FlashTaskbar(new WindowInteropHelper(this).Handle);
    }

    private static DownloadItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;

    private void ItemOpen_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) OpenItemFile(i);
    }

    private void ItemFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) ShowItemInFolder(i);
    }

    private void ItemError_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) ShowItemError(i);
    }

    private void ItemRetry_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) RetryItem(i);
    }

    private void ItemCancel_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) AppServices.Downloads.Cancel(i);
    }

    private void ItemRemove_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) AppServices.Downloads.Remove(i);
    }

    private void RetryItem(DownloadItem item)
    {
        if (!AppServices.Tools.IsReady && !EnsureToolsReady()) return;
        AppServices.Downloads.Retry(item);
    }

    private void OpenItemFile(DownloadItem item)
    {
        if (item.FilePath == null || !File.Exists(item.FilePath))
        {
            ShowInfo(L.T("파일을 찾을 수 없습니다. 이동되었거나 삭제되었을 수 있습니다."), InfoKind.Warning, key: "file", replace: true, autoHide: TimeSpan.FromSeconds(10));
            return;
        }
        if (!Shell.OpenFile(item.FilePath))
            ShowInfo(L.T("이 파일을 열 수 있는 프로그램이 없습니다."), InfoKind.Warning, key: "file", replace: true, autoHide: TimeSpan.FromSeconds(10));
    }

    private void ShowItemInFolder(DownloadItem item)
    {
        if (item.FilePath != null) Shell.ShowInFolder(item.FilePath);
        else Shell.OpenFolder(item.Record.TargetFolder);
    }

    private void ShowItemError(DownloadItem item)
    {
        var act = ErrorDialog.ShowDownloadError(this, item.Title, item.ErrorMessage ?? L.T("알 수 없는 오류"), item.ErrorDetail, item.ErrorHint);
        if (!act) return;
        switch (item.ErrorHint)
        {
            case ErrorHint.UpdateYtDlp:
                _ = UpdateYtDlpAsync(item);
                break;
            case ErrorHint.InstallTools:
                ShowSetupWindow();
                if (AppServices.Tools.IsReady) RetryItem(item);
                break;
            case ErrorHint.UseCookies:
                OpenSettings(SettingsTab.Advanced);
                break;
            case ErrorHint.DiskFull:
            case ErrorHint.PathProblem:
                OpenSettings(SettingsTab.Download);
                break;
            case ErrorHint.ChangeFormat:
                AppServices.Downloads.Remove(item);
                OpenDownloadDialog(item.Record.Url);
                break;
            default:
                RetryItem(item);
                break;
        }
    }

    private async Task UpdateYtDlpAsync(DownloadItem? retryItem)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            SetStatus(L.T("yt-dlp 새 버전 확인 중…"), 60);
            var info = await AppServices.Tools.CheckUpdateAsync(ToolKind.YtDlp, CancellationToken.None);
            if (info.UpdateAvailable)
            {
                var progress = new Progress<ToolProgress>(p =>
                    SetStatus($"yt-dlp {info.LatestVersion}: {p.Stage}{(p.Fraction is { } f ? $" {f:P0}" : "")}", 60));
                await AppServices.Tools.InstallAsync(ToolKind.YtDlp, progress, CancellationToken.None);
                AppServices.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
                AppServices.SaveSettings();
                ShowInfo(L.F("yt-dlp를 {0} 버전으로 업데이트했습니다.", info.LatestVersion), InfoKind.Success, key: "update", replace: true, autoHide: TimeSpan.FromSeconds(10));
            }
            else
            {
                ShowInfo(L.F("yt-dlp가 이미 최신 버전입니다({0}).", info.CurrentVersion), InfoKind.Info, key: "update", replace: true, autoHide: TimeSpan.FromSeconds(10));
            }
            if (retryItem != null && retryItem.CanRetry) RetryItem(retryItem);
        }
        catch (Exception ex)
        {
            Log.Error("yt-dlp 업데이트 실패", ex);
            ShowInfo(L.T("yt-dlp 업데이트 실패: ") + ex.Message, InfoKind.Error, L.T("다시 시도"), () => _ = UpdateYtDlpAsync(retryItem), key: "update", replace: true);
        }
        finally
        {
            _updating = false;
        }
    }

    private async void UpdateTimer_Tick(object? sender, EventArgs e)
    {
        _updateTimer.Interval = TimeSpan.FromMinutes(30);
        var st = AppServices.Settings;
        if (!st.AutoUpdateYtDlp || _updating || _closingStarted) return;
        if (DateTime.UtcNow < _nextUpdateAttemptUtc || DateTime.UtcNow - st.LastUpdateCheckUtc < TimeSpan.FromHours(20)) return;
        if (AppServices.Tools.YtDlp.Origin != ToolOrigin.Managed) return;
        if (AppServices.Downloads.IsBusy || AppServices.Tools.HasActiveLeases) return;

        _updating = true;
        try
        {
            var updated = await AppServices.Tools.TryAutoUpdateYtDlpAsync(() => true, CancellationToken.None);
            AppServices.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            AppServices.SaveSettings();
            if (updated != null) SetStatus(L.F("yt-dlp를 {0} 버전으로 자동 업데이트했습니다.", updated), 15);
        }
        catch (Exception ex)
        {
            Log.Warn("yt-dlp 자동 업데이트 실패(2시간 뒤 다시 시도)", ex);
            _nextUpdateAttemptUtc = DateTime.UtcNow.AddHours(2);
        }
        finally
        {
            _updating = false;
        }
    }

    private void RetryAll_Click(object sender, RoutedEventArgs e)
    {
        if (!AppServices.Tools.IsReady && !EnsureToolsReady()) return;
        AppServices.Downloads.RetryAllFailed();
    }

    private void ClearFinished_Click(object sender, RoutedEventArgs e) => AppServices.Downloads.ClearFinished();

    private void OpenDownloadFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!Shell.OpenFolder(AppServices.Settings.DownloadFolder))
            ShowInfo(L.T("저장 폴더를 열 수 없습니다: ") + AppServices.Settings.DownloadFolder, InfoKind.Warning, key: "folder", replace: true);
    }

    private List<DownloadItem> SelectedItems() => DownloadList.SelectedItems.OfType<DownloadItem>().ToList();

    private void DownloadList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            foreach (var i in SelectedItems().Where(i => i.CanRemove)) AppServices.Downloads.Remove(i);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SelectedItems() is [{ IsCompleted: true } single])
        {
            OpenItemFile(single);
            e.Handled = true;
        }
    }

    private void DownloadList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(DownloadList, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: DownloadItem item })
        {
            if (item.IsCompleted) OpenItemFile(item);
            else if (item.IsFailed) ShowItemError(item);
        }
    }

    private void DownloadList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var sel = SelectedItems();
        if (sel.Count == 0)
        {
            e.Handled = true;
            return;
        }
        var one = sel.Count == 1 ? sel[0] : null;
        MenuOpenFile.IsEnabled = one?.IsCompleted == true;
        MenuShowInFolder.IsEnabled = one != null;
        MenuOpenPage.IsEnabled = one != null;
        MenuCopyLink.IsEnabled = sel.Count > 0;
        MenuRetry.IsEnabled = sel.Any(i => i.CanRetry);
        MenuCancel.IsEnabled = sel.Any(i => i.CanCancel);
        MenuErrorInfo.IsEnabled = one?.IsFailed == true;
        MenuRemove.IsEnabled = sel.Any(i => i.CanRemove);
        MenuDeleteFile.IsEnabled = sel.Any(i => i.IsCompleted && i.FilePath != null);
    }

    private void MenuOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItems() is [var i]) OpenItemFile(i);
    }

    private void MenuShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItems() is [var i]) ShowItemInFolder(i);
    }

    private void MenuOpenPage_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItems() is not [var i]) return;
        var url = i.Record.Url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsAllowedHost(uri.Host))
        {
            Navigate(url);
            FocusBrowser();
        }
        else
        {
            Shell.OpenUrl(url);
        }
    }

    private void MenuCopyLink_Click(object sender, RoutedEventArgs e)
    {
        var text = string.Join(Environment.NewLine, SelectedItems().Select(i => i.Record.Url));
        try
        {
            Clipboard.SetText(text);
            _lastClipboardUrl = YouTubeUrl.FindFirstYouTubeUrl(text); // 방금 복사한 링크로 알림이 뜨지 않게
            SetStatus(L.T("링크를 복사했습니다."), 4);
        }
        catch (Exception ex)
        {
            Log.Warn("클립보드 복사 실패", ex);
        }
    }

    private void MenuRetry_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in SelectedItems().Where(i => i.CanRetry)) RetryItem(i);
    }

    private void MenuCancel_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in SelectedItems().Where(i => i.CanCancel)) AppServices.Downloads.Cancel(i);
    }

    private void MenuErrorInfo_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItems() is [var i]) ShowItemError(i);
    }

    private void MenuRemove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in SelectedItems().Where(i => i.CanRemove)) AppServices.Downloads.Remove(i);
    }

    private void MenuDeleteFile_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedItems().Where(i => i.IsCompleted && i.FilePath != null).ToList();
        if (targets.Count == 0) return;
        var msg = targets.Count == 1
            ? L.F("이 파일을 휴지통으로 옮기고 목록에서 지울까요?\n\n{0}", targets[0].FilePath)
            : L.F("선택한 파일 {0}개를 휴지통으로 옮기고 목록에서 지울까요?", targets.Count);
        if (!ErrorDialog.Confirm(this, L.T("파일 삭제"), msg, L.T("휴지통으로 옮기기"), defaultYes: false)) return;
        int failed = 0;
        foreach (var i in targets)
        {
            var path = i.FilePath!;
            bool ok = !File.Exists(path) || NativeMethods.MoveToRecycleBin(path);
            if (ok)
            {
                Log.Info($"파일을 휴지통으로 옮김: {path}");
                AppServices.Downloads.Remove(i);
            }
            else
            {
                failed++;
                Log.Warn($"휴지통으로 옮기기 실패: {path}");
            }
        }
        if (failed > 0) ShowInfo(L.F("파일 {0}개를 삭제하지 못했습니다. 다른 프로그램에서 사용 중인지 확인하세요.", failed), InfoKind.Warning, key: "delete", replace: true);
    }

    // ───────────── 알림 줄·상태 표시줄 ─────────────

    private void ShowInfo(string text, InfoKind kind = InfoKind.Info, string? action1 = null, Action? onAction1 = null,
        string? action2 = null, Action? onAction2 = null, TimeSpan? autoHide = null, string? key = null, bool replace = false)
    {
        var msg = new InfoMessage(text, kind, action1, onAction1, action2, onAction2, autoHide, key);
        if (key != null) _infoQueue.RemoveAll(m => m.Key == key);
        if (_currentInfo == null || replace || (key != null && _currentInfo.Key == key))
        {
            DisplayInfo(msg);
            return;
        }
        _infoQueue.Add(msg);
    }

    private void DisplayInfo(InfoMessage m)
    {
        _currentInfo = m;
        _infoTimer.Stop();
        InfoBarText.Text = m.Text;
        // 알림 줄 바탕은 늘 같은 검은 면, 종류는 아이콘 색으로만 구분
        var (fg, icon) = m.Kind switch
        {
            InfoKind.Success => ("SystemFillColorSuccessBrush", "\uE73E"),
            InfoKind.Warning => ("SystemFillColorCautionBrush", "\uE7BA"),
            InfoKind.Error => ("SystemFillColorCriticalBrush", "\uE783"),
            _ => ("TextFillColorPrimaryBrush", "\uE946"),
        };
        InfoBarIcon.SetResourceReference(TextBlock.ForegroundProperty, fg);
        InfoBarIcon.Text = icon;
        InfoBarAction1.Content = m.Action1;
        InfoBarAction1.Visibility = m.Action1 != null ? Visibility.Visible : Visibility.Collapsed;
        InfoBarAction2.Content = m.Action2;
        InfoBarAction2.Visibility = m.Action2 != null ? Visibility.Visible : Visibility.Collapsed;
        InfoLayer.Visibility = Visibility.Visible;
        if (m.AutoHide is { } t)
        {
            _infoTimer.Interval = t;
            _infoTimer.Start();
        }
    }

    private void CloseInfo()
    {
        _infoTimer.Stop();
        _currentInfo = null;
        InfoLayer.Visibility = Visibility.Collapsed;
        if (_infoQueue.Count > 0)
        {
            var next = _infoQueue[0];
            _infoQueue.RemoveAt(0);
            DisplayInfo(next);
        }
    }

    private void InfoBarClose_Click(object sender, RoutedEventArgs e) => CloseInfo();

    private void InfoBarAction1_Click(object sender, RoutedEventArgs e)
    {
        var act = _currentInfo?.OnAction1;
        CloseInfo();
        RunInfoAction(act);
    }

    private void InfoBarAction2_Click(object sender, RoutedEventArgs e)
    {
        var act = _currentInfo?.OnAction2;
        CloseInfo();
        RunInfoAction(act);
    }

    private static void RunInfoAction(Action? act)
    {
        try { act?.Invoke(); }
        catch (Exception ex) { Log.Error("알림 동작 오류", ex); }
    }

    private void SetStatus(string text, int seconds = 8)
    {
        StatusText.Text = text;
        _statusTimer.Stop();
        _statusTimer.Interval = TimeSpan.FromSeconds(seconds);
        _statusTimer.Start();
    }

    // ───────────── 창 위치·종료 ─────────────

    private void RestorePlacement()
    {
        var s = AppServices.Settings;
        Width = s.WindowWidth;
        Height = s.WindowHeight;
        if (s.WindowLeft is { } l && s.WindowTop is { } t && IsOnScreen(l, t, Width, Height))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private static bool IsOnScreen(double left, double top, double width, double height)
    {
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vr = vl + SystemParameters.VirtualScreenWidth;
        var vb = vt + SystemParameters.VirtualScreenHeight;
        // 제목 표시줄 일부가 화면 안에 있어야 함
        return left + width > vl + 50 && left < vr - 50 && top >= vt - 10 && top < vb - 50;
    }

    private void SavePlacement()
    {
        var s = AppServices.Settings;
        if (_isFullScreen)
        {
            s.WindowMaximized = _fsPrevState == WindowState.Maximized;
            return;
        }
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
        {
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized
                            || (WindowState == WindowState.Minimized && _restoreState == WindowState.Maximized);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_readyToClose)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        if (_closingStarted) return;

        var dm = AppServices.Downloads;
        int pending = dm.ActiveCount + dm.QueuedCount;
        if (pending > 0)
        {
            if (!ErrorDialog.Confirm(this, L.T("다운로드가 진행 중입니다"),
                    L.F("진행 중이거나 대기 중인 다운로드가 {0}개 있습니다.\n종료하면 중단되며, 다음에 실행하면 받던 곳부터 이어받을 수 있습니다.", pending),
                    L.T("종료"), L.T("계속 받기"), defaultYes: false))
            {
                App.CancelRestart();
                return;
            }
        }

        _closingStarted = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = L.T("종료하는 중…");
            _updateTimer.Stop();
            _taskbarTimer.Stop();
            SavePlacement();
            AppServices.SaveSettings();
            await dm.ShutdownAsync(TimeSpan.FromSeconds(6));
        }
        catch (Exception ex)
        {
            Log.Error("종료 준비 중 오류", ex);
        }
        finally
        {
            try { RemoveWebView(_webView); } catch { }
            _readyToClose = true;
            // 받는 중인 항목이 없으면 위 await가 동기로 끝나 아직 OnClosing 안에 있다.
            // 여기서 Close()를 부르면 WPF가 예외를 던지고 창이 닫히지 않으므로 다음 메시지 처리 때 닫는다.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Close));
        }
    }
}
