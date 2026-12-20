using System.Globalization;

namespace YTDownloader.Core;

/// <summary>구간 지정에 쓰는 시각 문자열("1:02:03", "2:30", "95") 해석과 표시. 초 단위(정수)로 다룬다.</summary>
public static class TimeCode
{
    /// <summary>"h:mm:ss" / "m:ss" / "s" (소수점 이하는 버림). 분·초 칸은 60 미만이어야 한다.</summary>
    public static bool TryParse(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('：', ':');
        var parts = s.Split(':');
        if (parts.Length > 3) return false;

        double total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i].Trim();
            bool last = i == parts.Length - 1;
            if (p.Length == 0 || p.Length > 9) return false;
            double v;
            if (last)
            {
                if (!double.TryParse(p.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)) return false;
                v = Math.Floor(v);
            }
            else
            {
                if (!p.All(char.IsAsciiDigit)) return false;
                v = long.Parse(p, CultureInfo.InvariantCulture);
            }
            if (i > 0 && v >= 60) return false;
            total = total * 60 + v;
        }
        if (!double.IsFinite(total) || total > 100 * 3600) return false;
        seconds = total;
        return true;
    }

    /// <summary>길이가 1시간 이상이면 "h:mm:ss", 아니면 "m:ss".</summary>
    public static string Format(double seconds, double? duration = null)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        bool hours = t.TotalHours >= 1 || duration >= 3600;
        return hours
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>파일 이름에 붙이는 구간 표시: " (1.05-3.00)" (':'는 파일 이름에 못 쓰므로 '.')</summary>
    public static string FileSuffix(double start, double end, double? duration = null)
        => " (" + Format(start, duration).Replace(':', '.') + "-" + Format(end, duration).Replace(':', '.') + ")";

    /// <summary>yt-dlp --download-sections 값: "*60-180", 끝이 없으면 "*60-inf"</summary>
    public static string SectionArg(double? start, double? end)
        => "*" + Math.Floor(start ?? 0).ToString("0", CultureInfo.InvariantCulture) + "-"
           + (end is { } e ? Math.Floor(e).ToString("0", CultureInfo.InvariantCulture) : "inf");
}
