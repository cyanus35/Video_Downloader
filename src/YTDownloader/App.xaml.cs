using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using YTDownloader.Core;

namespace YTDownloader;

public partial class App : Application
{
    private SingleInstance? _single;
    private int _uiErrorCount;
    private DateTime _uiErrorWindowStart = DateTime.UtcNow;
    private DateTime _lastErrorDialog = DateTime.MinValue;
    private bool _fatalShown;

    public static PreviousSession? PreviousSession { get; private set; }

    /// <summary>
    /// 창을 만들기 전에 표시 언어에 맞춘다. WPF 언어 태그는 글꼴 대체와 줄바꿈에 쓰이고,
    /// 한자는 같은 글자라도 한국어·일본어·중국어 글꼴 모양이 달라 언어별 글꼴을 앞에 둔다(영상 제목용 한글 글꼴은 항상 포함).
    /// </summary>
    private void ApplyDisplayLanguage()
    {
        var tag = XmlLanguage.GetLanguage(L.Culture.IetfLanguageTag);
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(tag)); // Run 등 내용 요소는 부모에서 물려받는다
        Resources["UiFont"] = new FontFamily(L.Current switch
        {
            DisplayLanguage.Japanese => "Segoe UI, Yu Gothic UI, Meiryo UI, Malgun Gothic, Microsoft YaHei UI",
            DisplayLanguage.Chinese => "Segoe UI, Microsoft YaHei UI, Malgun Gothic, Yu Gothic UI",
            _ => "Segoe UI, Malgun Gothic, Yu Gothic UI, Microsoft YaHei UI",
        });
        Log.Info($"표시 언어: {L.Current} ({L.Culture.Name})");
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // 저사양: WPF 애니메이션 기본 60fps → 30fps (진행 표시줄 등 CPU 사용 감소)
        Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata { DefaultValue = 30 });

        AppPaths.Initialize();
        Log.Initialize(AppPaths.LogsDir);
        RegisterGlobalHandlers();
        Log.Info($"===== Video Downloader {SystemInfo.AppVersion} 시작 (pid {Environment.ProcessId}) =====");

        WaitForPreviousInstance(e.Args);
        var url = ParseUrlArgument(e.Args);
        _single = new SingleInstance();
        if (!_single.TryAcquire())
        {
            Log.Info("이미 실행 중 → 기존 창에 전달하고 종료");
            _single.SendToPrimary(url);
            _single = null;
            Log.Shutdown();
            Shutdown(0);
            return;
        }

        PreviousSession = SessionMarker.CheckAndCreate();
        if (PreviousSession.UncleanExit)
            Log.Warn($"지난 실행이 정상 종료되지 않았습니다(시작: {PreviousSession.StartedAt}).");

        AppServices.Initialize(new DispatcherSynchronizationContext(Dispatcher));
        ApplyDisplayLanguage();
        Log.Info(SystemInfo.GetSummary().Replace(Environment.NewLine, " | "));

        base.OnStartup(e);

        var main = new MainWindow(url);
        MainWindow = main;
        main.Show();

        _single.StartServer(msg => Dispatcher.BeginInvoke(() => main.HandleExternalActivation(msg)));
        SessionEnding += OnSessionEnding;
    }

    /// <summary>다시 시작한 경우: 이전 프로세스(내장 브라우저 포함)가 완전히 끝날 때까지 잠시 기다린다.</summary>
    private static void WaitForPreviousInstance(string[] args)
    {
        int i = Array.IndexOf(args, RestartWaitArg);
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.WaitForExit(15000)) Log.Warn($"이전 프로세스(pid {pid})가 아직 종료되지 않았습니다.");
        }
        catch (ArgumentException)
        {
            // 이미 종료됨
        }
        catch (Exception ex)
        {
            Log.Warn("이전 프로세스 대기 실패", ex);
        }
    }

    private const string RestartWaitArg = "--restart-wait";

    private static string? ParseUrlArgument(string[] args)
    {
        foreach (var a in args)
        {
            var t = a.Trim().Trim('"');
            if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return t;
            if (YouTubeUrl.TryParse(t, out var link) && link.Kind != LinkKind.None) return t;
        }
        return null;
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows 종료/로그오프: 기다릴 여유가 없으므로 즉시 중단·저장
        Log.Info($"Windows 세션 종료({e.ReasonSessionEnding}) → 다운로드 중단 및 저장");
        try { AppServices.Downloads.EmergencyShutdown(); } catch (Exception ex) { Log.Error("세션 종료 처리 오류", ex); }
        try { AppServices.SaveSettings(); } catch { }
        Log.Flush(1000);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_single != null)
            {
                Log.Info($"===== 종료 (코드 {e.ApplicationExitCode}) =====");
                _single.Dispose();
                SessionMarker.Remove();
                // 단일 실행 잠금을 푼 뒤에 새로 실행(새 실행은 이 프로세스가 끝날 때까지 기다림)
                if (_restartRequested) StartNewInstance();
            }
            AppServices.Downloads?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("종료 처리 오류", ex);
        }
        finally
        {
            Log.Shutdown();
        }
        base.OnExit(e);
    }

    // ───────────── 오류 추적 ─────────────

    private void RegisterGlobalHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString() ?? L.T("알 수 없는 오류"));
            Log.Fatal("처리되지 않은 예외(프로그램 종료)", ex);
            var report = CrashReporter.Write(ex, "AppDomain.UnhandledException", args.IsTerminating);
            Log.Flush();
            ShowFatal(ex, report);
        };

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("관찰되지 않은 작업 예외", args.Exception);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var ex = e.Exception;
        Log.Error("화면 스레드 예외", ex);

        // 치명적인 예외는 계속 실행하면 더 위험 → 보고서 남기고 종료
        if (ex is OutOfMemoryException or AccessViolationException or SEHException or InvalidProgramException)
        {
            var report = CrashReporter.Write(ex, "Dispatcher(fatal)", true);
            Log.Flush();
            ShowFatal(ex, report);
            e.Handled = true;
            Shutdown(1);
            return;
        }

        e.Handled = true;
        var now = DateTime.UtcNow;
        if (now - _uiErrorWindowStart > TimeSpan.FromSeconds(10))
        {
            _uiErrorWindowStart = now;
            _uiErrorCount = 0;
        }
        _uiErrorCount++;
        var path = CrashReporter.Write(ex, "Dispatcher", false);

        if (_uiErrorCount > 8)
        {
            // 같은 오류가 반복되는 무한 루프 방지
            Log.Fatal("화면 오류가 짧은 시간에 반복되어 프로그램을 종료합니다.");
            Log.Flush();
            ShowFatal(ex, path);
            Shutdown(2);
            return;
        }

        if (now - _lastErrorDialog > TimeSpan.FromSeconds(20))
        {
            _lastErrorDialog = now;
            try
            {
                ErrorDialog.ShowException(Current?.MainWindow, ex, path);
            }
            catch (Exception dialogEx)
            {
                Log.Error("오류 대화상자 표시 실패", dialogEx);
            }
        }
    }

    private void ShowFatal(Exception ex, string? reportPath)
    {
        if (_fatalShown) return;
        _fatalShown = true;
        try
        {
            var msg = L.T("예기치 않은 오류로 프로그램을 종료합니다.\n\n") + ex.Message +
                      (reportPath != null ? L.F("\n\n오류 보고서: {0}", reportPath) : "") +
                      L.T("\n\n다시 실행하면 중단된 다운로드를 이어받을 수 있습니다.");
            MessageBox.Show(msg, L.T("Video Downloader - 오류"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // 화면을 띄울 수 없는 상태
        }
    }

    private static bool _restartRequested;

    /// <summary>설정 변경(하드웨어 가속, 표시 언어 등) 적용을 위해 다시 시작. 창이 실제로 닫히면(종료 시) 새로 실행한다.</summary>
    public static void Restart()
    {
        Log.Info("다시 시작 요청");
        _restartRequested = true;
        Current?.MainWindow?.Close();
    }

    /// <summary>종료가 취소되면(다운로드 계속 받기) 다시 시작도 취소.</summary>
    public static void CancelRestart() => _restartRequested = false;

    private static void StartNewInstance()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return;
            Log.Info("다시 시작");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            psi.ArgumentList.Add(RestartWaitArg);
            psi.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log.Error("다시 시작 실패", ex);
        }
    }
}
