using System.Runtime.InteropServices;

namespace YTDownloader.Core;

/// <summary>
/// 앱이 사용하는 모든 경로.
/// 실행 파일 옆에 portable.txt가 있으면 실행 폴더의 data 폴더(포터블 모드)를,
/// 아니면 %LOCALAPPDATA%\VideoDownloader를 사용한다.
/// </summary>
public static class AppPaths
{
    public const string AppFolderName = "VideoDownloader";
    public const string PortableMarker = "portable.txt";
    private static string? _dataDir;

    public static string BaseDir { get; } = AppContext.BaseDirectory;
    public static bool IsPortable { get; private set; }
    public static bool IsInitialized => _dataDir != null;

    public static string DataDir => _dataDir ?? throw new InvalidOperationException("AppPaths.Initialize()가 먼저 호출되어야 합니다.");
    public static string LogsDir => Path.Combine(DataDir, "logs");
    public static string CrashDir => Path.Combine(DataDir, "logs", "crash");
    public static string ToolsDir => Path.Combine(DataDir, "tools");
    public static string WebViewDataDir => Path.Combine(DataDir, "webview");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string YtDlpCacheDir => Path.Combine(CacheDir, "yt-dlp");
    public static string InfoCacheDir => Path.Combine(CacheDir, "info");
    public static string TempDir => Path.Combine(DataDir, "temp");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string HistoryFile => Path.Combine(DataDir, "downloads.json");
    public static string SessionMarkerFile => Path.Combine(DataDir, "session.lock");

    public static void Initialize(string? overrideDataDir = null)
    {
        if (overrideDataDir != null)
        {
            Directory.CreateDirectory(overrideDataDir);
            _dataDir = overrideDataDir;
            return;
        }

        if (File.Exists(Path.Combine(BaseDir, PortableMarker)))
        {
            var portable = Path.Combine(BaseDir, "data");
            if (TryEnsureWritable(portable))
            {
                _dataDir = portable;
                IsPortable = true;
                return;
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            var dir = Path.Combine(local, AppFolderName);
            if (TryEnsureWritable(dir))
            {
                _dataDir = dir;
                return;
            }
        }

        // 최후의 수단
        var temp = Path.Combine(Path.GetTempPath(), AppFolderName);
        Directory.CreateDirectory(temp);
        _dataDir = temp;
    }

    public static bool TryEnsureWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write-test-{Environment.ProcessId}-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    public static string? GetDownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(FolderIdDownloads, 0, IntPtr.Zero, out var p) == 0 && p != IntPtr.Zero)
            {
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
        }
        catch { }
        return null;
    }

    public static string GetDefaultDownloadFolder()
    {
        var downloads = GetDownloadsFolder();
        if (string.IsNullOrEmpty(downloads))
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            downloads = Path.Combine(profile, "Downloads");
        }
        return downloads;
    }
}
