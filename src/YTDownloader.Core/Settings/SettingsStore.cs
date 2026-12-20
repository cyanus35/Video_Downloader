using System.Text;
using System.Text.Json;

namespace YTDownloader.Core;

public static class SettingsStore
{
    private static readonly object Gate = new();

    public static AppSettings Load() => Load(AppPaths.SettingsFile);

    public static AppSettings Load(string path)
    {
        AppSettings? settings = null;
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path, Encoding.UTF8);
                settings = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("설정 파일을 읽을 수 없어 기본값을 사용합니다(손상된 파일은 백업해 둡니다).", ex);
            BackupCorrupt(path);
        }
        settings ??= new AppSettings();
        settings.Normalize();
        return settings;
    }

    public static bool Save(AppSettings settings) => Save(AppPaths.SettingsFile, settings);

    public static bool Save(string path, AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
            lock (Gate) AtomicFile.WriteAllText(path, json);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("설정을 저장하지 못했습니다.", ex);
            return false;
        }
    }

    private static void BackupCorrupt(string path)
    {
        try
        {
            if (File.Exists(path)) File.Copy(path, $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
        }
        catch { }
    }
}
