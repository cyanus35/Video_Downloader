using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using YTDownloader.Core;

namespace YTDownloader;

public enum ToolRowState { Ready, Pending, Working, Done, Failed }

/// <summary>구성 요소 한 줄의 표시 상태(설치 창·설정 창에서 사용).</summary>
public sealed class ToolRow : ObservableObject
{
    private ToolRowState _state;
    private string _statusText = "";
    private string? _errorText;
    private string _description;
    private string _actionText = L.T("설치");
    private double _progress;
    private bool _isIndeterminate;
    private string _lastStage = "";
    private long _lastTick;
    private long _rateBytes = -1;
    private long _rateTick;
    private double _rate;

    public ToolRow(ToolKind kind, string description)
    {
        Kind = kind;
        Name = ToolManager.DisplayName(kind);
        _description = description;
    }

    public ToolKind Kind { get; }
    public string Name { get; }

    public string Description
    {
        get => _description;
        set => Set(ref _description, value);
    }

    /// <summary>설정 창의 설치 단추 글자("설치" / "다시 설치").</summary>
    public string ActionText
    {
        get => _actionText;
        set => Set(ref _actionText, value);
    }

    public ToolRowState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(ShowProgress));
            OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => _state != ToolRowState.Working;

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string? ErrorText
    {
        get => _errorText;
        private set => Set(ref _errorText, value);
    }

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => Set(ref _isIndeterminate, value);
    }

    public bool ShowProgress => _state == ToolRowState.Working;

    public void SetReady(string text) => Apply(ToolRowState.Ready, text, null);
    public void SetPending(string? text = null) => Apply(ToolRowState.Pending, text ?? L.T("설치 필요"), null);
    public void SetDone(string text) => Apply(ToolRowState.Done, text, null);
    public void SetFailed(string error) => Apply(ToolRowState.Failed, L.T("실패"), error);

    public void SetWorking(string text)
    {
        Apply(ToolRowState.Working, text, null);
        Progress = 0;
        IsIndeterminate = true;
        _lastStage = "";
        _rateBytes = -1;
        _rate = 0;
    }

    private void Apply(ToolRowState state, string text, string? error)
    {
        State = state;
        StatusText = text;
        ErrorText = error;
        IsIndeterminate = false;
    }

    /// <summary>설치 진행률 반영(UI 스레드). 단계가 같으면 0.25초에 한 번만 갱신.</summary>
    public void Report(ToolProgress p)
    {
        if (_state != ToolRowState.Working || p.Stage == L.T("완료")) return;
        long now = Environment.TickCount64;
        if (p.Stage == _lastStage && now - _lastTick < 250) return;
        _lastStage = p.Stage;
        _lastTick = now;
        if (p.Fraction is { } f)
        {
            IsIndeterminate = false;
            Progress = f * 100;
            StatusText = p.Total is > 0
                ? $"{p.Stage} {Fmt.Bytes(p.Done)} / {Fmt.Bytes(p.Total)}{RateText(p, now)}"
                : $"{p.Stage} {f:P0}";
        }
        else
        {
            IsIndeterminate = true;
            StatusText = p.Stage + "…";
        }
    }

    /// <summary>내려받는 속도(지수 평균). 느리거나 멈춘 것을 사용자가 알아볼 수 있게 한다.</summary>
    private string RateText(ToolProgress p, long now)
    {
        if (p.Done is not { } done) return "";
        if (_rateBytes >= 0 && done >= _rateBytes && now - _rateTick >= 200)
        {
            double inst = (done - _rateBytes) * 1000.0 / (now - _rateTick);
            _rate = _rate <= 0 ? inst : _rate * 0.7 + inst * 0.3;
            _rateBytes = done;
            _rateTick = now;
        }
        else if (_rateBytes < 0 || done < _rateBytes)
        {
            _rateBytes = done;
            _rateTick = now;
        }
        return _rate > 0 ? " · " + Fmt.Speed(_rate) : "";
    }

    /// <summary>설치 오류를 사용자에게 보여줄 문장으로.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests }
            => L.T("GitHub 요청 한도를 넘었습니다. 잠시(최대 1시간) 후 다시 시도하세요."),
        HttpRequestException { StatusCode: { } code } => L.F("서버 오류(HTTP {0})로 내려받지 못했습니다. 잠시 후 다시 시도하세요.", (int)code),
        HttpRequestException => L.T("인터넷에 연결할 수 없습니다. 연결 상태와 방화벽·프록시 설정을 확인하세요."),
        OperationCanceledException or TimeoutException => L.T("응답이 없어 중단했습니다. 인터넷 연결을 확인한 뒤 다시 시도하세요."),
        IOException io when YtDlpErrors.IsDiskFull(io) => L.T("디스크 공간이 부족합니다. 공간을 확보한 뒤 다시 시도하세요."),
        UnauthorizedAccessException => L.T("설치 폴더에 쓸 수 없습니다. 백신 프로그램의 폴더 보호(랜섬웨어 보호) 기능을 확인하세요."),
        _ => ex.Message,
    };

    public static string SizeHint(ToolKind kind) => kind switch
    {
        ToolKind.YtDlp => L.T(" · 약 25MB"),
        ToolKind.Ffmpeg => L.T(" · 약 90MB"),
        _ => L.T(" · 약 45MB"),
    };
}

/// <summary>처음 실행 등 필요한 구성 요소(yt-dlp, FFmpeg, Deno)가 없을 때 설치하는 창.</summary>
public partial class SetupWindow : Window
{
    private readonly ObservableCollection<ToolRow> _rows = new();
    private CancellationTokenSource? _cts;
    private bool _installing;
    private bool _closing;

    public SetupWindow()
    {
        InitializeComponent();
        TitleBar.Attach(this);
        ToolList.ItemsSource = _rows;
        LocationText.Text = L.T("설치 위치: ") + AppServices.Tools.ToolsDirectory;
        BuildRows();
        Closing += OnClosing;
    }

    private void BuildRows()
    {
        var t = AppServices.Tools;
        foreach (var kind in new[] { ToolKind.YtDlp, ToolKind.Ffmpeg, ToolKind.Deno })
        {
            var info = t.Get(kind);
            var row = new ToolRow(kind, ToolManager.Description(kind) + ToolRow.SizeHint(kind));
            if (info.IsInstalled) row.SetReady(L.F("설치됨 · {0}", info.Version));
            else if (kind == ToolKind.Deno && t.NodePath != null) row.SetReady(L.F("Node.js {0} 사용", t.NodeVersion));
            else row.SetPending();
            _rows.Add(row);
        }

        if (!_rows.Any(r => r.State == ToolRowState.Pending))
        {
            SummaryText.Text = L.T("모든 구성 요소가 준비되어 있습니다.");
            InstallButton.Visibility = Visibility.Collapsed;
            LaterButton.Content = L.T("닫기");
            LaterButton.IsDefault = true;
        }
        else
        {
            SummaryText.Text = L.T("[설치]를 누르면 필요한 구성 요소를 차례로 내려받습니다.");
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await InstallMissingAsync();
        }
        catch (Exception ex)
        {
            Log.Error("구성 요소 설치 처리 오류", ex);
            if (!_closing) ErrorDialog.ShowException(this, ex, null);
        }
    }

    private async Task InstallMissingAsync()
    {
        if (_installing) return;
        _installing = true;
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        InstallButton.IsEnabled = false;
        LaterButton.Content = L.T("취소");
        SummaryText.Text = L.T("설치하는 중입니다. 인터넷 속도에 따라 몇 분 걸릴 수 있습니다.");
        int failed = 0;
        try
        {
            foreach (var row in _rows.Where(r => r.State is ToolRowState.Pending or ToolRowState.Failed).ToList())
            {
                if (ct.IsCancellationRequested) return;
                row.SetWorking(L.T("준비 중…"));
                var progress = new Progress<ToolProgress>(row.Report);
                try
                {
                    await AppServices.Tools.InstallAsync(row.Kind, progress, ct);
                    row.SetDone(L.T("설치 완료 · ") + AppServices.Tools.Get(row.Kind).Version);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    row.SetPending(L.T("취소됨"));
                    return;
                }
                catch (Exception ex)
                {
                    failed++;
                    Log.Error($"{row.Name} 설치 실패", ex);
                    row.SetFailed(ToolRow.Describe(ex));
                }
            }
        }
        finally
        {
            _installing = false;
            _cts = null;
            cts.Dispose();
        }

        if (_closing) return;
        if (failed == 0)
        {
            SummaryText.Text = L.T("모든 구성 요소가 준비되었습니다. 이제 영상을 받을 수 있습니다.");
            await Task.Delay(900);
            if (!_closing && IsVisible) DialogResult = true;
        }
        else
        {
            SummaryText.Text = L.T("일부 구성 요소를 설치하지 못했습니다. 인터넷 연결과 백신 프로그램을 확인한 뒤 다시 시도하세요.");
            LaterButton.Content = L.T("나중에");
            InstallButton.Content = L.T("다시 시도");
            InstallButton.IsEnabled = true;
            InstallButton.Focus();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _closing = true;
        if (_installing)
        {
            Log.Info("구성 요소 설치를 사용자가 중단했습니다.");
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
