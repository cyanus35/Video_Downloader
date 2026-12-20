using System.IO;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>앱 전역 서비스(설정, 구성 요소, 정보 조회, 다운로드).</summary>
public static class AppServices
{
    public static AppSettings Settings { get; private set; } = new();
    public static ToolManager Tools { get; private set; } = null!;
    public static VideoInfoService Info { get; private set; } = null!;
    public static DownloadManager Downloads { get; private set; } = null!;

    public static void Initialize(SynchronizationContext uiContext)
    {
        Settings = SettingsStore.Load();
        Settings.Normalize();
        L.Apply(Settings.Language);
        Log.MinLevel = Settings.VerboseLogging ? LogLevel.Debug : LogLevel.Info;

        Tools = new ToolManager(AppPaths.ToolsDir, Path.Combine(AppPaths.BaseDir, "tools"), AppPaths.TempDir, AppPaths.YtDlpCacheDir);
        Info = new VideoInfoService(Tools, () => Settings, AppPaths.InfoCacheDir, AppPaths.TempDir);
        Downloads = new DownloadManager(Tools, () => Settings, uiContext, AppPaths.HistoryFile);
    }

    public static void SaveSettings()
    {
        if (!SettingsStore.Save(Settings)) Log.Warn("설정을 저장하지 못했습니다.");
    }

    /// <summary>설정 창에서 확인을 누르면 새 설정으로 교체.</summary>
    public static void ReplaceSettings(AppSettings settings)
    {
        settings.Normalize();
        Settings = settings;
        Log.MinLevel = settings.VerboseLogging ? LogLevel.Debug : LogLevel.Info;
        SaveSettings();
        Downloads.Pump();
    }
}
