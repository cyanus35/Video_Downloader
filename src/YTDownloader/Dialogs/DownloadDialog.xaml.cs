using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>재생목록 항목 한 줄(선택 여부와 상태 표시).</summary>
public sealed class PlaylistEntryRow : ObservableObject
{
    private bool _isChecked;
    private string _stateText;

    public PlaylistEntryRow(int number, PlaylistEntry entry)
    {
        Number = number;
        Entry = entry;
        _isChecked = !entry.IsUnavailable;
        _stateText = BaseStateText();
    }

    public int Number { get; }
    public PlaylistEntry Entry { get; }
    public string Title => Entry.Title;
    public bool IsAvailable => !Entry.IsUnavailable;

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value && IsAvailable);
    }

    public string StateText
    {
        get => _stateText;
        private set => Set(ref _stateText, value);
    }

    /// <summary>같은 형식으로 이미 받았거나 받는 중.</summary>
    public bool IsDuplicate { get; private set; }

    public void SetDuplicate(string? label)
    {
        IsDuplicate = label != null;
        StateText = label ?? BaseStateText();
    }

    private string BaseStateText() => Entry.IsUnavailable ? L.T("볼 수 없음") : Fmt.Duration(Entry.Duration);
}

/// <summary>
/// 다운로드 창: 영상/재생목록 정보를 조회해 형식·화질·저장 위치를 고르고 다운로드 요청을 만든다.
/// 상태: 조회 중 → (영상 | 재생목록 | 오류 | 받을 수 없음)
/// </summary>
public partial class DownloadDialog : Window
{
    private enum Mode { Loading, Error, Blocked, Video, Playlist }

    private sealed record QualityItem(string Label, VideoOption? Option, int Resolution)
    {
        public override string ToString() => Label;
    }

    private sealed record BitrateItem(int Kbps)
    {
        public override string ToString() => Fmt.Kbps(Kbps);
    }

    private const long SpaceMargin = 50L * 1024 * 1024;

    private readonly string _url;
    private readonly string? _titleHint;
    private readonly YouTubeLink? _link;
    private readonly CancellationTokenSource _cts = new();
    private readonly DispatcherTimer _elapsedTimer;
    private readonly DispatcherTimer _folderTimer;
    private List<PlaylistEntryRow> _entries = new();
    private CancellationTokenSource? _loadCts;
    private DateTime _loadStartedUtc;
    private Mode _mode = Mode.Loading;
    private InfoResult? _videoResult;
    private InfoResult? _playlistResult;
    private ErrorInfo? _error;
    private IReadOnlyList<AudioTrack> _audioTracks = Array.Empty<AudioTrack>();
    private long? _freeSpace;
    private string? _freeSpaceFolder;
    private bool _populating;
    private ClipRanges? _ranges;
    private (ClipRange Range, double Start, double End) _shownRange;
    private TextBox? _editedClipBox;
    private string? _clipProblem;
    private bool _clipSync;
    private string _nameStem = "";
    private string _nameSuffix = "";
    private bool _busy;
    private bool _closed;

    public DownloadDialog(string url, string? titleHint)
    {
        InitializeComponent();
        TitleBar.Attach(this);
        _url = url.Trim();
        _titleHint = string.IsNullOrWhiteSpace(titleHint) ? null : titleHint.Trim();
        _link = YouTubeUrl.TryParse(_url, out var link) && link.Kind != LinkKind.None ? link : null;

        _elapsedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => UpdateLoadingText();
        _folderTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        _folderTimer.Tick += (_, _) =>
        {
            _folderTimer.Stop();
            RefreshFreeSpace();
        };

        var s = AppServices.Settings;
        _populating = true;
        foreach (var kbps in AppSettings.Mp3BitrateChoices) BitrateCombo.Items.Add(new BitrateItem(kbps));
        BitrateCombo.SelectedItem = BitrateCombo.Items.OfType<BitrateItem>().FirstOrDefault(b => b.Kbps == s.Mp3Bitrate) ?? BitrateCombo.Items[1];
        (s.DefaultKind switch { MediaKind.Mp3 => KindMp3, MediaKind.M4a => KindM4a, _ => KindVideo }).IsChecked = true;
        SubsCheck.IsChecked = s.DownloadSubtitles;
        AutoSubsCheck.IsChecked = s.IncludeAutoSubtitles;
        FolderBox.Text = s.DownloadFolder;
        _populating = false;

        SetHeader(_titleHint ?? InitialTitle(), "", _link?.ThumbnailUrl, null);
        if (_link is { Kind: LinkKind.Video, HasDownloadablePlaylist: true }) ScopePanel.Visibility = Visibility.Visible;

        Loaded += (_, _) =>
        {
            FitToWorkArea();
            RefreshFreeSpace();
            StartLoad(bypassCache: false);
        };
        SizeChanged += (_, _) => KeepOnScreen();
        // 처음 자리를 잡은 뒤에 사용자가 창을 옮기면, 내용이 늘어나도 그 자리를 지킨다
        ContentRendered += (_, _) => LocationChanged += (_, _) => { if (!_placing) _movedByUser = true; };
        Closed += OnClosed;
    }

    /// <summary>확인을 누르면 채워지는 다운로드 요청(재생목록이면 여러 개).</summary>
    public IReadOnlyList<DownloadRequest> Requests { get; private set; } = Array.Empty<DownloadRequest>();

    /// <summary>해결 버튼(쿠키 설정 등)으로 닫힌 경우 열어야 할 설정 탭.</summary>
    public SettingsTab? RequestedSettingsTab { get; private set; }

    private bool IsPlaylistScope => _link?.Kind == LinkKind.Playlist
                                    || (ScopePanel.Visibility == Visibility.Visible && ScopePlaylist.IsChecked == true);

    private string VideoUrl => _link?.Kind == LinkKind.Video ? _link.CanonicalVideoUrl! : _url;
    private string PlaylistUrl => _link?.CanonicalPlaylistUrl ?? _url;

    private MediaKind SelectedKind => KindMp3.IsChecked == true ? MediaKind.Mp3 : KindM4a.IsChecked == true ? MediaKind.M4a : MediaKind.Video;
    private int SelectedBitrate => (BitrateCombo.SelectedItem as BitrateItem)?.Kbps ?? AppServices.Settings.Mp3Bitrate;

    /// <summary>원본 트랙이면 null(기본 선택), 다른 언어면 언어 코드.</summary>
    private string? SelectedAudioLanguage
        => _mode == Mode.Video && _audioTracks.Count > 0 && AudioCombo.SelectedItem is AudioTrack t && !t.IsOriginal ? t.Language : null;

    private string InitialTitle()
    {
        if (_link?.Kind == LinkKind.Playlist) return L.T("YouTube 재생목록");
        if (_link != null) return L.T("YouTube 영상");
        return Uri.TryCreate(_url, UriKind.Absolute, out var u) ? u.Host : _url;
    }

    // ───────────── 정보 조회 ─────────────

    private async void StartLoad(bool bypassCache)
    {
        if (_closed) return;
        _loadCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _loadCts = cts;
        bool playlist = IsPlaylistScope;
        var url = playlist ? PlaylistUrl : VideoUrl;

        SetMode(Mode.Loading);
        _loadStartedUtc = DateTime.UtcNow;
        UpdateLoadingText();
        _elapsedTimer.Start();
        try
        {
            var result = await AppServices.Info.FetchAsync(url, cts.Token, bypassCache);
            if (cts != _loadCts || _closed) return;
            if (result.Playlist != null)
            {
                _playlistResult = result;
                ShowPlaylist();
            }
            else if (result.Video != null)
            {
                _videoResult = result;
                ShowVideo();
            }
            else
            {
                ShowError(new ErrorInfo(L.T("yt-dlp가 알 수 없는 형식의 정보를 돌려주었습니다. yt-dlp를 업데이트하세요."), ErrorHint.UpdateYtDlp));
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // 창을 닫았거나 다른 조회로 바뀜
        }
        catch (Exception ex)
        {
            if (cts != _loadCts || _closed) return;
            if (ex is not YtDlpException) Log.Error($"정보 조회 오류: {url}", ex);
            ShowError(YtDlpErrors.FromException(ex));
        }
        finally
        {
            if (cts == _loadCts) _elapsedTimer.Stop();
        }
    }

    private void UpdateLoadingText()
    {
        var sec = (int)Math.Max(0, (DateTime.UtcNow - _loadStartedUtc).TotalSeconds);
        var text = IsPlaylistScope ? L.F("재생목록 정보를 확인하는 중… {0}초", sec) : L.F("영상 정보를 확인하는 중… {0}초", sec);
        if (sec >= 15) text += L.T(" (느린 PC나 인터넷에서는 30초 이상 걸릴 수 있습니다)");
        LoadingText.Text = text;
    }

    private void SetMode(Mode mode)
    {
        _mode = mode;
        bool loading = mode == Mode.Loading;
        LoadingPanel.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        if (!loading) _elapsedTimer.Stop();
        ErrorPanel.Visibility = mode is Mode.Error or Mode.Blocked ? Visibility.Visible : Visibility.Collapsed;
        OptionsPanel.Visibility = mode is Mode.Video or Mode.Playlist ? Visibility.Visible : Visibility.Collapsed;
        PlaylistPanel.Visibility = mode == Mode.Playlist ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.IsEnabled = mode is Mode.Video or Mode.Playlist;
        DownloadButtonText.Text = L.T("다운로드");
    }

    private void SetHeader(string title, string subtitle, string? thumbnailUrl, double? duration)
    {
        TitleText.Text = title;
        TitleText.ToolTip = title;
        ChannelText.Text = subtitle;
        ChannelText.Visibility = subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Thumb.SetUrl(ThumbImage, thumbnailUrl);
        if (duration is > 0)
        {
            DurationText.Text = Fmt.Duration(duration);
            DurationBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DurationBadge.Visibility = Visibility.Collapsed;
        }
    }

    // ───────────── 영상 ─────────────

    private void ShowVideo()
    {
        var v = _videoResult!.Video!;
        var s = AppServices.Settings;
        SetHeader(v.Title, BuildVideoSubtitle(v), v.DisplayThumbnailUrl, v.Duration);

        if (v.IsLive)
        {
            ShowBlocked(L.T("지금 라이브 방송 중인 영상은 받을 수 없습니다. 방송이 끝나고 다시보기가 준비되면 다시 시도하세요."));
            return;
        }
        if (v.IsUpcoming)
        {
            ShowBlocked(L.T("아직 공개되지 않은 영상입니다(예정된 라이브 또는 최초 공개). 공개된 뒤 다시 시도하세요."));
            return;
        }
        if (v.Formats.Count > 0 && v.Formats.All(f => f.HasDrm))
        {
            ShowBlocked(L.T("DRM(저작권 보호)이 걸린 영상이라 받을 수 없습니다."));
            return;
        }

        _populating = true;
        try
        {
            var options = FormatSelector.GetVideoOptions(v, s.VideoCodec);
            _audioTracks = FormatSelector.GetAudioTracks(v);

            QualityCombo.Items.Clear();
            if (options.Count > 0)
            {
                foreach (var o in options) QualityCombo.Items.Add(new QualityItem(o.Label, o, o.Resolution));
                var def = FormatSelector.ChooseDefault(options, s.PreferredResolution);
                QualityCombo.SelectedItem = QualityCombo.Items.OfType<QualityItem>().FirstOrDefault(q => ReferenceEquals(q.Option, def))
                                            ?? QualityCombo.Items[0];
            }
            else
            {
                QualityCombo.Items.Add(new QualityItem(L.T("가장 좋은 화질 (자동 선택)"), null, 0));
                QualityCombo.SelectedIndex = 0;
            }

            AudioCombo.Items.Clear();
            foreach (var t in _audioTracks) AudioCombo.Items.Add(t);
            if (_audioTracks.Count > 0) AudioCombo.SelectedIndex = 0;

            // 오디오만 있는 출처(음원 사이트 등)면 동영상 선택 불가
            bool hasVideo = v.Formats.Count == 0 || v.Formats.Any(f => f.HasVideo && !f.HasDrm);
            KindVideo.IsEnabled = hasVideo;
            if (!hasVideo && KindVideo.IsChecked == true)
                (s.DefaultKind == MediaKind.M4a ? KindM4a : KindMp3).IsChecked = true;

            var manual = RealSubtitleLanguages(v.SubtitleLanguages);
            bool anySubs = manual.Count > 0 || v.AutoCaptionLanguages.Count > 0;
            SubsCheck.IsEnabled = anySubs;
            SubsCheck.IsChecked = anySubs && s.DownloadSubtitles;
            AutoSubsCheck.IsChecked = s.IncludeAutoSubtitles && v.AutoCaptionLanguages.Count > 0;
            SubsHint.Text = BuildSubsHint(v, manual, s);

            _nameStem = v.Title;
            _nameSuffix = "";
            FileNameBox.Text = v.Title;
            InitClip(v.Duration);
        }
        finally
        {
            _populating = false;
        }

        SetMode(Mode.Video);
        UpdateKindUi();
        Log.Debug($"다운로드 창: [{v.Id}] 화질 {QualityCombo.Items.Count}개, 오디오 트랙 {_audioTracks.Count}개, 자막 {v.SubtitleLanguages.Count}/{v.AutoCaptionLanguages.Count}");
    }

    private static List<string> RealSubtitleLanguages(IReadOnlyList<string> langs)
        => langs.Where(l => !l.Equals("live_chat", StringComparison.OrdinalIgnoreCase) && !l.Equals("rechat", StringComparison.OrdinalIgnoreCase)).ToList();

    private static string BuildSubsHint(VideoInfo v, List<string> manual, AppSettings s)
    {
        if (manual.Count == 0 && v.AutoCaptionLanguages.Count == 0) return L.T("이 영상에는 자막이 없습니다.");
        var wanted = s.EffectiveSubtitleLanguages.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder(L.T("받을 언어: ")).Append(string.Join(", ", wanted)).Append(L.T(" (설정에서 변경)"));
        if (manual.Count > 0)
        {
            var names = manual.Select(LanguageNames.Get).Distinct().ToList();
            sb.Append(L.T(" · 이 영상의 자막: ")).Append(string.Join(", ", names.Take(4)));
            if (names.Count > 4) sb.Append(L.F(" 외 {0}개", names.Count - 4));
        }
        bool match = manual.Any(l => wanted.Any(w => l.Equals(w, StringComparison.OrdinalIgnoreCase)
                                                    || l.StartsWith(w + "-", StringComparison.OrdinalIgnoreCase)));
        if (!match && v.AutoCaptionLanguages.Count > 0)
            sb.Append(L.T("\n설정한 언어로 올린 자막이 없습니다. '자동 생성 자막 포함'을 켜면 자동 번역 자막을 받을 수 있습니다."));
        return sb.ToString();
    }

    private static string BuildVideoSubtitle(VideoInfo v)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(v.Channel)) parts.Add(v.Channel);
        if (v.UploadDate != null && DateTime.TryParseExact(v.UploadDate, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            parts.Add(Fmt.Date(d));
        if (v.ViewCount is { } views && views >= 0) parts.Add(L.F("조회수 {0}회", Fmt.CompactCount(views)));
        return string.Join(" · ", parts);
    }

    private FormatPlan BuildVideoPlan()
    {
        var v = _videoResult!.Video!;
        var s = AppServices.Settings;
        var kind = SelectedKind;
        if (kind == MediaKind.Video)
        {
            var option = (QualityCombo.SelectedItem as QualityItem)?.Option;
            return option != null
                ? FormatSelector.PlanVideo(v, option, s.VideoCodec, SelectedAudioLanguage)
                : FormatSelector.GenericPlan(MediaKind.Video, s.PreferredResolution, s.VideoCodec, SelectedBitrate);
        }
        return FormatSelector.PlanAudio(v, kind, SelectedBitrate, SelectedAudioLanguage);
    }

    private string SourceAudioHint()
    {
        var v = _videoResult?.Video;
        if (v == null) return "";
        var a = FormatSelector.PickAudio(v, MediaKind.Mp3, SelectedAudioLanguage);
        if (a?.Abr is not > 0) return "";
        var abr = Math.Round(a.Abr.Value);
        return SelectedBitrate > abr + 8
            ? L.F("원본이 약 {0:0}kbps라 이보다 높여도 음질은 그대로이고 파일만 커집니다.", abr)
            : L.F("원본 오디오 약 {0:0}kbps", abr);
    }

    // ───────────── 구간 ─────────────

    private bool ClipAvailable => _mode == Mode.Video && _ranges != null;

    private bool SeveralRanges => _ranges?.Items.Count > 1;

    /// <summary>고른 구간들만 받을 때의 예상 크기.</summary>
    private long? ClipEstimate(long? full) => _ranges == null ? full : _ranges.Share(full, _ranges.TotalLength);

    private void InitClip(double? duration)
    {
        _ranges = duration is { } d && double.IsFinite(d) && d >= ClipRanges.MinLength * 2 ? new ClipRanges(d) : null;
        ClipBar.Ranges = _ranges;
        _clipProblem = null;
        if (_ranges == null) return;
        SyncClipBoxes();
        UpdateClipUi();
    }

    /// <summary>고른 구간의 시각을 칸에 보여 준다(칸에 있던 잘못된 값은 버린다).</summary>
    private void SyncClipBoxes()
    {
        var active = _ranges!.Active;
        _clipSync = true;
        try
        {
            ClipStartBox.Text = _ranges.TimeText(active.Start);
            ClipEndBox.Text = _ranges.TimeText(active.End);
        }
        finally
        {
            _clipSync = false;
        }
        _shownRange = (active, active.Start, active.End);
        _clipProblem = null;
        MarkClipBox(ClipStartBox, false);
        MarkClipBox(ClipEndBox, false);
    }

    /// <summary>
    /// 칸에 입력한 시각을 고른 구간에 넣는다. 넣을 수 없으면 방금 고친 칸에 표시하고 구간은 입력하기 전으로 둔다
    /// ("9:00"을 치는 동안의 "9"가 남지 않게).
    /// </summary>
    private void ReadClipBoxes()
    {
        var active = _ranges!.Active;
        bool startOk = TimeCode.TryParse(ClipStartBox.Text, out var start) && start < _ranges.Duration;
        bool endOk = TimeCode.TryParse(ClipEndBox.Text, out var end);
        _clipProblem = startOk && endOk ? null : L.T("시작과 끝 시각을 확인하세요.");
        if (_clipProblem == null && !_ranges.TrySet(active, start, end, out bool overlaps))
        {
            _clipProblem = overlaps ? L.T("다른 구간과 겹칩니다.") : L.T("시작과 끝 시각을 확인하세요.");
            if (_editedClipBox == ClipStartBox) startOk = false;
            else endOk = false;
        }
        if (_clipProblem != null) _ranges.TrySet(active, _shownRange.Start, _shownRange.End, out _);
        MarkClipBox(ClipStartBox, !startOk);
        MarkClipBox(ClipEndBox, !endOk);
    }

    private void UpdateClipUi()
    {
        var active = _ranges!.Active;
        bool whole = _ranges.IsWhole;
        ClipColorDot.Visibility = SeveralRanges ? Visibility.Visible : Visibility.Collapsed;
        ClipColorDot.Fill = RangeBar.BrushOf(active);
        ClipLengthText.Text = whole || _clipProblem != null ? "" : Fmt.Duration(active.Length);
        ClipResetButton.Visibility = whole && _clipProblem == null ? Visibility.Collapsed : Visibility.Visible;
        ClipAddButton.IsEnabled = _ranges.CanAdd;
        UpdateFileName(whole || SeveralRanges ? "" : _ranges.FileSuffix(active));
    }

    /// <summary>
    /// 파일 이름 끝의 구간 표시를 지금 구간에 맞춘다(구간이 여럿이면 파일마다 따로 붙으므로 뗀다).
    /// 직접 고친 이름은 구간 표시가 그대로 남아 있을 때만 그 부분을 바꾼다.
    /// </summary>
    private void UpdateFileName(string suffix)
    {
        var text = FileNameBox.Text;
        if (text != _nameStem + _nameSuffix)
        {
            if (_nameSuffix.Length == 0 || !text.EndsWith(_nameSuffix, StringComparison.Ordinal)) return;
            _nameStem = text[..^_nameSuffix.Length];
        }
        if (suffix == _nameSuffix) return;
        _nameSuffix = suffix;
        FileNameBox.Text = _nameStem + suffix;
    }

    private void MarkClipBox(TextBox box, bool invalid)
    {
        if (invalid) box.Foreground = (System.Windows.Media.Brush)FindResource("SystemFillColorCriticalBrush");
        else box.ClearValue(ForegroundProperty);
    }

    private void ClipBar_Changed(object? sender, EventArgs e)
    {
        if (!ClipAvailable) return;
        // 고치던 구간이 그대로면 입력하던 값을 버리지 않고 다시 본다(겹치던 구간을 지웠을 때)
        var active = _ranges!.Active;
        if (_clipProblem != null && _shownRange == (active, active.Start, active.End)) ApplyClipBoxes();
        else ShowRanges();
    }

    private void ClipBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_clipSync || _populating || !ClipAvailable) return;
        _editedClipBox = (TextBox)sender;
        ApplyClipBoxes();
    }

    private void ApplyClipBoxes()
    {
        ReadClipBoxes();
        ClipBar.Refresh();
        UpdateClipUi();
        UpdateSummary();
    }

    /// <summary>구간들이 바뀐 뒤 칸과 요약을 맞춘다.</summary>
    private void ShowRanges()
    {
        SyncClipBoxes();
        UpdateClipUi();
        UpdateSummary();
    }

    private void ClipBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_clipProblem == null && ClipAvailable) SyncClipBoxes();
    }

    private void ClipAdd_Click(object sender, RoutedEventArgs e)
    {
        if (!ClipAvailable || _ranges!.Add() == null) return;
        ClipBar.Refresh();
        ShowRanges();
    }

    private void ClipReset_Click(object sender, RoutedEventArgs e)
    {
        if (!ClipAvailable) return;
        _ranges!.Reset();
        ClipBar.Refresh();
        ShowRanges();
    }

    // ───────────── 재생목록 ─────────────

    private void ShowPlaylist()
    {
        var p = _playlistResult!.Playlist!;
        var s = AppServices.Settings;
        int unavailable = p.Entries.Count(e => e.IsUnavailable);
        SetHeader(p.Title, BuildPlaylistSubtitle(p), p.Entries.FirstOrDefault(e => !e.IsUnavailable)?.ThumbnailUrl, null);
        if (ScopePanel.Visibility == Visibility.Visible) ScopePlaylist.Content = L.F("재생목록 전체 ({0}개)", p.Entries.Count - unavailable);
        if (p.Entries.Count == 0 || unavailable == p.Entries.Count)
        {
            ShowBlocked(L.T("재생목록이 비어 있거나 볼 수 있는 영상이 없습니다."));
            return;
        }

        _populating = true;
        try
        {
            foreach (var r in _entries) r.PropertyChanged -= Entry_PropertyChanged;
            var rows = new List<PlaylistEntryRow>(p.Entries.Count);
            int n = 1;
            foreach (var e in p.Entries)
            {
                var row = new PlaylistEntryRow(n++, e);
                row.PropertyChanged += Entry_PropertyChanged;
                rows.Add(row);
            }
            _entries = rows;
            EntryList.ItemsSource = rows;

            QualityCombo.Items.Clear();
            foreach (var res in AppSettings.ResolutionChoices) QualityCombo.Items.Add(new QualityItem(ResolutionLabel(res), null, res));
            QualityCombo.SelectedItem = QualityCombo.Items.OfType<QualityItem>().FirstOrDefault(q => q.Resolution == s.PreferredResolution)
                                        ?? QualityCombo.Items[0];

            _audioTracks = Array.Empty<AudioTrack>();
            AudioCombo.Items.Clear();
            KindVideo.IsEnabled = true;
            SubsCheck.IsEnabled = true;
            SubsCheck.IsChecked = s.DownloadSubtitles;
            AutoSubsCheck.IsChecked = s.IncludeAutoSubtitles;
            SubsHint.Text = L.F("받을 언어: {0} (설정에서 변경) · 자막이 있는 영상만 넣습니다.", s.EffectiveSubtitleLanguages);
        }
        finally
        {
            _populating = false;
        }

        SetMode(Mode.Playlist);
        UpdateKindUi();
        UpdatePlaylistCount();
    }

    private static string BuildPlaylistSubtitle(PlaylistInfo p)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.Channel)) parts.Add(p.Channel);
        int unavailable = p.Entries.Count(e => e.IsUnavailable);
        parts.Add(unavailable > 0 ? L.F("영상 {0}개(볼 수 없는 영상 {1}개 별도)", p.Entries.Count - unavailable, unavailable) : L.F("영상 {0}개", p.Entries.Count));
        double total = p.Entries.Sum(e => e.Duration ?? 0);
        if (total > 0) parts.Add(L.T("총 ") + Fmt.Duration(total));
        return string.Join(" · ", parts);
    }

    private static string ResolutionLabel(int res)
    {
        if (res <= 0) return L.T("가장 좋은 화질");
        var tag = FormatSelector.ResolutionTag(res);
        return L.F("최대 {0}p", res.ToString(CultureInfo.InvariantCulture)) + (tag.Length > 0 ? $" ({tag})" : "");
    }

    private FormatPlan BuildPlaylistPlan()
    {
        var s = AppServices.Settings;
        int res = (QualityCombo.SelectedItem as QualityItem)?.Resolution ?? s.PreferredResolution;
        return FormatSelector.GenericPlan(SelectedKind, res, s.VideoCodec, SelectedBitrate);
    }

    private bool SkipDuplicates => SkipExistingCheck.Visibility == Visibility.Visible && SkipExistingCheck.IsChecked == true;

    private IEnumerable<PlaylistEntryRow> SelectedEntries()
    {
        bool skip = SkipDuplicates;
        return _entries.Where(r => r.IsChecked && r.IsAvailable && !(skip && r.IsDuplicate));
    }

    private void Entry_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_populating || e.PropertyName != nameof(PlaylistEntryRow.IsChecked)) return;
        UpdatePlaylistCount();
        UpdateSummary();
    }

    private void UpdatePlaylistCount()
    {
        int available = 0, chosen = 0, unavailable = 0;
        foreach (var r in _entries)
        {
            if (!r.IsAvailable)
            {
                unavailable++;
                continue;
            }
            available++;
            if (r.IsChecked) chosen++;
        }
        var text = L.F("영상 {0}개 중 {1}개 선택", available, chosen);
        if (unavailable > 0) text += L.F(" · 볼 수 없는 영상 {0}개 제외", unavailable);
        PlaylistCountText.Text = text;
    }

    /// <summary>현재 형식으로 이미 받았거나 받는 중인 항목 표시(건너뛰기 선택지).</summary>
    private void UpdateDuplicates()
    {
        var kind = SelectedKind;
        var pending = new HashSet<string>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in AppServices.Downloads.Items)
        {
            var id = i.Record.VideoId;
            if (id == null || i.Kind != kind) continue;
            if (i.CanCancel) pending.Add(id);
            else if (i.IsCompleted && i.FilePath != null && File.Exists(i.FilePath)) done.Add(id);
        }
        int count = 0;
        foreach (var r in _entries)
        {
            var id = r.Entry.Id;
            string? label = id == null ? null : pending.Contains(id) ? L.T("받는 중") : done.Contains(id) ? L.T("이미 받음") : null;
            r.SetDuplicate(label);
            if (label != null && r.IsAvailable) count++;
        }
        SkipExistingCheck.Content = L.F("이미 받았거나 받는 중인 영상 {0}개 건너뛰기", count);
        SkipExistingCheck.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetAllChecked(true);

    private void SelectNone_Click(object sender, RoutedEventArgs e) => SetAllChecked(false);

    private void SetAllChecked(bool value)
    {
        _populating = true;
        try
        {
            foreach (var r in _entries) r.IsChecked = value;
        }
        finally
        {
            _populating = false;
        }
        UpdatePlaylistCount();
        UpdateSummary();
    }

    private void EntryList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && EntryList.SelectedItem is PlaylistEntryRow r)
        {
            r.IsChecked = !r.IsChecked;
            e.Handled = true;
        }
    }

    // ───────────── 오류·받을 수 없음 ─────────────

    private void ShowError(ErrorInfo info)
    {
        _error = info;
        SetMode(Mode.Error);
        ErrorIcon.Text = "\uE783";
        ErrorIcon.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
        ErrorTitle.Text = IsPlaylistScope ? L.T("재생목록 정보를 가져오지 못했습니다") : L.T("영상 정보를 가져오지 못했습니다");
        var msg = info.Message;
        if (info.Hint == ErrorHint.UseCookies && AppServices.Settings.Cookies == CookieSource.WebView)
            msg += L.T("\n\n'로그인 쿠키 사용'은 이미 켜져 있습니다. 내장 화면 오른쪽 위에서 YouTube에 로그인되어 있는지 확인하세요.");
        ErrorMessage.Text = msg;
        ErrorStatus.Visibility = Visibility.Collapsed;

        var action = info.Hint switch
        {
            ErrorHint.UpdateYtDlp => L.T("yt-dlp 업데이트 후 다시 시도"),
            ErrorHint.InstallTools => L.T("구성 요소 설치"),
            ErrorHint.UseCookies => L.T("쿠키 설정 열기"),
            ErrorHint.DiskFull or ErrorHint.PathProblem => L.T("저장 폴더 설정 열기"),
            _ => null,
        };
        ErrorActionButton.Content = action;
        ErrorActionButton.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        ErrorActionButton.IsEnabled = ErrorRetryButton.IsEnabled = true;
        ErrorRetryButton.Content = L.T("다시 시도");
        ErrorRetryButton.Visibility = Visibility.Visible;
        ErrorDetailButton.Visibility = string.IsNullOrWhiteSpace(info.Detail) ? Visibility.Collapsed : Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => (action != null ? ErrorActionButton : ErrorRetryButton).Focus());
    }

    private void ShowBlocked(string message)
    {
        _error = new ErrorInfo(message, ErrorHint.None);
        SetMode(Mode.Blocked);
        ErrorIcon.Text = "\uE7BA";
        ErrorIcon.SetResourceReference(ForegroundProperty, "SystemFillColorCautionBrush");
        ErrorTitle.Text = L.T("받을 수 없습니다");
        ErrorMessage.Text = message;
        ErrorStatus.Visibility = Visibility.Collapsed;
        ErrorActionButton.Visibility = Visibility.Collapsed;
        ErrorDetailButton.Visibility = Visibility.Collapsed;
        ErrorRetryButton.Content = L.T("다시 확인");
        ErrorRetryButton.IsEnabled = true;
        ErrorRetryButton.Visibility = Visibility.Visible;
    }

    private async void ErrorAction_Click(object sender, RoutedEventArgs e)
    {
        if (_error == null || _busy) return;
        try
        {
            switch (_error.Hint)
            {
                case ErrorHint.UpdateYtDlp:
                    await UpdateYtDlpAndRetryAsync();
                    break;
                case ErrorHint.InstallTools:
                    new SetupWindow { Owner = this }.ShowDialog();
                    if (AppServices.Tools.YtDlp.IsInstalled) StartLoad(bypassCache: true);
                    break;
                case ErrorHint.UseCookies:
                    RequestedSettingsTab = SettingsTab.Advanced;
                    DialogResult = false;
                    break;
                case ErrorHint.DiskFull:
                case ErrorHint.PathProblem:
                    RequestedSettingsTab = SettingsTab.Download;
                    DialogResult = false;
                    break;
                default:
                    StartLoad(bypassCache: true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("다운로드 창 해결 동작 오류", ex);
        }
    }

    private void ErrorRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (IsPlaylistScope) _playlistResult = null;
        else _videoResult = null;
        StartLoad(bypassCache: true);
    }

    private void ErrorDetail_Click(object sender, RoutedEventArgs e)
    {
        if (_error != null) ErrorDialog.ShowMessage(this, ErrorTitle.Text, _error.Message, _error.Detail, warning: false);
    }

    private async Task UpdateYtDlpAndRetryAsync()
    {
        _busy = true;
        ErrorActionButton.IsEnabled = false;
        ErrorRetryButton.IsEnabled = false;
        ErrorStatus.Visibility = Visibility.Visible;
        ErrorStatus.Text = L.T("yt-dlp 새 버전을 확인하는 중…");
        try
        {
            var tools = AppServices.Tools;
            var info = await tools.CheckUpdateAsync(ToolKind.YtDlp, _cts.Token);
            if (info.UpdateAvailable)
            {
                var progress = new Progress<ToolProgress>(p =>
                {
                    if (!_closed) ErrorStatus.Text = $"yt-dlp {info.LatestVersion}: {p.Stage}" + (p.Fraction is { } f ? $" {f:P0}" : "…");
                });
                await tools.InstallAsync(ToolKind.YtDlp, progress, _cts.Token);
                AppServices.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
                AppServices.SaveSettings();
                Log.Info($"다운로드 창에서 yt-dlp 업데이트: {info.CurrentVersion} → {info.LatestVersion}");
            }
            else
            {
                // 이미 최신: 오래된 서명 해독 캐시가 원인일 수 있어 비우고 다시 시도
                ErrorStatus.Text = L.T("이미 최신 버전입니다. 캐시를 비우고 다시 시도합니다…");
                await Task.Run(Maintenance.ClearYtDlpCache);
            }
            if (_closed) return;
            _busy = false;
            ErrorRetry_Click(this, new RoutedEventArgs());
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error("yt-dlp 업데이트 실패", ex);
            if (!_closed) ErrorStatus.Text = L.T("업데이트하지 못했습니다: ") + ToolRow.Describe(ex);
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                ErrorActionButton.IsEnabled = true;
                ErrorRetryButton.IsEnabled = true;
            }
        }
    }

    // ───────────── 선택 변경 ─────────────

    private void Scope_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _closed) return;
        if (IsPlaylistScope)
        {
            if (_playlistResult != null) ShowPlaylist();
            else StartLoad(bypassCache: false);
        }
        else
        {
            if (_videoResult != null) ShowVideo();
            else StartLoad(bypassCache: false);
        }
    }

    private void Kind_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _populating) return;
        UpdateKindUi();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _populating) return;
        if (_mode == Mode.Playlist) UpdatePlaylistCount();
        UpdateSummary();
    }

    private void Subs_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _populating) return;
        UpdateSubsUi();
    }

    private void UpdateSubsUi()
    {
        bool autoAvailable = _mode == Mode.Playlist || (_videoResult?.Video?.AutoCaptionLanguages.Count ?? 0) > 0;
        AutoSubsCheck.IsEnabled = SubsCheck.IsEnabled && SubsCheck.IsChecked == true && autoAvailable;
    }

    private void UpdateKindUi()
    {
        var kind = SelectedKind;
        bool video = _mode == Mode.Video;
        bool playlist = _mode == Mode.Playlist;
        QualityRow.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        BitrateRow.Visibility = kind == MediaKind.Mp3 ? Visibility.Visible : Visibility.Collapsed;
        AudioRow.Visibility = video && _audioTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SubsRow.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        FileNameRow.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        ClipRow.Visibility = ClipAvailable ? Visibility.Visible : Visibility.Collapsed;
        PlaylistFolderRow.Visibility = playlist ? Visibility.Visible : Visibility.Collapsed;
        UpdateSubsUi();
        if (playlist) UpdateDuplicates();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_mode is not (Mode.Video or Mode.Playlist)) return;
        var folder = FolderBox.Text.Trim();
        long? free = string.Equals(_freeSpaceFolder, folder, StringComparison.OrdinalIgnoreCase) ? _freeSpace : null;
        long? estimate = null;
        var sb = new StringBuilder();

        if (_mode == Mode.Video)
        {
            var plan = BuildVideoPlan();
            estimate = ClipEstimate(plan.EstimatedSize);
            sb.Append(plan.QualityLabel);
            if (SeveralRanges) sb.Append(L.T(" · 총 길이 ")).Append(Fmt.Duration(_ranges!.TotalLength));
            sb.Append(L.T(" · 예상 크기 ")).Append(estimate is > 0 ? L.T("약 ") + Fmt.Bytes(estimate) : L.T("알 수 없음"));
            BitrateHint.Text = SelectedKind == MediaKind.Mp3 ? SourceAudioHint() : "";
            DownloadButton.IsEnabled = _clipProblem == null;
            DownloadButtonText.Text = SeveralRanges ? L.F("구간 {0}개 다운로드", _ranges!.Items.Count) : L.T("다운로드");
        }
        else
        {
            var selected = SelectedEntries().ToList();
            var plan = BuildPlaylistPlan();
            double total = selected.Sum(r => r.Entry.Duration ?? 0);
            sb.Append(L.F("{0}개 · {1}", selected.Count, plan.QualityLabel));
            if (total > 0) sb.Append(L.T(" · 총 길이 ")).Append(Fmt.Duration(total));
            if (SelectedKind == MediaKind.Mp3 && total > 0)
            {
                estimate = (long)(total * SelectedBitrate * 1000 / 8);
                sb.Append(L.T(" · 예상 크기 약 ")).Append(Fmt.Bytes(estimate));
            }
            BitrateHint.Text = "";
            DownloadButton.IsEnabled = selected.Count > 0;
            DownloadButtonText.Text = selected.Count > 0 ? L.F("{0}개 다운로드", selected.Count) : L.T("다운로드");
        }
        if (free is { } f) sb.Append(L.T(" · 남은 공간 ")).Append(Fmt.Bytes(f));
        SummaryText.Text = sb.ToString();

        string? warn = null;
        if (_mode == Mode.Video && _clipProblem != null)
            warn = _clipProblem;
        else if (estimate is > 0 && free is { } fr && fr < RequiredSpace(estimate.Value))
            warn = L.F("저장 공간이 부족합니다. 받는 동안 임시 파일을 포함해 약 {0}가 필요합니다. 다른 폴더를 선택하거나 공간을 확보하세요.", Fmt.Bytes(RequiredSpace(estimate.Value)));
        else if (free is < 1024L * 1024 * 1024)
            warn = L.T("저장 폴더가 있는 드라이브에 남은 공간이 1GB보다 적습니다.");
        if (_mode == Mode.Video && _videoResult?.Video?.LiveStatus == "post_live")
            warn = (warn != null ? warn + "\n" : "") + L.T("방금 끝난 라이브 방송이라 아직 처리 중일 수 있습니다. 일부만 받아지면 몇 시간 뒤 다시 받아 보세요.");
        WarningText.Text = warn ?? "";
        WarningText.Visibility = warn != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static long RequiredSpace(long estimate) => estimate * 2 + SpaceMargin;

    // ───────────── 저장 폴더 ─────────────

    private void Folder_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _folderTimer.Stop();
        _folderTimer.Start();
    }

    private async void RefreshFreeSpace()
    {
        var folder = FolderBox.Text.Trim();
        long? free;
        try
        {
            // 연결이 끊긴 드라이브 등에서 오래 걸릴 수 있어 백그라운드에서
            free = await Task.Run(() => FreeSpace(folder));
        }
        catch
        {
            free = null;
        }
        if (_closed || !string.Equals(folder, FolderBox.Text.Trim(), StringComparison.Ordinal)) return;
        _freeSpace = free;
        _freeSpaceFolder = folder;
        UpdateSummary();
    }

    internal static long? FreeSpace(string folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return null;
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var drive = new DriveInfo(root);
            if (drive.DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown) return null;
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("저장 폴더 선택"), Multiselect = false };
        var start = ExistingAncestor(FolderBox.Text.Trim());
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

    internal static string? ExistingAncestor(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
            var dir = new DirectoryInfo(Path.GetFullPath(path));
            while (dir != null && !dir.Exists) dir = dir.Parent;
            return dir?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private string? ValidateFolder()
    {
        var folder = FolderBox.Text.Trim().Trim('"');
        string? problem = null;
        try
        {
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
            {
                problem = L.T("저장 폴더 경로가 올바르지 않습니다. [변경…]을 눌러 폴더를 선택하세요.");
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
        ErrorDialog.ShowMessage(this, L.T("저장 폴더를 사용할 수 없습니다"), problem);
        FolderBox.Focus();
        return null;
    }

    private static void RememberFolder(string folder)
    {
        var s = AppServices.Settings;
        if (string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(s.DownloadFolder), StringComparison.OrdinalIgnoreCase))
            return;
        s.DownloadFolder = folder;
        AppServices.SaveSettings();
        Log.Info($"저장 폴더 변경: {folder}");
    }

    // ───────────── 다운로드 ─────────────

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_mode is not (Mode.Video or Mode.Playlist)) return;
            var folder = ValidateFolder();
            if (folder == null) return;
            var requests = _mode == Mode.Video ? BuildVideoRequests(folder) : BuildPlaylistRequests(folder);
            if (requests == null || requests.Count == 0) return;
            RememberFolder(folder);
            Requests = requests;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Log.Error("다운로드 요청을 만들지 못했습니다.", ex);
            ErrorDialog.ShowException(this, ex, null);
        }
    }

    private DownloadOptions CreateOptions(FormatPlan plan)
    {
        var s = AppServices.Settings;
        var kind = SelectedKind;
        bool subs = kind == MediaKind.Video && SubsCheck.IsEnabled && SubsCheck.IsChecked == true;
        return new DownloadOptions
        {
            Kind = kind,
            FormatSpec = plan.FormatSpec,
            SortSpec = plan.SortSpec,
            Mp3Bitrate = SelectedBitrate,
            EmbedThumbnail = s.EmbedThumbnail,
            EmbedMetadata = s.EmbedMetadata,
            Subtitles = subs,
            AutoSubtitles = subs && AutoSubsCheck.IsEnabled && AutoSubsCheck.IsChecked == true,
            SubtitleLanguages = s.EffectiveSubtitleLanguages,
            AudioLanguage = SelectedAudioLanguage,
            QualityLabel = plan.QualityLabel,
        };
    }

    private List<DownloadRequest>? BuildVideoRequests(string folder)
    {
        var result = _videoResult!;
        var v = result.Video!;
        var kind = SelectedKind;
        var plan = BuildVideoPlan();
        if (_clipProblem != null) return null;
        var estimate = ClipEstimate(plan.EstimatedSize);

        if (estimate is > 0 && FreeSpace(folder) is { } free && free < RequiredSpace(estimate.Value))
        {
            ErrorDialog.ShowMessage(this, L.T("저장 공간이 부족합니다"),
                L.F("이 영상을 받으려면 약 {0}가 필요하지만 {1}만 남아 있습니다.\n", Fmt.Bytes(RequiredSpace(estimate.Value)), Fmt.Bytes(free)) +
                L.T("다른 저장 폴더를 선택하거나 공간을 확보한 뒤 다시 시도하세요."));
            return null;
        }

        var title = FileNameBox.Text.Trim();
        if (title.Length == 0) title = v.Title;
        var options = CreateOptions(plan);
        // 구간마다 따로 받아 파일 하나씩으로 저장한다
        var files = _ranges == null
            ? new[] { (Title: title, Options: options, Size: estimate) }
            : _ranges.Items.Select(r => (
                Title: SeveralRanges ? title + _ranges.FileSuffix(r) : title,
                Options: _ranges.Apply(options, r),
                Size: _ranges.Share(plan.EstimatedSize, r.Length))).ToArray();
        if (!ConfirmDuplicate(v.Id, kind, files.Select(f => f.Options))) return null;

        var url = v.IsYouTube && YouTubeUrl.IsVideoId(v.Id) ? $"https://www.youtube.com/watch?v={v.Id}" : v.WebpageUrl ?? _url;
        return files.Select(f => new DownloadRequest
        {
            Url = url,
            VideoId = v.Id,
            Title = f.Title,
            Channel = v.Channel,
            Duration = v.Duration,
            ThumbnailUrl = v.DisplayThumbnailUrl,
            Options = f.Options,
            Parts = plan.Parts,
            EstimatedSize = f.Size,
            TargetFolder = folder,
            InfoJsonPath = result.InfoJsonPath,
            InfoFetchedUtc = result.InfoJsonPath != null ? result.FetchedUtc : null,
        }).ToList();
    }

    /// <summary>같은 것을 받는 중이거나 이미 받았으면 그래도 받을지 묻는다. 구간이 여럿이어도 한 번만 묻는다.</summary>
    private bool ConfirmDuplicate(string videoId, MediaKind kind, IEnumerable<DownloadOptions> files)
    {
        var dm = AppServices.Downloads;
        foreach (var options in files)
        {
            if (dm.FindPending(videoId, kind, options) is { } pending)
                return ErrorDialog.Confirm(this, L.T("이미 받고 있는 영상입니다"),
                    L.F("\"{0}\"을(를) 같은 형식({1})으로 받는 중입니다.\n한 번 더 받을까요?", pending.Title, pending.KindLabel), L.T("한 번 더 받기"));
            if (dm.Items.FirstOrDefault(i => i.IsCompleted && i.Kind == kind && i.Record.VideoId == videoId
                                             && i.Record.Options.SameClip(options)
                                             && i.FilePath != null && File.Exists(i.FilePath)) is { } done)
                return ErrorDialog.Confirm(this, L.T("이미 받은 영상입니다"),
                    L.F("같은 형식({0})으로 이미 받은 파일이 있습니다.\n{1}\n\n다시 받을까요? (기존 파일은 그대로 두고 새 이름으로 저장합니다)", done.KindLabel, done.FilePath), L.T("다시 받기"));
        }
        return true;
    }

    private List<DownloadRequest>? BuildPlaylistRequests(string folder)
    {
        var p = _playlistResult!.Playlist!;
        var selected = SelectedEntries().ToList();
        if (selected.Count == 0) return null;
        if (selected.Count > 50 && !ErrorDialog.Confirm(this, L.F("영상 {0}개를 받을까요?", selected.Count),
                L.T("많은 영상을 한꺼번에 받으면 시간이 오래 걸리고, YouTube가 잠시 요청을 막을 수 있습니다.\n") +
                L.T("막히면 잠시 뒤 [실패·중단 항목 다시 시도]로 이어 받을 수 있습니다."), L.F("{0}개 받기", selected.Count)))
            return null;

        var plan = BuildPlaylistPlan();
        var options = CreateOptions(plan);
        options.AudioLanguage = null;
        var target = PlaylistFolderCheck.IsChecked == true
            ? Path.Combine(folder, FileNameSanitizer.Sanitize(p.Title, 80, L.T("재생목록")))
            : folder;
        int kbps = SelectedBitrate;
        Log.Info($"재생목록 다운로드: \"{p.Title}\" {selected.Count}/{p.Entries.Count}개 → {target}");
        return selected.Select(r => new DownloadRequest
        {
            Url = r.Entry.Url,
            VideoId = r.Entry.Id,
            Title = r.Entry.Title,
            Channel = r.Entry.Channel ?? p.Channel,
            Duration = r.Entry.Duration,
            ThumbnailUrl = r.Entry.ThumbnailUrl,
            PlaylistTitle = p.Title,
            Options = options,
            EstimatedSize = options.Kind == MediaKind.Mp3 && r.Entry.Duration is > 0 ? (long)(r.Entry.Duration.Value * kbps * 1000 / 8) : null,
            TargetFolder = target,
        }).ToList();
    }

    // ───────────── 창 ─────────────

    private void FitToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        MaxHeight = Math.Max(400, wa.Height);
        EntryList.Height = Math.Clamp(wa.Height - 540, 110, 300);
    }

    private bool _movedByUser;
    private bool _placing;

    private void KeepOnScreen()
    {
        _placing = true;
        try
        {
            // 영상 정보를 불러오면 창이 아래로 늘어나므로, 프로그램 창 가운데에 다시 맞춘다
            if (!_movedByUser && IsLoaded && Owner is { WindowState: not WindowState.Minimized } owner)
                Top = owner.Top + (owner.ActualHeight - ActualHeight) / 2;

            var wa = SystemParameters.WorkArea;
            if (Left < wa.Left || Left >= wa.Right) return; // 다른 모니터
            if (Top + ActualHeight > wa.Bottom) Top = wa.Bottom - ActualHeight;
            if (Top < wa.Top) Top = wa.Top;
        }
        finally
        {
            _placing = false;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _elapsedTimer.Stop();
        _folderTimer.Stop();
        foreach (var r in _entries) r.PropertyChanged -= Entry_PropertyChanged;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }
}
