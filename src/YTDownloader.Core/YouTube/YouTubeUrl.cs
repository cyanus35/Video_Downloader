using System.Text.RegularExpressions;

namespace YTDownloader.Core;

public enum LinkKind { None, Video, Playlist }

public sealed record YouTubeLink(LinkKind Kind, string? VideoId, string? PlaylistId)
{
    public string? CanonicalVideoUrl => VideoId == null ? null : $"https://www.youtube.com/watch?v={VideoId}";
    public string? CanonicalPlaylistUrl => PlaylistId == null ? null : $"https://www.youtube.com/playlist?list={PlaylistId}";
    public bool HasDownloadablePlaylist => PlaylistId != null && YouTubeUrl.IsDownloadablePlaylistId(PlaylistId);

    /// <summary>내장 화면에서 열 주소(재생목록 정보 유지).</summary>
    public string BrowseUrl => VideoId == null
        ? CanonicalPlaylistUrl ?? "https://www.youtube.com/"
        : PlaylistId == null ? CanonicalVideoUrl! : $"{CanonicalVideoUrl}&list={PlaylistId}";

    public string? ThumbnailUrl => VideoId == null ? null : YouTubeUrl.ThumbnailFor(VideoId);
}

/// <summary>YouTube 주소 해석. watch / youtu.be / shorts / live / embed / music / 모바일 / 재생목록 형태를 지원한다.</summary>
public static partial class YouTubeUrl
{
    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{2,80}$")]
    private static partial Regex PlaylistIdRegex();

    [GeneratedRegex(@"(?:https?://)?(?:[a-z0-9-]+\.)*(?:youtube\.com|youtu\.be|youtube-nocookie\.com)/[^\s""'<>]*", RegexOptions.IgnoreCase)]
    private static partial Regex UrlInTextRegex();

    [GeneratedRegex(@"^\(\d+\)\s*")]
    private static partial Regex NotificationPrefixRegex();

    public static bool IsVideoId(string? s) => s != null && VideoIdRegex().IsMatch(s);

    public static string ThumbnailFor(string videoId) => $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg";

    public static bool IsYouTubeHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        return host is "youtu.be" or "youtube.com" or "youtube-nocookie.com"
               || host.EndsWith(".youtube.com", StringComparison.Ordinal)
               || host.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal);
    }

    /// <summary>자동 생성 믹스(RD…)는 끝이 없으므로 재생목록 전체 받기 대상에서 제외.</summary>
    public static bool IsDownloadablePlaylistId(string id)
        => PlaylistIdRegex().IsMatch(id) && !id.StartsWith("RD", StringComparison.Ordinal);

    public static bool TryParse(string? input, out YouTubeLink link)
    {
        link = new YouTubeLink(LinkKind.None, null, null);
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim();
        if (s.Length > 4096) return false;
        if (!s.Contains("://", StringComparison.Ordinal))
            s = s.StartsWith("//", StringComparison.Ordinal) ? "https:" + s : "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        var host = uri.Host.ToLowerInvariant();
        if (!IsYouTubeHost(host)) return false;

        var query = ParseQuery(uri.Query);
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? videoId = null;
        query.TryGetValue("list", out var list);

        if (host == "youtu.be")
        {
            if (segments.Length >= 1) videoId = segments[0];
        }
        else if (segments.Length >= 1)
        {
            switch (segments[0].ToLowerInvariant())
            {
                case "watch":
                    query.TryGetValue("v", out videoId);
                    break;
                case "shorts":
                case "live":
                case "embed":
                case "v":
                case "e":
                    if (segments.Length >= 2 && !segments[1].Equals("videoseries", StringComparison.OrdinalIgnoreCase))
                        videoId = segments[1];
                    break;
                case "attribution_link":
                    if (query.TryGetValue("u", out var inner) && inner.StartsWith('/'))
                        return TryParse("https://www.youtube.com" + inner, out link);
                    break;
            }
        }

        if (!IsVideoId(videoId)) videoId = null;
        if (list != null && !PlaylistIdRegex().IsMatch(list)) list = null;

        if (videoId != null)
        {
            link = new YouTubeLink(LinkKind.Video, videoId, list);
            return true;
        }
        if (list != null && segments.Length >= 1 &&
            (segments[0].Equals("playlist", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase)))
        {
            link = new YouTubeLink(LinkKind.Playlist, null, list);
            return true;
        }
        return false;
    }

    public static string SearchUrl(string query)
        => "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query.Trim());

    /// <summary>명시적인 http/https 주소인지(검색어와 구분).</summary>
    public static bool TryGetHttpUrl(string? input, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim();
        if (s.Contains(' ', StringComparison.Ordinal)) return false;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        uri = u;
        return true;
    }

    /// <summary>클립보드 등 임의의 글에서 첫 번째 YouTube 주소를 찾는다.</summary>
    public static string? FindFirstYouTubeUrl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = UrlInTextRegex().Match(text);
        return m.Success ? m.Value.TrimEnd('.', ',', ')', ']', '>', '"', '\'', '!', '?') : null;
    }

    /// <summary>"(3) 제목 - YouTube" → "제목"</summary>
    public static string? CleanPageTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var t = NotificationPrefixRegex().Replace(title.Trim(), "");
        if (t.EndsWith(" - YouTube", StringComparison.Ordinal)) t = t[..^" - YouTube".Length];
        t = t.Trim();
        return t.Length == 0 || t == "YouTube" ? null : t;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query)) return result;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? part : part[..eq]).Replace('+', ' '));
            var value = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            result.TryAdd(key, value);
        }
        return result;
    }
}
