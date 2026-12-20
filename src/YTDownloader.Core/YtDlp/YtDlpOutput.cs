using System.Globalization;

namespace YTDownloader.Core;

public abstract record YtDlpEvent;

/// <param name="Total">정확한 전체 크기, 없으면 추정치</param>
public sealed record ProgressEvent(
    string Status, long? Downloaded, long? Total, double? Speed, double? Eta,
    string? FormatId, int? FragmentIndex, int? FragmentCount) : YtDlpEvent;

public sealed record PostProcessEvent(string Status, string Processor) : YtDlpEvent;

public sealed record FinalFileEvent(string Path) : YtDlpEvent;

/// <summary>
/// yt-dlp의 사람이 읽는 출력은 버전마다 바뀔 수 있으므로,
/// --progress-template / --print 로 기계가 읽기 쉬운 고정 형식을 출력하게 하고 이를 해석한다.
/// (진행률은 stdout, 후처리 진행은 quiet 모드에서 stderr로 나오므로 두 스트림 모두 해석)
/// </summary>
public static class YtDlpOutput
{
    public const string ProgressTag = "__YTD_P__|";
    public const string PostProcessTag = "__YTD_PP__|";
    public const string FileTag = "__YTD_F__|";

    public const string DownloadTemplate =
        "download:" + ProgressTag +
        "%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|" +
        "%(progress.speed)s|%(progress.eta)s|%(info.format_id)s|%(progress.fragment_index)s|%(progress.fragment_count)s";

    public const string PostProcessTemplate = "postprocess:" + PostProcessTag + "%(progress.status)s|%(progress.postprocessor)s";

    public const string FilePrintTemplate = "after_move:" + FileTag + "%(filepath)s";

    public static YtDlpEvent? Parse(string? line)
    {
        if (string.IsNullOrEmpty(line)) return null;

        int i = line.IndexOf(ProgressTag, StringComparison.Ordinal);
        if (i >= 0) return ParseProgress(line[(i + ProgressTag.Length)..]);

        i = line.IndexOf(PostProcessTag, StringComparison.Ordinal);
        if (i >= 0)
        {
            var parts = line[(i + PostProcessTag.Length)..].Split('|', 2);
            return parts.Length == 2 ? new PostProcessEvent(parts[0].Trim(), parts[1].Trim()) : null;
        }

        i = line.IndexOf(FileTag, StringComparison.Ordinal);
        if (i >= 0)
        {
            var path = line[(i + FileTag.Length)..].Trim();
            return path.Length > 0 && path != "NA" ? new FinalFileEvent(path) : null;
        }
        return null;
    }

    private static ProgressEvent? ParseProgress(string s)
    {
        var f = s.Split('|');
        if (f.Length < 6) return null;
        var status = f[0].Trim();
        var downloaded = Long(f[1]);
        var total = Long(f[2]) ?? Long(f[3]);
        var speed = Dbl(f[4]);
        var eta = Dbl(f[5]);
        var formatId = f.Length > 6 ? NullIfNa(f[6]) : null;
        var fragIndex = f.Length > 7 ? (int?)Long(f[7]) : null;
        var fragCount = f.Length > 8 ? (int?)Long(f[8]) : null;
        return new ProgressEvent(status, downloaded, total, speed, eta, formatId, fragIndex, fragCount);
    }

    private static string? NullIfNa(string v)
    {
        v = v.Trim();
        return v.Length == 0 || v == "NA" || v == "None" || v == "null" ? null : v;
    }

    private static double? Dbl(string v)
        => NullIfNa(v) is { } t && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? d
            : null;

    private static long? Long(string v)
        => Dbl(v) is { } d && d >= 0 && d < 9e18 ? (long)d : null;
}
