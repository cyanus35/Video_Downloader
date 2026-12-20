using System.ComponentModel;

namespace YTDownloader.Core;

/// <summary>오류 메시지와 함께 사용자에게 제안할 해결 방법.</summary>
public enum ErrorHint
{
    None,
    Retry,
    UpdateYtDlp,
    UseCookies,
    InstallTools,
    ChangeFormat,
    Network,
    DiskFull,
    PathProblem,
    Unavailable,
    Antivirus,
    LiveStream,
}

public sealed record ErrorInfo(string Message, ErrorHint Hint, string? Detail = null);

public sealed class YtDlpException : Exception
{
    public YtDlpException(ErrorInfo info) : base(info.Message) => Info = info;
    public ErrorInfo Info { get; }
}

/// <summary>프로세스(yt-dlp/ffmpeg 등)를 시작하지 못했을 때.</summary>
public sealed class ProcessStartException : Exception
{
    public ProcessStartException(string fileName, Win32Exception inner)
        : base(L.F("{0} 실행 실패: {1} (코드 {2})", Path.GetFileName(fileName), inner.Message, inner.NativeErrorCode), inner)
    {
        FileName = fileName;
        NativeErrorCode = inner.NativeErrorCode;
    }

    public string FileName { get; }
    public int NativeErrorCode { get; }
}

/// <summary>yt-dlp 오류 출력을 사용자가 이해할 수 있는 한국어 메시지와 해결 방법으로 분류한다.</summary>
public static class YtDlpErrors
{
    private sealed record Rule(string[] Patterns, string Message, ErrorHint Hint);

    private static readonly Rule[] Rules =
    {
        new(new[] { "confirm your age", "age-restricted", "age restricted", "inappropriate for some users" },
            L.T("연령 제한 영상입니다. [설정 > 고급]에서 '로그인 쿠키 사용'을 켜고, 내장 화면에서 YouTube에 로그인한 뒤 다시 시도하세요."), ErrorHint.UseCookies),
        new(new[] { "not a bot", "confirm you’re not", "confirm you're not" },
            L.T("YouTube가 자동 요청으로 의심해 막았습니다. 잠시 후 다시 시도하거나 [설정 > 고급]에서 '로그인 쿠키 사용'을 켜 보세요."), ErrorHint.UseCookies),
        new(new[] { "members-only", "members only", "join this channel", "available to this channel's members" },
            L.T("채널 멤버십 전용 영상입니다. 멤버십에 가입된 계정으로 로그인하고 '로그인 쿠키 사용'을 켜야 받을 수 있습니다."), ErrorHint.UseCookies),
        new(new[] { "private video", "video is private" },
            L.T("비공개 영상이라 받을 수 없습니다."), ErrorHint.Unavailable),
        new(new[] { "drm protected", "drm-protected" },
            L.T("DRM(저작권 보호)이 걸린 영상이라 받을 수 없습니다."), ErrorHint.Unavailable),
        new(new[] { "live event will begin", "premieres in", "will begin in", "this live event" },
            L.T("아직 시작하지 않은 라이브/최초 공개 영상입니다. 시작한 뒤 다시 시도하세요."), ErrorHint.LiveStream),
        new(new[] { "not available in your country", "blocked it in your country", "available in your country", "geo restrict", "geo-restrict" },
            L.T("현재 지역에서 볼 수 없는 영상입니다."), ErrorHint.Unavailable),
        new(new[] { "video unavailable", "this video is unavailable", "has been removed", "no longer available",
                    "account associated with this video has been terminated", "video has been deleted", "this video is not available" },
            L.T("영상을 볼 수 없습니다. 삭제되었거나 비공개로 바뀌었을 수 있습니다."), ErrorHint.Unavailable),
        new(new[] { "requested format is not available", "requested format not available" },
            L.T("선택한 화질/형식을 지금 받을 수 없습니다. 다른 화질을 선택하세요."), ErrorHint.ChangeFormat),
        new(new[] { "ffmpeg not found", "ffmpeg is not installed", "ffprobe and ffmpeg not found", "ffprobe not found", "merging of multiple formats but ffmpeg" },
            L.T("FFmpeg가 없어 영상과 오디오를 합칠 수 없습니다. 구성 요소를 설치하세요."), ErrorHint.InstallTools),
        // "ejs" 단독은 영상 ID·주소(예: "...xEjS...")에도 우연히 들어 있어 429/디스크 부족 등을 잘못 분류했다 → 실제 안내 문구로 한정
        new(new[] { "no supported javascript runtime", "javascript runtime", "challenge solving failed", "challenge solver", "n challenge",
                    "jsc provider", "wiki/ejs", "yt-dlp-ejs", "ejs:github", "ejs:npm" },
            L.T("YouTube 보안 검사를 처리하지 못했습니다. yt-dlp를 업데이트하고 구성 요소(Deno)를 설치하세요."), ErrorHint.UpdateYtDlp),
        new(new[] { "http error 403", "403: forbidden", "403 forbidden" },
            L.T("YouTube가 다운로드를 거부했습니다(HTTP 403). yt-dlp를 업데이트한 뒤 다시 시도하세요."), ErrorHint.UpdateYtDlp),
        new(new[] { "http error 429", "too many requests" },
            L.T("요청이 너무 많아 YouTube가 잠시 막았습니다(HTTP 429). 몇 분 뒤 다시 시도하세요."), ErrorHint.Retry),
        new(new[] { "no space left", "errno 28", "winerror 112", "not enough space on the disk", "disk full" },
            L.T("디스크 공간이 부족합니다. 공간을 확보하거나 다른 저장 폴더를 선택하세요."), ErrorHint.DiskFull),
        new(new[] { "winerror 206", "filename or extension is too long", "file name too long", "errno 36", "path too long" },
            L.T("파일 경로가 너무 깁니다. 저장 폴더를 더 짧은 경로로 바꾸세요."), ErrorHint.PathProblem),
        new(new[] { "winerror 32", "being used by another process" },
            L.T("파일이 다른 프로그램(백신 등)에서 사용 중입니다. 잠시 후 다시 시도하세요."), ErrorHint.Retry),
        new(new[] { "permission denied", "winerror 5]", "errno 13", "access is denied" },
            L.T("저장 폴더에 쓸 권한이 없습니다. 다른 폴더를 선택하거나 백신의 '랜섬웨어 보호(폴더 접근 제어)' 설정을 확인하세요."), ErrorHint.PathProblem),
        // 네트워크 오류는 "Unable to download API page: <urlopen error … getaddrinfo failed>"처럼
        // 일반 추출 실패 문구와 함께 나오므로 그보다 먼저 판정한다(인터넷이 끊겼는데 업데이트를 권하지 않도록).
        new(new[] { "getaddrinfo failed", "name or service not known", "failed to resolve", "temporary failure in name resolution",
                    "timed out", "connection reset", "connection refused", "network is unreachable", "winerror 10060", "winerror 10054",
                    "winerror 10061", "winerror 10051", "remote end closed connection", "incompleteread", "connection aborted",
                    "certificate verify failed", "unable to connect", "ssl: " },
            L.T("네트워크 오류입니다. 인터넷 연결을 확인한 뒤 다시 시도하세요."), ErrorHint.Network),
        new(new[] { "unable to extract", "nsig extraction failed", "failed to extract any player response", "unable to download api page",
                    "signature extraction failed", "please report this issue", "incomplete data received", "unable to download video data",
                    "some formats may be missing", "only images are available" },
            L.T("YouTube 변경으로 정보를 가져오지 못했습니다. yt-dlp를 업데이트한 뒤 다시 시도하세요."), ErrorHint.UpdateYtDlp),
        new(new[] { "unsupported url", "is not a valid url" },
            L.T("지원하지 않는 주소입니다."), ErrorHint.None),
        new(new[] { "postprocessing", "conversion failed", "ffmpeg exited with code", "error opening output", "invalid data found when processing input" },
            L.T("영상 후처리(합치기/변환) 중 오류가 발생했습니다. 다른 화질이나 형식으로 다시 시도해 보세요."), ErrorHint.ChangeFormat),
    };

    public static ErrorInfo Classify(IReadOnlyList<string> stderr, int exitCode)
    {
        var errorLines = stderr.Where(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)).ToList();
        var detail = BuildDetail(stderr, exitCode);

        var primary = errorLines.Count > 0 ? string.Join("\n", errorLines).ToLowerInvariant() : null;
        if (primary != null && Match(primary) is { } r1) return new ErrorInfo(r1.Message, r1.Hint, detail);

        var all = string.Join("\n", stderr).ToLowerInvariant();
        if (all.Length > 0 && Match(all) is { } r2) return new ErrorInfo(r2.Message, r2.Hint, detail);

        var last = errorLines.LastOrDefault() ?? stderr.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        var shortText = last == null ? L.F("yt-dlp가 비정상 종료되었습니다(종료 코드 {0}).", exitCode) : Shorten(StripPrefix(last), 220);
        return new ErrorInfo(L.F("다운로드 중 오류가 발생했습니다: {0}", shortText), ErrorHint.Retry, detail);
    }

    public static ErrorInfo FromException(Exception ex) => ex switch
    {
        YtDlpException y => y.Info,
        ProcessStartException p => FromStartError(p),
        OperationCanceledException => new ErrorInfo(L.T("작업이 취소되었습니다."), ErrorHint.None),
        UnauthorizedAccessException => new ErrorInfo(L.T("파일이나 폴더에 접근할 권한이 없습니다: ") + ex.Message, ErrorHint.PathProblem, ex.ToString()),
        PathTooLongException => new ErrorInfo(L.T("파일 경로가 너무 깁니다. 저장 폴더를 더 짧은 경로로 바꾸세요."), ErrorHint.PathProblem, ex.ToString()),
        IOException io when IsDiskFull(io) => new ErrorInfo(L.T("디스크 공간이 부족합니다."), ErrorHint.DiskFull, ex.ToString()),
        HttpRequestException => new ErrorInfo(L.T("네트워크 오류입니다. 인터넷 연결을 확인하세요: ") + ex.Message, ErrorHint.Network, ex.ToString()),
        _ => new ErrorInfo(L.T("예기치 않은 오류: ") + ex.Message, ErrorHint.Retry, ex.ToString()),
    };

    public static bool IsDiskFull(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code is 112 or 39; // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
    }

    private static ErrorInfo FromStartError(ProcessStartException p)
    {
        var name = Path.GetFileName(p.FileName);
        return p.NativeErrorCode switch
        {
            2 or 3 => new ErrorInfo(L.F("{0} 파일을 찾을 수 없습니다. 백신이 삭제했을 수 있습니다. 구성 요소를 다시 설치하세요.", name), ErrorHint.InstallTools, p.ToString()),
            5 => new ErrorInfo(L.F("{0} 실행이 차단되었습니다. 백신/보안 프로그램의 예외 목록에 앱 폴더를 추가해 주세요.", name), ErrorHint.Antivirus, p.ToString()),
            225 or 226 => new ErrorInfo(L.F("백신 프로그램이 {0}을(를) 차단했습니다. 앱 폴더를 백신 예외로 등록한 뒤 구성 요소를 다시 설치하세요.", name), ErrorHint.Antivirus, p.ToString()),
            193 or 216 => new ErrorInfo(L.F("{0} 파일이 손상되었습니다. 구성 요소를 다시 설치하세요.", name), ErrorHint.InstallTools, p.ToString()),
            1260 => new ErrorInfo(L.F("그룹 정책 때문에 {0}을(를) 실행할 수 없습니다.", name), ErrorHint.Antivirus, p.ToString()),
            _ => new ErrorInfo(L.F("{0}을(를) 실행하지 못했습니다: {1}", name, p.InnerException?.Message), ErrorHint.InstallTools, p.ToString()),
        };
    }

    private static Rule? Match(string text)
    {
        foreach (var rule in Rules)
            foreach (var pattern in rule.Patterns)
                if (text.Contains(pattern, StringComparison.Ordinal))
                    return rule;
        return null;
    }

    private static string BuildDetail(IReadOnlyList<string> stderr, int exitCode)
    {
        var tail = stderr.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(20).ToList();
        tail.Add(L.F("(종료 코드 {0})", exitCode));
        return string.Join(Environment.NewLine, tail);
    }

    private static string StripPrefix(string line)
    {
        var s = line.Trim();
        if (s.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)) s = s[6..].Trim();
        // "[youtube] abcdefghijk: 메시지" → "메시지"
        if (s.StartsWith('['))
        {
            var close = s.IndexOf(']');
            if (close > 0)
            {
                s = s[(close + 1)..].Trim();
                var colon = s.IndexOf(": ", StringComparison.Ordinal);
                if (colon > 0 && colon < 40) s = s[(colon + 2)..];
            }
        }
        return s;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
