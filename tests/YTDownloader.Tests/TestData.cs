namespace YTDownloader.Tests;

internal static class TestData
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static string Read(string name) => File.ReadAllText(FixturePath(name));

    public static VideoInfo Video(string name) => VideoFromJson(Read(name), name);

    public static VideoInfo VideoFromJson(string json, string what = "json")
    {
        var result = VideoInfoParser.Parse(json, "https://www.youtube.com/watch?v=test");
        return result.Video ?? throw new InvalidOperationException("영상 정보가 아닙니다: " + what);
    }

    /// <summary>테스트마다 따로 쓰는 임시 폴더(끝나면 삭제).</summary>
    public sealed class TempDir : IDisposable
    {
        public TempDir() => Path = Directory.CreateTempSubdirectory("ytd-test-").FullName;
        public string Path { get; }
        public string File(string name) => System.IO.Path.Combine(Path, name);

        public string Write(string name, int bytes)
        {
            var p = File(name);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllBytes(p, new byte[bytes]);
            return p;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { /* 백신 등이 잡고 있으면 남겨 둔다 */ }
        }
    }
}
