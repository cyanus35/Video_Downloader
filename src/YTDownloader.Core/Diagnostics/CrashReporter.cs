using System.Text;

namespace YTDownloader.Core;

/// <summary>처리되지 않은 예외가 발생했을 때 진단 정보와 최근 로그를 담은 보고서 파일을 남긴다.</summary>
public static class CrashReporter
{
    private const int KeepReports = 20;

    public static string? Write(Exception ex, string source, bool terminating)
    {
        try
        {
            var dir = AppPaths.IsInitialized
                ? AppPaths.CrashDir
                : Path.Combine(Path.GetTempPath(), "VideoDownloader-crash");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");

            var sb = new StringBuilder();
            sb.AppendLine("==== Video Downloader 오류 보고서 ====");
            sb.AppendLine($"발생 시각: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"발생 위치: {source}{(terminating ? " (프로그램이 종료됨)" : "")}");
            sb.AppendLine();
            sb.Append(SystemInfo.GetSummary());
            sb.AppendLine();
            sb.AppendLine("---- 예외 정보 ----");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();
            sb.AppendLine("---- 최근 로그 ----");
            foreach (var line in Log.GetRecentLines()) sb.AppendLine(line);

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            Prune(dir);
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static void Prune(string dir)
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles("crash-*.txt")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(KeepReports);
            foreach (var f in files)
            {
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }
}
