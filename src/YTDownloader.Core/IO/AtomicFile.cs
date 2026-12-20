using System.Text;

namespace YTDownloader.Core;

/// <summary>
/// 전원 차단/강제 종료 중에도 파일이 반쯤 쓰인 채로 남지 않도록
/// 임시 파일에 먼저 쓰고 교체하는 방식으로 저장한다.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string content)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        var bytes = Utf8NoBom.GetBytes(content);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }

        try
        {
            if (File.Exists(full)) File.Replace(tmp, full, null, ignoreMetadataErrors: true);
            else File.Move(tmp, full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // 일부 파일 시스템(FAT32/네트워크 드라이브)은 Replace를 지원하지 않음
            File.Copy(tmp, full, overwrite: true);
            try { File.Delete(tmp); } catch { }
        }
    }
}
