using System.Runtime.InteropServices;
using System.Windows;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>클립보드 쓰기(다른 프로그램이 잠시 잡고 있으면 몇 번 재시도).</summary>
public static class ClipboardUtil
{
    public static bool TrySetText(string text)
    {
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (ExternalException ex) when (attempt < 4)
            {
                Log.Debug($"클립보드 쓰기 재시도 {attempt}: {ex.Message}");
                Thread.Sleep(80 * attempt);
            }
            catch (Exception ex)
            {
                Log.Warn("클립보드에 복사하지 못했습니다.", ex);
                return false;
            }
        }
        return false;
    }
}
