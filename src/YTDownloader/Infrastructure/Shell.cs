using System.Diagnostics;
using System.IO;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>탐색기·기본 브라우저·연결 프로그램으로 열기.</summary>
public static class Shell
{
    /// <summary>http/https 주소만 기본 브라우저로 연다(다른 스킴 실행 방지).</summary>
    public static bool OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            Log.Warn($"열 수 없는 주소: {url}");
            return false;
        }
        return Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public static bool OpenFile(string path)
    {
        if (!File.Exists(path)) return false;
        return Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public static bool OpenFolder(string dir)
    {
        try { Directory.CreateDirectory(dir); } catch { }
        if (!Directory.Exists(dir)) return false;
        return Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
    }

    /// <summary>탐색기에서 파일을 선택한 상태로 연다. 파일이 없으면 폴더만 연다.</summary>
    public static bool ShowInFolder(string path)
    {
        if (File.Exists(path))
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false, Arguments = $"/select,\"{path}\"" };
            return Start(psi);
        }
        var dir = Path.GetDirectoryName(path);
        return dir != null && OpenFolder(dir);
    }

    private static bool Start(ProcessStartInfo psi)
    {
        try
        {
            using var p = Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"열기 실패: {psi.FileName} {psi.Arguments}", ex);
            return false;
        }
    }
}
