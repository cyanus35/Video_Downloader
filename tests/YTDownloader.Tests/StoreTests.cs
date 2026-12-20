namespace YTDownloader.Tests;

public class HistoryStoreTests
{
    [Fact]
    public void Round_trips_records()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("downloads.json");
        var record = new DownloadRecord
        {
            Url = "https://www.youtube.com/watch?v=jNQXAC9IVRw",
            VideoId = "jNQXAC9IVRw",
            Title = "Me at the zoo",
            Channel = "jawed",
            Duration = 19,
            Options = new DownloadOptions { Kind = MediaKind.Mp3, FormatSpec = "140/ba/b", Mp3Bitrate = 320, AudioLanguage = "ko", QualityLabel = "MP3 · 320kbps" },
            Parts = new List<PlannedPart> { new("140", 309288) },
            TargetFolder = @"C:\Downloads\Video Downloader",
            Status = DownloadStatus.Failed,
            ErrorMessage = "네트워크 오류",
            ErrorHint = ErrorHint.Network,
            Attempts = 2,
        };
        Assert.True(HistoryStore.Save(path, new[] { record }));

        var json = File.ReadAllText(path);
        Assert.Contains("\"Failed\"", json); // 열거형은 이름으로 저장(순서가 바뀌어도 안전)

        var loaded = Assert.Single(HistoryStore.Load(path));
        Assert.Equal(record.Id, loaded.Id);
        Assert.Equal(record.Title, loaded.Title);
        Assert.Equal(MediaKind.Mp3, loaded.Options.Kind);
        Assert.Equal(320, loaded.Options.Mp3Bitrate);
        Assert.Equal("ko", loaded.Options.AudioLanguage);
        Assert.Equal(new PlannedPart("140", 309288), Assert.Single(loaded.Parts!));
        Assert.Equal(DownloadStatus.Failed, loaded.Status);
        Assert.Equal(ErrorHint.Network, loaded.ErrorHint);
        Assert.Equal(2, loaded.Attempts);
        Assert.Equal(record.CreatedUtc, loaded.CreatedUtc);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Keeps_only_recent_finished_records()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("downloads.json");
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var records = Enumerable.Range(0, HistoryStore.MaxFinishedRecords + 50)
            .Select(i => new DownloadRecord
            {
                Url = "https://example.com/" + i,
                Title = "done " + i,
                Status = i % 2 == 0 ? DownloadStatus.Completed : DownloadStatus.Cancelled,
                CompletedUtc = start.AddMinutes(i),
            })
            .ToList();
        records.Add(new DownloadRecord { Url = "https://example.com/q", Title = "queued", Status = DownloadStatus.Queued, CreatedUtc = start });
        records.Add(new DownloadRecord { Url = "https://example.com/f", Title = "failed", Status = DownloadStatus.Failed, CreatedUtc = start });

        Assert.True(HistoryStore.Save(path, records));
        var loaded = HistoryStore.Load(path);
        Assert.Equal(HistoryStore.MaxFinishedRecords + 2, loaded.Count);
        Assert.Contains(loaded, r => r.Title == "queued");
        Assert.Contains(loaded, r => r.Title == "failed");
        Assert.DoesNotContain(loaded, r => r.Title == "done 0");   // 가장 오래된 완료 기록은 지운다
        Assert.Contains(loaded, r => r.Title == "done 449");
        // 저장 순서(목록 순서)는 그대로
        Assert.Equal(records.Where(r => loaded.Any(l => l.Id == r.Id)).Select(r => r.Id), loaded.Select(r => r.Id));
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_ignored()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("downloads.json");
        File.WriteAllText(path, "{ this is not json");
        Assert.Empty(HistoryStore.Load(path));
        Assert.Single(Directory.GetFiles(dir.Path, "downloads.json.corrupt-*"));
        Assert.True(File.Exists(path)); // 원본은 그대로(다음 저장 때 교체)
    }

    [Fact]
    public void Missing_or_empty_file_gives_empty_list()
    {
        using var dir = new TestData.TempDir();
        Assert.Empty(HistoryStore.Load(dir.File("none.json")));
        File.WriteAllText(dir.File("empty.json"), "  ");
        Assert.Empty(HistoryStore.Load(dir.File("empty.json")));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.corrupt-*"));
    }

    [Fact]
    public void Broken_records_are_repaired_or_dropped()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("downloads.json");
        File.WriteAllText(path, """
            [
              {"Id":"a","Url":"https://example.com/a","Title":"","Options":null,"Status":99},
              {"Id":"","Url":"https://example.com/b"},
              {"Id":"c","Url":""},
              null,
              {"Id":"d","Url":"https://example.com/d","Title":"ok","Status":"Interrupted","Unknown":1}
            ]
            """);
        var loaded = HistoryStore.Load(path);
        Assert.Equal(new[] { "a", "d" }, loaded.Select(r => r.Id));
        var a = loaded[0];
        Assert.Equal("https://example.com/a", a.Title);  // 제목이 없으면 주소
        Assert.NotNull(a.Options);
        Assert.Equal(DownloadStatus.Failed, a.Status);   // 알 수 없는 상태
        Assert.Equal(DownloadStatus.Interrupted, loaded[1].Status);
    }

    [Fact]
    public void Save_failure_returns_false()
    {
        using var dir = new TestData.TempDir();
        var asFolder = dir.File("folder.json");
        Directory.CreateDirectory(asFolder); // 같은 이름의 폴더가 있으면 저장할 수 없다
        Assert.False(HistoryStore.Save(asFolder, Array.Empty<DownloadRecord>()));
    }
}

public class SettingsStoreTests
{
    [Fact]
    public void Round_trips_settings()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("settings.json");
        var s = new AppSettings
        {
            DownloadFolder = dir.Path,
            DefaultKind = MediaKind.M4a,
            PreferredResolution = 720,
            VideoCodec = CodecPreference.Efficient,
            Mp3Bitrate = 320,
            DownloadSubtitles = true,
            SubtitleLanguages = "ja,en",
            MaxConcurrentDownloads = 3,
            RateLimitKBps = 500,
            PlaybackCodec = PlaybackCodecMode.H264Only,
            Cookies = CookieSource.WebView,
            WindowLeft = -1200, // 왼쪽 보조 모니터
            ZoomFactor = 1.25,
        };
        Assert.True(SettingsStore.Save(path, s));
        Assert.Contains("\"H264Only\"", File.ReadAllText(path));

        var loaded = SettingsStore.Load(path);
        Assert.Equal(dir.Path, loaded.DownloadFolder);
        Assert.Equal(MediaKind.M4a, loaded.DefaultKind);
        Assert.Equal(720, loaded.PreferredResolution);
        Assert.Equal(CodecPreference.Efficient, loaded.VideoCodec);
        Assert.Equal(320, loaded.Mp3Bitrate);
        Assert.True(loaded.DownloadSubtitles);
        Assert.Equal("ja,en", loaded.SubtitleLanguages);
        Assert.Equal(3, loaded.MaxConcurrentDownloads);
        Assert.Equal(500, loaded.RateLimitKBps);
        Assert.Equal(PlaybackCodecMode.H264Only, loaded.PlaybackCodec);
        Assert.Equal(CookieSource.WebView, loaded.Cookies);
        Assert.Equal(-1200, loaded.WindowLeft);
        Assert.Equal(1.25, loaded.ZoomFactor);
    }

    [Fact]
    public void Out_of_range_values_are_normalized()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, """
            {
              // 손으로 고친 설정 파일(주석·끝 쉼표 허용)
              "DownloadFolder": "relative\\folder",
              "DefaultKind": 7,
              "PreferredResolution": 999,
              "Mp3Bitrate": 100,
              "MaxConcurrentDownloads": 10,
              "RateLimitKBps": -5,
              "SubtitleLanguages": "   ",
              "WindowWidth": 100,
              "WindowHeight": 99999,
              "DownloadPanelHeight": 5,
              "ZoomFactor": 50,
              "LastUpdateCheckUtc": "2999-01-01T00:00:00Z",
            }
            """);
        var s = SettingsStore.Load(path);
        Assert.Equal(AppPaths.GetDefaultDownloadFolder(), s.DownloadFolder);
        Assert.Equal(MediaKind.Video, s.DefaultKind);
        Assert.Equal(1080, s.PreferredResolution);
        Assert.Equal(192, s.Mp3Bitrate);
        Assert.Equal(4, s.MaxConcurrentDownloads);
        Assert.Equal(0, s.RateLimitKBps);
        Assert.Equal("", s.SubtitleLanguages);
        Assert.Equal(L.DefaultSubtitleLanguages(), s.EffectiveSubtitleLanguages);
        Assert.Equal(1280, s.WindowWidth);
        Assert.Equal(820, s.WindowHeight);
        Assert.Equal(90, s.DownloadPanelHeight);
        Assert.Equal(5.0, s.ZoomFactor);
        Assert.Equal(default, s.LastUpdateCheckUtc);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.corrupt-*")); // 값만 고칠 뿐 파일이 손상된 것은 아니다
    }

    [Fact]
    public void Corrupt_file_gives_defaults_and_backup()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, "{\"PreferredResolution\": 720, ");
        var s = SettingsStore.Load(path);
        Assert.Equal(1080, s.PreferredResolution);
        Assert.Equal(AppPaths.GetDefaultDownloadFolder(), s.DownloadFolder);
        Assert.Single(Directory.GetFiles(dir.Path, "settings.json.corrupt-*"));
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        using var dir = new TestData.TempDir();
        var s = SettingsStore.Load(dir.File("none.json"));
        Assert.Equal(MediaKind.Video, s.DefaultKind);
        Assert.Equal(2, s.MaxConcurrentDownloads);
        Assert.True(s.WatchClipboard);
        Assert.Equal(PlaybackCodecMode.NoAv1, s.PlaybackCodec);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void Clone_is_independent()
    {
        var a = new AppSettings { Mp3Bitrate = 128 };
        var b = a.Clone();
        b.Mp3Bitrate = 320;
        Assert.Equal(128, a.Mp3Bitrate);
    }

    [Fact]
    public void Non_finite_window_values_are_reset()
    {
        var s = new AppSettings
        {
            DownloadFolder = @"C:\Downloads",
            WindowLeft = double.NaN,
            WindowTop = double.PositiveInfinity,
            WindowWidth = double.NaN,
            DownloadPanelHeight = double.NegativeInfinity,
            ZoomFactor = double.NaN,
        };
        s.Normalize();
        Assert.Null(s.WindowLeft);
        Assert.Null(s.WindowTop);
        Assert.Equal(1280, s.WindowWidth);
        Assert.Equal(210, s.DownloadPanelHeight);
        Assert.Equal(1.0, s.ZoomFactor);
        Assert.Equal(@"C:\Downloads", s.DownloadFolder);
    }
}

public class DownloadManagerHistoryTests
{
    [Fact]
    public void Load_counts_every_interrupted_item_and_marks_unfinished_ones()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("downloads.json");
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DownloadRecord Rec(string title, DownloadStatus status, int minutes) => new()
        {
            Url = "https://example.com/" + title,
            Title = title,
            Status = status,
            CreatedUtc = start.AddMinutes(minutes),
        };
        Assert.True(HistoryStore.Save(path, new[]
        {
            Rec("graceful", DownloadStatus.Interrupted, 1), // 종료 확인 창에서 '종료'를 골라 멈춘 항목
            Rec("running", DownloadStatus.Running, 2),      // 비정상 종료 때 받던 항목
            Rec("queued", DownloadStatus.Queued, 3),
            Rec("done", DownloadStatus.Completed, 4),
            Rec("failed", DownloadStatus.Failed, 5),
        }));

        var tools = new ToolManager(dir.File("tools"), dir.File("bundled"), dir.File("temp"), dir.File("cache"));
        using var manager = new DownloadManager(tools, () => new AppSettings(), null, path);

        // 시작 안내("끝나지 않은 다운로드가 N개")에는 두 경우가 모두 들어가야 한다
        Assert.Equal(3, manager.LoadHistory());
        Assert.Equal(new[] { "failed", "done", "queued", "running", "graceful" }, manager.Items.Select(i => i.Title)); // 최신 항목이 위
        Assert.Equal(DownloadStatus.Interrupted, manager.Items.Single(i => i.Title == "running").Status);
        Assert.Equal(DownloadStatus.Interrupted, manager.Items.Single(i => i.Title == "queued").Status);
        Assert.Equal(DownloadStatus.Completed, manager.Items.Single(i => i.Title == "done").Status);
        Assert.Equal(DownloadStatus.Failed, manager.Items.Single(i => i.Title == "failed").Status);
        Assert.All(manager.Items.Where(i => i.Status == DownloadStatus.Interrupted), i => Assert.True(i.CanRetry));
    }

    [Fact]
    public void Load_of_finished_history_reports_nothing_to_resume()
    {
        using var dir = new TestData.TempDir();
        var path = dir.File("downloads.json");
        Assert.True(HistoryStore.Save(path, new[]
        {
            new DownloadRecord { Url = "https://example.com/a", Title = "a", Status = DownloadStatus.Completed },
            new DownloadRecord { Url = "https://example.com/b", Title = "b", Status = DownloadStatus.Cancelled },
        }));

        var tools = new ToolManager(dir.File("tools"), dir.File("bundled"), dir.File("temp"), dir.File("cache"));
        using var manager = new DownloadManager(tools, () => new AppSettings(), null, path);
        Assert.Equal(0, manager.LoadHistory());
        Assert.Equal(2, manager.Items.Count);
    }
}
