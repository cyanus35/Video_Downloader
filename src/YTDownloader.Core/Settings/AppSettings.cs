namespace YTDownloader.Core;

public enum MediaKind { Video, Mp3, M4a }

/// <summary>동영상 코덱 선호: 호환성(H.264) 우선 또는 용량(VP9) 우선.</summary>
public enum CodecPreference { Compatible, Efficient }

/// <summary>내장 YouTube 재생 시 사용할 코덱 제한(저사양 PC의 CPU 부담을 줄이기 위함).</summary>
public enum PlaybackCodecMode { Auto, NoAv1, H264Only }

public enum CookieSource { None, WebView, Firefox }

public sealed class AppSettings
{
    public static readonly int[] ResolutionChoices = { 0, 2160, 1440, 1080, 720, 480, 360 };
    public static readonly int[] Mp3BitrateChoices = { 128, 192, 256, 320 };

    public int SchemaVersion { get; set; } = 1;

    // 다운로드
    public string DownloadFolder { get; set; } = "";
    public MediaKind DefaultKind { get; set; } = MediaKind.Video;
    /// <summary>0 = 가능한 최고 화질</summary>
    public int PreferredResolution { get; set; } = 1080;
    public CodecPreference VideoCodec { get; set; } = CodecPreference.Compatible;
    public int Mp3Bitrate { get; set; } = 192;
    public bool EmbedThumbnail { get; set; } = true;
    public bool EmbedMetadata { get; set; } = true;
    public bool DownloadSubtitles { get; set; }
    public bool IncludeAutoSubtitles { get; set; }
    /// <summary>받을 자막 언어(쉼표 구분). 비어 있으면 표시 언어를 따른다(<see cref="EffectiveSubtitleLanguages"/>).</summary>
    public string SubtitleLanguages { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveSubtitleLanguages => string.IsNullOrWhiteSpace(SubtitleLanguages) ? L.DefaultSubtitleLanguages() : SubtitleLanguages;
    public int MaxConcurrentDownloads { get; set; } = 2;
    /// <summary>0 = 제한 없음 (KB/s)</summary>
    public int RateLimitKBps { get; set; }
    public bool LowPriorityDownloads { get; set; } = true;

    // 재생/성능
    public PlaybackCodecMode PlaybackCodec { get; set; } = PlaybackCodecMode.NoAv1;
    public bool HardwareAcceleration { get; set; } = true;
    public bool SaveMemoryWhenMinimized { get; set; } = true;

    // 편의
    public bool WatchClipboard { get; set; } = true;
    public DisplayLanguage Language { get; set; } = DisplayLanguage.System;
    /// <summary>앱이 마지막으로 YouTube PREF 쿠키에 넣은 국가(gl). 사용자가 YouTube에서 고른 위치와 구분하는 데 쓴다.</summary>
    public string? YouTubeCountryApplied { get; set; }

    // 고급
    public CookieSource Cookies { get; set; } = CookieSource.None;
    public bool AutoUpdateYtDlp { get; set; } = true;
    public DateTime LastUpdateCheckUtc { get; set; }
    public bool VerboseLogging { get; set; }

    // 창 상태
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }
    public double DownloadPanelHeight { get; set; } = 210;
    public bool DownloadPanelVisible { get; set; } = true;
    public double ZoomFactor { get; set; } = 1.0;

    /// <summary>잘못되었거나 범위를 벗어난 값을 안전한 값으로 고친다(손상된 설정 파일 대비).</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(DownloadFolder) || !IsPlausiblePath(DownloadFolder))
            DownloadFolder = AppPaths.GetDefaultDownloadFolder();
        if (!ResolutionChoices.Contains(PreferredResolution)) PreferredResolution = 1080;
        if (!Mp3BitrateChoices.Contains(Mp3Bitrate)) Mp3Bitrate = 192;
        if (!Enum.IsDefined(DefaultKind)) DefaultKind = MediaKind.Video;
        if (!Enum.IsDefined(VideoCodec)) VideoCodec = CodecPreference.Compatible;
        if (!Enum.IsDefined(PlaybackCodec)) PlaybackCodec = PlaybackCodecMode.NoAv1;
        if (!Enum.IsDefined(Cookies)) Cookies = CookieSource.None;
        if (!Enum.IsDefined(Language)) Language = DisplayLanguage.System;
        MaxConcurrentDownloads = Math.Clamp(MaxConcurrentDownloads, 1, 4);
        RateLimitKBps = Math.Clamp(RateLimitKBps, 0, 1_000_000);
        SubtitleLanguages = (SubtitleLanguages ?? "").Trim();
        if (!double.IsFinite(WindowWidth) || WindowWidth < 640 || WindowWidth > 20000) WindowWidth = 1280;
        if (!double.IsFinite(WindowHeight) || WindowHeight < 420 || WindowHeight > 20000) WindowHeight = 820;
        if (WindowLeft is { } l && !double.IsFinite(l)) WindowLeft = null;
        if (WindowTop is { } t && !double.IsFinite(t)) WindowTop = null;
        if (!double.IsFinite(DownloadPanelHeight)) DownloadPanelHeight = 210;
        DownloadPanelHeight = Math.Clamp(DownloadPanelHeight, 90, 2000);
        if (!double.IsFinite(ZoomFactor)) ZoomFactor = 1.0;
        ZoomFactor = Math.Clamp(ZoomFactor, 0.25, 5.0);
        if (LastUpdateCheckUtc > DateTime.UtcNow.AddDays(1)) LastUpdateCheckUtc = default;
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    private static bool IsPlausiblePath(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }
        catch
        {
            return false;
        }
    }
}
