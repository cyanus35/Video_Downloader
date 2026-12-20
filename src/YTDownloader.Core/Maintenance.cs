namespace YTDownloader.Core;

/// <summary>시작 시 정리 작업(백그라운드)과 캐시 관리.</summary>
public static class Maintenance
{
    /// <summary>
    /// 남은 임시 파일 정리. 앱 시작 몇 초 뒤 백그라운드 스레드에서 호출.
    /// </summary>
    /// <param name="downloadFolders">임시 폴더(.ytdl-staging)를 검사할 저장 폴더들</param>
    /// <param name="keepStagingDirs">이어받기를 위해 남겨야 하는 임시 폴더(실패/중단 항목)</param>
    public static void RunStartupCleanup(ToolManager tools, IEnumerable<string> downloadFolders, IReadOnlyCollection<string> keepStagingDirs)
    {
        try
        {
            CookieHelper.DeleteLeftovers(AppPaths.TempDir);
            int info = DeleteOldFiles(AppPaths.InfoCacheDir, "*.json", TimeSpan.FromDays(1));
            int temp = DeleteOldFiles(AppPaths.TempDir, "*", TimeSpan.FromDays(3));
            tools.CleanupLeftovers();
            int staging = CleanOrphanStaging(downloadFolders, keepStagingDirs, TimeSpan.FromDays(2));
            if (info + temp + staging > 0)
                Log.Info($"정리: 정보 캐시 {info}개, 임시 파일 {temp}개, 남은 임시 폴더 {staging}개 삭제");
        }
        catch (Exception ex)
        {
            Log.Warn("시작 정리 작업 오류", ex);
        }
    }

    public static int DeleteOldFiles(string dir, string pattern, TimeSpan maxAge)
    {
        int count = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            var cutoff = DateTime.UtcNow - maxAge;
            foreach (var f in Directory.EnumerateFiles(dir, pattern))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(f) < cutoff)
                    {
                        File.Delete(f);
                        count++;
                    }
                }
                catch { }
            }
        }
        catch { }
        return count;
    }

    private static int CleanOrphanStaging(IEnumerable<string> folders, IReadOnlyCollection<string> keep, TimeSpan maxAge)
    {
        int count = 0;
        var keepSet = new HashSet<string>(keep.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var root = Path.Combine(folder, DownloadManager.StagingFolderName);
                if (!Directory.Exists(root)) continue;
                var cutoff = DateTime.UtcNow - maxAge;
                foreach (var d in Directory.EnumerateDirectories(root))
                {
                    if (keepSet.Contains(Normalize(d))) continue;
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(d) < cutoff)
                        {
                            Directory.Delete(d, recursive: true);
                            count++;
                        }
                    }
                    catch { }
                }
                if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
            }
            catch { }
        }
        return count;
    }

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
        catch { return path; }
    }

    public static long GetDirectorySize(string dir)
    {
        long total = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try { total += f.Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    /// <summary>yt-dlp 캐시(서명 해독 정보 등) 삭제. 추출 오류가 계속될 때 도움이 된다.</summary>
    public static long ClearYtDlpCache()
    {
        var dir = AppPaths.YtDlpCacheDir;
        long size = GetDirectorySize(dir);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Log.Info($"yt-dlp 캐시 삭제 ({Fmt.Bytes(size)})");
        }
        catch (Exception ex)
        {
            Log.Warn("yt-dlp 캐시 삭제 실패", ex);
        }
        return size;
    }
}
