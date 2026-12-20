namespace YTDownloader.Core;

/// <summary>yt-dlp가 알려준 하나의 형식(화질/오디오 스트림).</summary>
public sealed class MediaFormat
{
    public required string Id { get; init; }
    public string? Ext { get; init; }
    public string? Protocol { get; init; }
    public string? VCodec { get; init; }
    public string? ACodec { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? Fps { get; init; }
    public double? Tbr { get; init; }
    public double? Abr { get; init; }
    public long? FileSize { get; init; }
    public long? FileSizeApprox { get; init; }
    public string? Language { get; init; }
    public int? LanguagePreference { get; init; }
    public string? DynamicRange { get; init; }
    public string? FormatNote { get; init; }
    public bool HasDrm { get; init; }
    public int? AudioChannels { get; init; }

    /// <summary>vcodec가 "none"이 아니면 영상 포함(값이 없으면 알 수 없음 → 포함으로 간주).</summary>
    public bool HasVideo => !IsNone(VCodec);
    public bool HasAudio => !IsNone(ACodec);
    public bool IsAudioOnly => HasAudio && !HasVideo;
    public bool IsVideoOnly => HasVideo && !HasAudio;

    /// <summary>세로 영상도 YouTube처럼 짧은 변 기준(1080x1920 → 1080p).</summary>
    public int? Resolution => Width is > 0 && Height is > 0 ? Math.Min(Width.Value, Height.Value) : Height is > 0 ? Height : null;

    public bool IsHdr => DynamicRange != null && !DynamicRange.Equals("SDR", StringComparison.OrdinalIgnoreCase);
    public bool IsDrc => Id.EndsWith("-drc", StringComparison.OrdinalIgnoreCase)
                         || (FormatNote?.Contains("DRC", StringComparison.Ordinal) ?? false);
    public bool IsOriginalAudio => LanguagePreference >= 10
                                   || (FormatNote?.Contains("original", StringComparison.OrdinalIgnoreCase) ?? false);

    public long? KnownSize => FileSize ?? FileSizeApprox;

    /// <summary>크기 정보가 없으면 평균 비트레이트와 길이로 추정.</summary>
    public long? EstimateSize(double? durationSeconds)
    {
        if (KnownSize is { } s && s > 0) return s;
        if (Tbr is > 0 && durationSeconds is > 0)
            return (long)(Tbr.Value * 1000 / 8 * durationSeconds.Value);
        return null;
    }

    private static bool IsNone(string? codec) => string.Equals(codec, "none", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Id} {Ext} {VCodec}/{ACodec} {Width}x{Height} {Protocol}";
}

public sealed class VideoInfo
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Channel { get; init; }
    public double? Duration { get; init; }
    public string? ThumbnailUrl { get; init; }
    public string? WebpageUrl { get; init; }
    /// <summary>extractor_key (예: "Youtube", "Generic")</summary>
    public string? Extractor { get; init; }
    /// <summary>not_live / is_live / is_upcoming / was_live / post_live</summary>
    public string? LiveStatus { get; init; }
    public string? UploadDate { get; init; }
    public long? ViewCount { get; init; }
    public int AgeLimit { get; init; }
    public string? Availability { get; init; }
    public IReadOnlyList<MediaFormat> Formats { get; init; } = Array.Empty<MediaFormat>();
    public IReadOnlyList<string> SubtitleLanguages { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AutoCaptionLanguages { get; init; } = Array.Empty<string>();

    public bool IsYouTube => string.Equals(Extractor, "Youtube", StringComparison.OrdinalIgnoreCase);
    public bool IsLive => LiveStatus == "is_live";
    public bool IsUpcoming => LiveStatus == "is_upcoming";

    /// <summary>목록에 표시할 작은 썸네일(YouTube는 320x180 고정 주소가 가볍다).</summary>
    public string? DisplayThumbnailUrl => IsYouTube && YouTubeUrl.IsVideoId(Id) ? YouTubeUrl.ThumbnailFor(Id) : ThumbnailUrl;
}

public sealed record PlaylistEntry(string? Id, string Title, string Url, double? Duration, string? Channel, string? ThumbnailUrl, bool IsUnavailable);

public sealed class PlaylistInfo
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Channel { get; init; }
    public string? WebpageUrl { get; init; }
    public IReadOnlyList<PlaylistEntry> Entries { get; init; } = Array.Empty<PlaylistEntry>();
}

public sealed class InfoResult
{
    public required string SourceUrl { get; init; }
    public VideoInfo? Video { get; init; }
    public PlaylistInfo? Playlist { get; init; }
    /// <summary>다운로드 시 --load-info-json 으로 재사용할 원본 JSON 파일(영상만).</summary>
    public string? InfoJsonPath { get; init; }
    public DateTime FetchedUtc { get; init; } = DateTime.UtcNow;
}
