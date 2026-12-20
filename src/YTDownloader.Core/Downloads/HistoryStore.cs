using System.Text.Json;

namespace YTDownloader.Core;

/// <summary>다운로드 기록(downloads.json) 읽기/쓰기. 손상되면 백업하고 빈 목록으로 시작.</summary>
public static class HistoryStore
{
    public const int MaxFinishedRecords = 400;
    private static readonly object WriteLock = new();

    public static List<DownloadRecord> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new List<DownloadRecord>();
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return new List<DownloadRecord>();
            var list = JsonSerializer.Deserialize(json, CompactJsonContext.Default.ListDownloadRecord) ?? new List<DownloadRecord>();
            list.RemoveAll(r => r == null || string.IsNullOrEmpty(r.Id) || string.IsNullOrEmpty(r.Url));
            foreach (var r in list)
            {
                r.Options ??= new DownloadOptions();
                r.Title = string.IsNullOrWhiteSpace(r.Title) ? r.Url : r.Title;
                if (!Enum.IsDefined(r.Status)) r.Status = DownloadStatus.Failed;
            }
            return list;
        }
        catch (Exception ex)
        {
            Log.Error($"다운로드 기록을 읽지 못했습니다. 백업 후 새로 시작합니다: {path}", ex);
            try { File.Copy(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), overwrite: true); } catch { }
            return new List<DownloadRecord>();
        }
    }

    /// <summary>완료/취소 기록은 최근 것만 남기고 저장. records는 호출자가 만든 사본이어야 한다.</summary>
    public static bool Save(string path, IReadOnlyList<DownloadRecord> records)
    {
        try
        {
            var keep = Trim(records);
            var json = JsonSerializer.Serialize(keep, CompactJsonContext.Default.ListDownloadRecord);
            lock (WriteLock)
            {
                AtomicFile.WriteAllText(path, json);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("다운로드 기록 저장 실패", ex);
            return false;
        }
    }

    internal static List<DownloadRecord> Trim(IReadOnlyList<DownloadRecord> records)
    {
        var finished = records.Where(r => r.IsFinished)
            .OrderByDescending(r => r.CompletedUtc ?? r.CreatedUtc)
            .Take(MaxFinishedRecords)
            .ToHashSet();
        return records.Where(r => !r.IsFinished || finished.Contains(r)).ToList();
    }
}
