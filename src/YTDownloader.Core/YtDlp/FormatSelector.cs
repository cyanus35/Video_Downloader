using System.Globalization;
using System.Text;

namespace YTDownloader.Core;

public enum VideoCodecFamily { H264, Vp9, Av1, H265, Vp8, Other }

/// <summary>화질 선택 목록의 한 항목.</summary>
public sealed record VideoOption(
    int Resolution, bool HighFps, double? Fps, bool IsHdr, MediaFormat Format,
    VideoCodecFamily Codec, long? EstimatedSize, string Label)
{
    public string ShortLabel => FormatSelector.ShortVideoLabel(this);
    public override string ToString() => Label;
}

/// <summary>더빙 등 여러 언어 오디오가 있을 때의 선택 항목. Language가 null이면 기본(원본) 트랙.</summary>
public sealed record AudioTrack(string? Language, string Label, bool IsOriginal)
{
    public override string ToString() => Label;
}

public sealed record PlannedPart(string FormatId, long? Size);

/// <summary>yt-dlp에 넘길 형식 지정과 예상 크기.</summary>
public sealed record FormatPlan(
    MediaKind Kind,
    string FormatSpec,
    string? SortSpec,
    long? EstimatedSize,
    string QualityLabel,
    IReadOnlyList<PlannedPart> Parts);

/// <summary>
/// 영상 정보에서 화질 목록을 만들고, 사용자가 고른 화질을 정확한 yt-dlp 형식 지정(-f/-S)으로 바꾼다.
/// 선택한 형식 ID가 우선이고, 만료·변경 등으로 실패하면 비슷한 품질로 대체되도록 예비 선택자를 덧붙인다.
/// </summary>
public static class FormatSelector
{
    public static VideoCodecFamily CodecFamily(string? vcodec)
    {
        if (string.IsNullOrEmpty(vcodec)) return VideoCodecFamily.Other;
        var c = vcodec.ToLowerInvariant();
        if (c.StartsWith("avc", StringComparison.Ordinal) || c.StartsWith("h264", StringComparison.Ordinal)) return VideoCodecFamily.H264;
        if (c.StartsWith("vp09", StringComparison.Ordinal) || c.StartsWith("vp9", StringComparison.Ordinal)) return VideoCodecFamily.Vp9;
        if (c.StartsWith("av01", StringComparison.Ordinal) || c.StartsWith("av1", StringComparison.Ordinal)) return VideoCodecFamily.Av1;
        if (c.StartsWith("hev", StringComparison.Ordinal) || c.StartsWith("hvc", StringComparison.Ordinal) ||
            c.StartsWith("h265", StringComparison.Ordinal) || c.StartsWith("hevc", StringComparison.Ordinal)) return VideoCodecFamily.H265;
        if (c.StartsWith("vp8", StringComparison.Ordinal)) return VideoCodecFamily.Vp8;
        return VideoCodecFamily.Other;
    }

    public static string CodecName(VideoCodecFamily f) => f switch
    {
        VideoCodecFamily.H264 => "H.264",
        VideoCodecFamily.Vp9 => "VP9",
        VideoCodecFamily.Av1 => "AV1",
        VideoCodecFamily.H265 => "H.265",
        VideoCodecFamily.Vp8 => "VP8",
        _ => L.T("기타 코덱"),
    };

    /// <summary>호환성 우선: H.264(어디서나 재생) / 용량 우선: VP9(저사양에서도 하드웨어 디코딩이 흔함). AV1은 저사양 CPU에 부담이 커 뒤로.</summary>
    internal static int CodecRank(VideoCodecFamily f, CodecPreference pref) => pref == CodecPreference.Compatible
        ? f switch { VideoCodecFamily.H264 => 0, VideoCodecFamily.Vp9 => 1, VideoCodecFamily.Av1 => 2, VideoCodecFamily.H265 => 3, VideoCodecFamily.Vp8 => 4, _ => 5 }
        : f switch { VideoCodecFamily.Vp9 => 0, VideoCodecFamily.Av1 => 1, VideoCodecFamily.H264 => 2, VideoCodecFamily.H265 => 3, VideoCodecFamily.Vp8 => 4, _ => 5 };

    internal static int ProtocolRank(string? protocol)
    {
        if (string.IsNullOrEmpty(protocol)) return 1;
        if (protocol is "https" or "http") return 0;
        if (protocol.StartsWith("m3u8", StringComparison.Ordinal)) return 1;
        if (protocol.Contains("dash", StringComparison.Ordinal)) return 2;
        return 3;
    }

    private static bool IsPremium(MediaFormat f) => f.FormatNote?.Contains("Premium", StringComparison.OrdinalIgnoreCase) ?? false;

    private static bool IsUsable(MediaFormat f)
        => !f.HasDrm && !IsPremium(f)
           && !string.Equals(f.Ext, "mhtml", StringComparison.OrdinalIgnoreCase)
           && !string.Equals(f.Protocol, "mhtml", StringComparison.OrdinalIgnoreCase);

    private static bool IsAac(MediaFormat f)
        => f.ACodec != null && (f.ACodec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase) || f.ACodec.StartsWith("aac", StringComparison.OrdinalIgnoreCase));

    // ───────────── 화질 목록 ─────────────

    public static IReadOnlyList<VideoOption> GetVideoOptions(VideoInfo info, CodecPreference pref)
    {
        var duration = info.Duration;
        var audio = PickAudio(info, MediaKind.Video, null);
        var audioSize = audio?.EstimateSize(duration);

        var result = new List<VideoOption>();
        var groups = info.Formats
            .Where(f => f.HasVideo && IsUsable(f) && f.Resolution is > 0)
            .GroupBy(f => (Res: f.Resolution!.Value, High: (f.Fps ?? 30) > 32));

        foreach (var g in groups)
        {
            var best = g.OrderBy(f => f.HasAudio ? 1 : 0)              // 영상 전용 우선(오디오는 따로 최적 선택)
                        .ThenBy(f => f.IsHdr ? 1 : 0)                  // SDR 우선(HDR은 일반 화면에서 색이 바래 보임)
                        .ThenBy(f => CodecRank(CodecFamily(f.VCodec), pref))
                        .ThenBy(f => ProtocolRank(f.Protocol))
                        .ThenByDescending(f => f.Tbr ?? 0)
                        .First();
            var codec = CodecFamily(best.VCodec);
            long? size = best.EstimateSize(duration);
            if (size != null && !best.HasAudio && audioSize != null) size += audioSize;
            var option = new VideoOption(g.Key.Res, g.Key.High, best.Fps, best.IsHdr, best, codec, size, "");
            result.Add(option with { Label = BuildLabel(option) });
        }

        return result.OrderByDescending(o => o.Resolution).ThenByDescending(o => o.HighFps).ToList();
    }

    /// <summary>선호 해상도 이하에서 가장 높은 화질, 없으면 가장 낮은 화질. 0이면 최고 화질.</summary>
    public static VideoOption? ChooseDefault(IReadOnlyList<VideoOption> options, int preferredResolution)
    {
        if (options.Count == 0) return null;
        if (preferredResolution <= 0) return options[0];
        return options.FirstOrDefault(o => o.Resolution <= preferredResolution) ?? options[^1];
    }

    public static IReadOnlyList<AudioTrack> GetAudioTracks(VideoInfo info)
    {
        var groups = info.Formats
            .Where(f => f.IsAudioOnly && IsUsable(f) && f.Language != null)
            .GroupBy(f => f.Language!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Lang = g.Key, Original = g.Any(f => f.IsOriginalAudio) })
            .ToList();
        if (groups.Count <= 1) return Array.Empty<AudioTrack>();

        return groups
            .OrderByDescending(x => x.Original)
            .ThenByDescending(x => x.Lang.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => LanguageNames.Get(x.Lang), StringComparer.CurrentCulture)
            .Select(x => new AudioTrack(x.Lang, LanguageNames.Get(x.Lang) + (x.Original ? L.T(" (원본)") : ""), x.Original))
            .ToList();
    }

    /// <summary>
    /// 오디오 형식 선택. 언어 지정이 없으면 원본 언어, DRC(음량 압축) 제외,
    /// MP4/M4A는 재인코딩이 필요 없는 AAC 우선, MP3는 원음 품질이 높은 것 우선.
    /// </summary>
    public static MediaFormat? PickAudio(VideoInfo info, MediaKind kind, string? language)
    {
        var all = info.Formats.Where(f => f.IsAudioOnly && IsUsable(f)).ToList();
        if (all.Count == 0) return null;

        List<MediaFormat>? pool = null;
        if (!string.IsNullOrEmpty(language))
        {
            var exact = all.Where(f => string.Equals(f.Language, language, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 0)
                exact = all.Where(f => f.Language != null && LangPrefix(f.Language) == LangPrefix(language)).ToList();
            if (exact.Count > 0) pool = exact;
        }
        if (pool == null)
        {
            // 언어 지정이 없거나 그 언어가 없으면 원본(우선순위가 가장 높은) 트랙
            // (비트레이트만 보고 고르면 더빙 트랙이 뽑힐 수 있다)
            int maxPref = all.Max(f => f.LanguagePreference ?? -1);
            pool = all.Where(f => (f.LanguagePreference ?? -1) == maxPref).ToList();
        }

        var nonDrc = pool.Where(f => !f.IsDrc).ToList();
        if (nonDrc.Count > 0) pool = nonDrc;

        IOrderedEnumerable<MediaFormat> ordered = pool.OrderBy(f => f.ACodec == null ? 1 : 0);
        ordered = kind == MediaKind.Mp3
            ? ordered.ThenByDescending(f => f.Abr ?? f.Tbr ?? 0).ThenBy(f => ProtocolRank(f.Protocol))
            : ordered.ThenBy(f => IsAac(f) ? 0 : 1).ThenBy(f => ProtocolRank(f.Protocol)).ThenByDescending(f => f.Abr ?? f.Tbr ?? 0);
        return ordered.First();
    }

    private static string LangPrefix(string lang)
    {
        var i = lang.IndexOfAny(new[] { '-', '_' });
        return (i > 0 ? lang[..i] : lang).ToLowerInvariant();
    }

    // ───────────── 계획 ─────────────

    public static FormatPlan PlanVideo(VideoInfo info, VideoOption option, CodecPreference pref, string? audioLanguage)
    {
        var sort = BuildVideoSort(option.Resolution, pref);
        var vid = option.Format;
        var vsize = vid.EstimateSize(info.Duration);
        var label = ShortVideoLabel(option);

        if (vid.HasAudio)
        {
            return new FormatPlan(MediaKind.Video, $"{vid.Id}/bv*+ba/b", sort, vsize, label, new[] { new PlannedPart(vid.Id, vsize) });
        }

        var lang = SafeLanguage(audioLanguage);
        var audio = PickAudio(info, MediaKind.Video, lang);
        if (audio == null)
        {
            return new FormatPlan(MediaKind.Video, $"{vid.Id}+ba/bv*+ba/b", sort, vsize, label, new[] { new PlannedPart(vid.Id, vsize) });
        }

        var asize = audio.EstimateSize(info.Duration);
        var spec = lang != null
            ? $"{vid.Id}+{audio.Id}/bv*+ba[language^={lang}]/bv*+ba/b"
            : $"{vid.Id}+{audio.Id}/bv*+ba/b";
        long? total = vsize == null ? null : vsize + (asize ?? 0);
        if (lang != null) label += " · " + LanguageNames.Get(lang);
        return new FormatPlan(MediaKind.Video, spec, sort, total, label,
            new[] { new PlannedPart(vid.Id, vsize), new PlannedPart(audio.Id, asize) });
    }

    public static FormatPlan PlanAudio(VideoInfo info, MediaKind kind, int mp3Bitrate, string? audioLanguage)
    {
        if (kind == MediaKind.Video) throw new ArgumentException(L.T("오디오 형식이 아닙니다."), nameof(kind));
        var lang = SafeLanguage(audioLanguage);
        var audio = PickAudio(info, kind, lang);
        if (audio == null)
        {
            var g = GenericPlan(kind, 0, CodecPreference.Compatible, mp3Bitrate);
            return g with { EstimatedSize = kind == MediaKind.Mp3 ? Mp3Size(info.Duration, mp3Bitrate) : null };
        }

        var asize = audio.EstimateSize(info.Duration);
        var langFallback = lang != null ? $"/ba[language^={lang}]" : "";
        var parts = new[] { new PlannedPart(audio.Id, asize) };
        if (kind == MediaKind.Mp3)
        {
            var label = $"MP3 · {Fmt.Kbps(mp3Bitrate, compact: true)}" + (lang != null ? " · " + LanguageNames.Get(lang) : "");
            return new FormatPlan(kind, $"{audio.Id}{langFallback}/ba/b", null, Mp3Size(info.Duration, mp3Bitrate) ?? asize, label, parts);
        }
        else
        {
            var abr = audio.Abr is > 0 ? " " + Fmt.Kbps((int)Math.Round(audio.Abr.Value), compact: true) : "";
            var label = (IsAac(audio) ? $"M4A · AAC{abr}" : L.T("M4A · AAC 변환")) + (lang != null ? " · " + LanguageNames.Get(lang) : "");
            return new FormatPlan(kind, $"{audio.Id}{langFallback}/ba/b", "lang,acodec:aac", asize, label, parts);
        }
    }

    /// <summary>정보 없이(재생목록 일괄 등) 쓰는 일반 지정.</summary>
    public static FormatPlan GenericPlan(MediaKind kind, int preferredResolution, CodecPreference pref, int mp3Bitrate) => kind switch
    {
        MediaKind.Mp3 => new FormatPlan(kind, "ba/b", null, null, $"MP3 · {Fmt.Kbps(mp3Bitrate, compact: true)}", Array.Empty<PlannedPart>()),
        MediaKind.M4a => new FormatPlan(kind, "ba/b", "lang,acodec:aac", null, "M4A · AAC", Array.Empty<PlannedPart>()),
        _ => new FormatPlan(kind, "bv*+ba/b", BuildVideoSort(preferredResolution, pref), null,
            preferredResolution > 0 ? L.F("최대 {0}p", preferredResolution) : L.T("최고 화질"), Array.Empty<PlannedPart>()),
    };

    internal static string BuildVideoSort(int resolution, CodecPreference pref)
    {
        var sb = new StringBuilder("lang,");
        if (resolution > 0) sb.Append("res:").Append(resolution.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append("fps,+hdr,");
        sb.Append(pref == CodecPreference.Compatible ? "vcodec:h264" : "vcodec:vp9");
        sb.Append(",acodec:aac");
        return sb.ToString();
    }

    private static long? Mp3Size(double? duration, int kbps)
        => duration is > 0 ? (long)(duration.Value * kbps * 1000 / 8) : null;

    /// <summary>형식 선택자에 넣을 언어 코드는 영숫자와 '-'만 허용(선택자 문법 깨짐 방지).</summary>
    internal static string? SafeLanguage(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return null;
        var t = lang.Trim();
        foreach (var c in t)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        return t.Length is > 0 and <= 20 ? t : null;
    }

    // ───────────── 표시 ─────────────

    public static string ResolutionTag(int res) => res switch
    {
        >= 4320 => "8K",
        >= 2160 => "4K",
        >= 1440 => "QHD",
        >= 1080 => "FHD",
        >= 720 => "HD",
        _ => "",
    };

    internal static string ShortVideoLabel(VideoOption o)
    {
        var sb = new StringBuilder();
        sb.Append(o.Resolution.ToString(CultureInfo.InvariantCulture)).Append('p');
        if (o.HighFps && o.Fps is > 0) sb.Append(Math.Round(o.Fps.Value).ToString(CultureInfo.InvariantCulture));
        if (o.IsHdr) sb.Append(" HDR");
        sb.Append(" · ").Append(CodecName(o.Codec));
        return sb.ToString();
    }

    private static string BuildLabel(VideoOption o)
    {
        var sb = new StringBuilder();
        sb.Append(o.Resolution.ToString(CultureInfo.InvariantCulture)).Append('p');
        if (o.HighFps && o.Fps is > 0) sb.Append(Math.Round(o.Fps.Value).ToString(CultureInfo.InvariantCulture));
        if (o.IsHdr) sb.Append(" HDR");
        var tag = ResolutionTag(o.Resolution);
        if (tag.Length > 0) sb.Append(" (").Append(tag).Append(')');
        sb.Append(" · ").Append(CodecName(o.Codec));
        if (o.EstimatedSize is > 0) sb.Append(L.T(" · 약 ")).Append(Fmt.Bytes(o.EstimatedSize));
        return sb.ToString();
    }
}
