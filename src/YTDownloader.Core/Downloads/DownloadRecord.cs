using System.Text.Json.Serialization;

namespace YTDownloader.Core;

public enum DownloadStatus
{
    Queued,
    Running,
    Processing,
    Completed,
    Failed,
    Cancelled,
    /// <summary>앱 종료 등으로 중단됨. 다시 시도하면 이어받기.</summary>
    Interrupted,
}

/// <summary>다운로드 방식. 기록(downloads.json)에 저장되어 다시 시도할 때 그대로 재사용된다.</summary>
public sealed class DownloadOptions
{
    public MediaKind Kind { get; set; } = MediaKind.Video;
    public string FormatSpec { get; set; } = "bv*+ba/b";
    public string? SortSpec { get; set; }
    public int Mp3Bitrate { get; set; } = 192;
    public bool EmbedThumbnail { get; set; } = true;
    public bool EmbedMetadata { get; set; } = true;
    public bool Subtitles { get; set; }
    public bool AutoSubtitles { get; set; }
    public string SubtitleLanguages { get; set; } = "";
    public string? AudioLanguage { get; set; }
    public string QualityLabel { get; set; } = "";
    /// <summary>일부 구간만 받을 때 시작(초). null이면 처음부터.</summary>
    public double? ClipStart { get; set; }
    /// <summary>일부 구간만 받을 때 끝(초). null이면 끝까지.</summary>
    public double? ClipEnd { get; set; }

    [JsonIgnore]
    public bool IsClip => ClipStart is > 0 || ClipEnd != null;

    /// <summary>받는 길이(초). 구간이면 구간 길이.</summary>
    public double? ClipLength(double? duration)
    {
        if (!IsClip) return duration;
        double end = ClipEnd ?? duration ?? 0;
        double len = end - (ClipStart ?? 0);
        return len > 0 ? len : null;
    }

    public bool SameClip(DownloadOptions other)
        => Nullable.Equals(ClipStart is > 0 ? ClipStart : null, other.ClipStart is > 0 ? other.ClipStart : null)
           && Nullable.Equals(ClipEnd, other.ClipEnd);

    public DownloadOptions Clone() => (DownloadOptions)MemberwiseClone();
}

/// <summary>다운로드 한 건의 저장 가능한 상태.</summary>
public sealed class DownloadRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string? VideoId { get; set; }
    public string Title { get; set; } = "";
    public string? Channel { get; set; }
    public double? Duration { get; set; }
    public string? ThumbnailUrl { get; set; }
    public string? PlaylistTitle { get; set; }
    public DownloadOptions Options { get; set; } = new();
    public List<PlannedPart>? Parts { get; set; }
    public string TargetFolder { get; set; } = "";
    public string? StagingDir { get; set; }
    public string? InfoJsonPath { get; set; }
    public DateTime? InfoFetchedUtc { get; set; }
    public string? FilePath { get; set; }
    public long? FileSize { get; set; }
    public long? EstimatedSize { get; set; }
    public DownloadStatus Status { get; set; }
    public string? ErrorMessage { get; set; }
    public ErrorHint ErrorHint { get; set; }
    public string? ErrorDetail { get; set; }
    public string? Warning { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public int Attempts { get; set; }

    [JsonIgnore]
    public bool IsFinished => Status is DownloadStatus.Completed or DownloadStatus.Cancelled;
    [JsonIgnore]
    public bool IsActive => Status is DownloadStatus.Running or DownloadStatus.Processing;

    public DownloadRecord Clone()
    {
        var c = (DownloadRecord)MemberwiseClone();
        c.Options = Options.Clone();
        c.Parts = Parts == null ? null : new List<PlannedPart>(Parts);
        return c;
    }
}
