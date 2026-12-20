using System.Globalization;
using System.Text;

namespace YTDownloader.Core;

/// <summary>yt-dlp 실행에 필요한 도구 경로와 공통 설정.</summary>
public sealed class YtDlpContext
{
    public required string YtDlpPath { get; init; }
    public string? FfmpegDir { get; init; }
    public string? DenoPath { get; init; }
    public string? NodePath { get; init; }
    public string? CacheDir { get; init; }
    public string? CookieFile { get; set; }
    public string? CookieBrowser { get; init; }
}

/// <summary>
/// yt-dlp 명령 인수 생성.
/// - 사용자 설정 파일(--ignore-config)과 콘솔 코드 페이지(cp949 등)의 영향을 받지 않게 고정
/// - 사람이 읽는 출력 대신 고정 형식(--progress-template/--print)만 해석
/// - URL 앞에 "--"를 두어 '-'로 시작하는 입력이 옵션으로 해석되는 것을 차단
/// </summary>
public static class YtDlpArgs
{
    public static List<string> Common(YtDlpContext ctx)
    {
        var a = new List<string>
        {
            "--ignore-config",
            "--encoding", "utf-8",
            "--color", "never",
            "--socket-timeout", "30",
        };
        if (!string.IsNullOrEmpty(ctx.CacheDir)) { a.Add("--cache-dir"); a.Add(ctx.CacheDir); }

        // YouTube 보안 검사(자바스크립트 챌린지) 처리용 런타임
        if (!string.IsNullOrEmpty(ctx.DenoPath)) { a.Add("--js-runtimes"); a.Add("deno:" + ctx.DenoPath); }
        else if (!string.IsNullOrEmpty(ctx.NodePath)) { a.Add("--no-js-runtimes"); a.Add("--js-runtimes"); a.Add("node:" + ctx.NodePath); }

        if (!string.IsNullOrEmpty(ctx.FfmpegDir)) { a.Add("--ffmpeg-location"); a.Add(ctx.FfmpegDir); }

        if (!string.IsNullOrEmpty(ctx.CookieFile)) { a.Add("--cookies"); a.Add(ctx.CookieFile); }
        else if (!string.IsNullOrEmpty(ctx.CookieBrowser)) { a.Add("--cookies-from-browser"); a.Add(ctx.CookieBrowser); }
        return a;
    }

    /// <summary>영상이면 전체 정보, 재생목록이면 항목 목록만(빠름)을 한 번에 얻는다.</summary>
    public static List<string> Info(YtDlpContext ctx, string url)
    {
        var a = Common(ctx);
        a.AddRange(new[] { "-J", "--flat-playlist", "--no-playlist", "--", url });
        return a;
    }

    public static List<string> Download(YtDlpContext ctx, DownloadOptions o, string stagingDir, string? infoJsonPath, string url, int rateLimitKBps)
    {
        var a = Common(ctx);
        a.AddRange(new[]
        {
            "--newline", "--progress", "--progress-delta", "0.5",
            "--progress-template", YtDlpOutput.DownloadTemplate,
            "--progress-template", YtDlpOutput.PostProcessTemplate,
            "--print", YtDlpOutput.FilePrintTemplate,
            // 자막·썸네일 등 부가 작업 실패는 경고로 처리(본 영상은 계속 받음). 성공 여부는 결과 파일로 판단
            "-i",
            "--no-playlist",
            "--no-mtime",
            "--retries", "10",
            "--fragment-retries", "10",
            "--file-access-retries", "10",
            "--extractor-retries", "3",
            "--retry-sleep", "http:exp=1:20",
            "--retry-sleep", "fragment:exp=1:20",
            "-N", "3",
            // 짧은 ASCII 이름으로 받은 뒤 앱이 최종 이름으로 옮긴다(긴 경로·특수문자로 인한 ffmpeg 오류 예방)
            "-P", "home:" + stagingDir,
            "-o", "%(id)s.%(ext)s",
            "-f", string.IsNullOrWhiteSpace(o.FormatSpec) ? "bv*+ba/b" : o.FormatSpec,
        });
        if (!string.IsNullOrWhiteSpace(o.SortSpec)) { a.Add("-S"); a.Add(o.SortSpec); }

        switch (o.Kind)
        {
            case MediaKind.Mp3:
                a.AddRange(new[] { "-x", "--audio-format", "mp3", "--audio-quality", o.Mp3Bitrate.ToString(CultureInfo.InvariantCulture) + "K" });
                break;
            case MediaKind.M4a:
                a.AddRange(new[] { "-x", "--audio-format", "m4a" });
                break;
            default:
                a.AddRange(new[] { "--merge-output-format", "mp4" });
                if (o.Subtitles)
                {
                    a.Add("--write-subs");
                    if (o.AutoSubtitles) a.Add("--write-auto-subs");
                    a.Add("--sub-langs"); a.Add(BuildSubLangs(o.SubtitleLanguages));
                    a.Add("--embed-subs");
                    if (o.IsClip) AddClipSubtitleArgs(a, o);
                }
                break;
        }

        // 일부 구간만: ffmpeg가 스트림 복사로 잘라 받는다(재인코딩 없음 → 시작점은 가까운 키프레임 기준)
        if (o.IsClip) { a.Add("--download-sections"); a.Add(TimeCode.SectionArg(o.ClipStart, o.ClipEnd)); }

        if (o.EmbedMetadata) { a.Add("--embed-metadata"); a.Add("--no-embed-info-json"); }
        if (o.EmbedThumbnail) a.Add("--embed-thumbnail");
        if (rateLimitKBps > 0) { a.Add("--limit-rate"); a.Add(rateLimitKBps.ToString(CultureInfo.InvariantCulture) + "K"); }

        if (!string.IsNullOrEmpty(infoJsonPath)) { a.Add("--load-info-json"); a.Add(infoJsonPath); }
        else { a.Add("--"); a.Add(url); }
        return a;
    }

    /// <summary>
    /// 자막은 영상 전체 기준으로 받아지므로, 넣을 때 구간 시작만큼 당기고 구간 길이로 자른다.
    /// (ffmpeg 입력 1번은 영상, 2번부터 자막 파일)
    /// </summary>
    private static void AddClipSubtitleArgs(List<string> a, DownloadOptions o)
    {
        var inv = CultureInfo.InvariantCulture;
        double start = Math.Floor(o.ClipStart ?? 0);
        if (start > 0)
        {
            for (int i = 2; i <= MaxSubtitleInputs + 1; i++)
            {
                a.Add("--postprocessor-args");
                a.Add($"EmbedSubtitle+ffmpeg_i{i}:-itsoffset -{start.ToString("0", inv)}");
            }
        }
        if (o.ClipEnd is { } end && end > start)
        {
            a.Add("--postprocessor-args");
            a.Add($"EmbedSubtitle+ffmpeg_o:-t {Math.Floor(end - start).ToString("0", inv)}");
        }
    }

    private const int MaxSubtitleInputs = 12;

    /// <summary>"ko,en" → "ko,ko-.*,en,en-.*" (지역 변형 포함, 안전한 문자만)</summary>
    internal static string BuildSubLangs(string? languages)
    {
        var parts = new List<string>();
        if (string.IsNullOrWhiteSpace(languages)) languages = L.DefaultSubtitleLanguages();
        foreach (var raw in languages.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var l = raw.Trim();
            if (l.Length == 0 || l.Length > 12 || !l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) continue;
            if (!parts.Contains(l)) { parts.Add(l); parts.Add(l + "-.*"); }
        }
        if (parts.Count == 0) parts.AddRange(new[] { "en", "en-.*" });
        return string.Join(",", parts);
    }

    /// <summary>로그용 명령줄 문자열(쿠키 파일 경로 등은 그대로지만 내용은 포함되지 않음).</summary>
    public static string ToDisplayString(string exe, IEnumerable<string> args)
    {
        var sb = new StringBuilder();
        sb.Append(Quote(Path.GetFileName(exe)));
        foreach (var a in args) sb.Append(' ').Append(Quote(a));
        return sb.ToString();
    }

    private static string Quote(string s)
        => s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '"', '|', '&', '<', '>', '^', '%' }) < 0
            ? s
            : "\"" + s.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
