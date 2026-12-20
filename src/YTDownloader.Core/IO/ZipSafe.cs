using System.IO.Compression;

namespace YTDownloader.Core;

/// <summary>경로 조작(Zip Slip)을 막으면서 압축을 푸는 도우미.</summary>
public static class ZipSafe
{
    /// <param name="map">압축 항목 → 대상 폴더 기준 상대 경로. null이면 건너뜀.</param>
    public static int Extract(string zipPath, string destinationDir, Func<ZipArchiveEntry, string?> map, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationDir);
        var root = Path.GetFullPath(destinationDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;

        int count = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue; // 폴더 항목
            var relative = map(entry);
            if (relative == null) continue;
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.F("압축 파일에 잘못된 경로가 들어 있습니다: {0}", entry.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
            count++;
        }
        return count;
    }
}
