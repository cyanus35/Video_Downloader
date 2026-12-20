namespace YTDownloader.Core;

public sealed record PreviousSession(bool UncleanExit, DateTime? StartedAt, string? CrashReport);

/// <summary>
/// 실행 중임을 표시하는 파일로 지난 실행이 정상 종료됐는지 판단한다.
/// 정상 종료 시 파일을 지우므로, 다음 실행 때 남아 있으면 강제 종료/충돌/전원 차단을 의미한다.
/// </summary>
public static class SessionMarker
{
    public static PreviousSession CheckAndCreate()
    {
        var path = AppPaths.SessionMarkerFile;
        bool unclean = File.Exists(path);
        DateTime? started = null;
        string? crash = null;
        if (unclean)
        {
            try { started = File.GetLastWriteTime(path); } catch { }
            try
            {
                var dir = AppPaths.CrashDir;
                if (Directory.Exists(dir))
                {
                    crash = new DirectoryInfo(dir).GetFiles("crash-*.txt")
                        .Where(f => started == null || f.LastWriteTime >= started.Value.AddSeconds(-5))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Select(f => f.FullName)
                        .FirstOrDefault();
                }
            }
            catch { }
        }
        try { File.WriteAllText(path, $"{Environment.ProcessId}|{DateTime.Now:O}"); } catch { }
        return new PreviousSession(unclean, started, crash);
    }

    public static void Remove()
    {
        try { File.Delete(AppPaths.SessionMarkerFile); } catch { }
    }
}
