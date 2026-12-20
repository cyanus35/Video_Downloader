using System.Globalization;
using System.Text;
using System.Text.Json;

namespace YTDownloader.Core;

/// <summary>yt-dlp -J 출력(JSON)을 필요한 필드만 골라 읽는다. 알 수 없는 값/형식에도 예외 없이 동작하도록 방어적으로 작성.</summary>
public static class VideoInfoParser
{
    private static readonly JsonDocumentOptions DocOptions = new() { MaxDepth = 256, AllowTrailingCommas = true };

    public static InfoResult Parse(string json, string sourceUrl, string? infoJsonPath = null)
    {
        using var doc = ParseDocument(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException(L.T("yt-dlp 정보 형식이 올바르지 않습니다."));

        var type = Str(root, "_type");
        if (type is "playlist" or "multi_video")
        {
            return new InfoResult { SourceUrl = sourceUrl, Playlist = ParsePlaylist(root) };
        }
        return new InfoResult { SourceUrl = sourceUrl, Video = ParseVideo(root), InfoJsonPath = infoJsonPath };
    }

    internal static JsonDocument ParseDocument(string json)
    {
        // 메모장 등으로 저장된 캐시 파일의 BOM은 JSON 파서가 오류로 본다
        if (json.Length > 0 && json[0] == '\uFEFF') json = json[1..];
        try
        {
            return JsonDocument.Parse(json, DocOptions);
        }
        catch (JsonException)
        {
            // Python json은 NaN/Infinity를 그대로 출력할 수 있다 → null로 바꿔 재시도
            var fixedJson = ReplaceNonStandardNumbers(json);
            if (ReferenceEquals(fixedJson, json)) throw;
            return JsonDocument.Parse(fixedJson, DocOptions);
        }
    }

    public static VideoInfo ParseVideo(JsonElement root)
    {
        var formats = new List<MediaFormat>();
        if (root.TryGetProperty("formats", out var fa) && fa.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fa.EnumerateArray())
                if (ParseFormat(f) is { } mf) formats.Add(mf);
        }
        else if (ParseFormat(root) is { } single)
        {
            // formats 배열이 없는 단일 형식 사이트
            formats.Add(single);
        }

        var id = Str(root, "id") ?? "video";
        return new VideoInfo
        {
            Id = id,
            Title = NonEmpty(Str(root, "title")) ?? NonEmpty(Str(root, "fulltitle")) ?? id,
            Channel = NonEmpty(Str(root, "channel")) ?? NonEmpty(Str(root, "uploader")),
            Duration = Dbl(root, "duration"),
            ThumbnailUrl = Str(root, "thumbnail") ?? LastThumbnail(root),
            WebpageUrl = Str(root, "webpage_url") ?? Str(root, "original_url"),
            Extractor = Str(root, "extractor_key") ?? Str(root, "extractor"),
            LiveStatus = Str(root, "live_status") ?? (Bool(root, "is_live") ? "is_live" : null),
            UploadDate = Str(root, "upload_date"),
            ViewCount = Long(root, "view_count"),
            AgeLimit = (int)(Long(root, "age_limit") ?? 0),
            Availability = Str(root, "availability"),
            Formats = formats,
            SubtitleLanguages = Keys(root, "subtitles"),
            AutoCaptionLanguages = Keys(root, "automatic_captions"),
        };
    }

    public static PlaylistInfo ParsePlaylist(JsonElement root)
    {
        var entries = new List<PlaylistEntry>();
        if (root.TryGetProperty("entries", out var ea) && ea.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in ea.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var id = Str(e, "id");
                var url = Str(e, "webpage_url") ?? Str(e, "url");
                var ieKey = Str(e, "ie_key") ?? Str(e, "extractor_key");
                var isYouTube = string.Equals(ieKey, "Youtube", StringComparison.OrdinalIgnoreCase) && YouTubeUrl.IsVideoId(id);
                if (isYouTube) url = $"https://www.youtube.com/watch?v={id}";
                if (string.IsNullOrEmpty(url)) continue;
                var rawTitle = NonEmpty(Str(e, "title"));
                var channel = NonEmpty(Str(e, "channel")) ?? NonEmpty(Str(e, "uploader"));
                // YouTube가 "볼 수 없는 동영상 N개가 숨겨졌습니다"로 숨긴 항목은 제목·길이·채널 없이 ID만 온다
                bool hidden = isYouTube && rawTitle == null && channel == null && Dbl(e, "duration") == null;
                var title = rawTitle switch
                {
                    "[Private video]" => L.T("비공개 영상"),
                    "[Deleted video]" => L.T("삭제된 영상"),
                    "[Unavailable video]" => L.T("볼 수 없는 영상"),
                    null when hidden => L.T("볼 수 없는 영상"),
                    _ => rawTitle ?? id ?? url,
                };
                var unavailable = hidden || rawTitle is "[Private video]" or "[Deleted video]" or "[Unavailable video]"
                                  || Str(e, "availability") is "private" or "needs_auth" or "premium_only" or "subscriber_only";
                var thumb = isYouTube ? YouTubeUrl.ThumbnailFor(id!) : LastThumbnail(e) ?? Str(e, "thumbnail");
                entries.Add(new PlaylistEntry(id, title, url, Dbl(e, "duration"), channel, thumb, unavailable));
            }
        }

        var pid = Str(root, "id") ?? "playlist";
        return new PlaylistInfo
        {
            Id = pid,
            Title = NonEmpty(Str(root, "title")) ?? pid,
            Channel = NonEmpty(Str(root, "channel")) ?? NonEmpty(Str(root, "uploader")),
            WebpageUrl = Str(root, "webpage_url"),
            Entries = entries,
        };
    }

    private static MediaFormat? ParseFormat(JsonElement f)
    {
        if (f.ValueKind != JsonValueKind.Object) return null;
        var id = Str(f, "format_id");
        if (string.IsNullOrEmpty(id)) return null;
        return new MediaFormat
        {
            Id = id,
            Ext = Str(f, "ext"),
            Protocol = Str(f, "protocol"),
            VCodec = Str(f, "vcodec"),
            ACodec = Str(f, "acodec"),
            Width = Int(f, "width"),
            Height = Int(f, "height"),
            Fps = Dbl(f, "fps"),
            Tbr = Dbl(f, "tbr"),
            Abr = Dbl(f, "abr"),
            FileSize = Long(f, "filesize"),
            FileSizeApprox = Long(f, "filesize_approx"),
            Language = NonEmpty(Str(f, "language")),
            LanguagePreference = Int(f, "language_preference"),
            DynamicRange = Str(f, "dynamic_range"),
            FormatNote = Str(f, "format_note"),
            HasDrm = Bool(f, "has_drm"),
            AudioChannels = Int(f, "audio_channels"),
        };
    }

    private static string? LastThumbnail(JsonElement e)
    {
        if (!e.TryGetProperty("thumbnails", out var ta) || ta.ValueKind != JsonValueKind.Array) return null;
        string? best = null;
        foreach (var t in ta.EnumerateArray())
            if (Str(t, "url") is { } u) best = u; // yt-dlp는 품질 오름차순으로 정렬
        return best;
    }

    private static IReadOnlyList<string> Keys(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var o) || o.ValueKind != JsonValueKind.Object) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var p in o.EnumerateObject())
            if (p.Name != "live_chat") list.Add(p.Name);
        return list;
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static string? Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    internal static double? Dbl(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)) return d;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d)) return d;
        return null;
    }

    internal static long? Long(JsonElement e, string name)
        => Dbl(e, name) is { } d && d >= long.MinValue && d <= long.MaxValue ? (long)d : null;

    internal static int? Int(JsonElement e, string name)
        => Dbl(e, name) is { } d && d >= int.MinValue && d <= int.MaxValue ? (int)Math.Round(d) : null;

    internal static bool Bool(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>문자열 밖의 NaN / Infinity / -Infinity 토큰을 null로 바꾼다.</summary>
    internal static string ReplaceNonStandardNumbers(string json)
    {
        StringBuilder? sb = null;
        bool inString = false, escape = false;
        int last = 0;
        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; continue; }

            int len = 0;
            if (c == 'N' && string.CompareOrdinal(json, i, "NaN", 0, 3) == 0) len = 3;
            else if (c == 'I' && string.CompareOrdinal(json, i, "Infinity", 0, 8) == 0) len = 8;
            else if (c == '-' && string.CompareOrdinal(json, i, "-Infinity", 0, 9) == 0) len = 9;
            if (len == 0) continue;

            sb ??= new StringBuilder(json.Length);
            sb.Append(json, last, i - last).Append("null");
            i += len - 1;
            last = i + 1;
        }
        if (sb == null) return json;
        sb.Append(json, last, json.Length - last);
        return sb.ToString();
    }
}
