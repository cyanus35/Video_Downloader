using System.Text.Json;

namespace YTDownloader.Tests;

public class VideoInfoParserTests
{
    [Fact]
    public void Parses_real_video_info()
    {
        var result = VideoInfoParser.Parse(TestData.Read("zoo.json"), "https://youtu.be/jNQXAC9IVRw", @"C:\cache\info.json");
        var v = Assert.IsType<VideoInfo>(result.Video);
        Assert.Null(result.Playlist);
        Assert.Equal("https://youtu.be/jNQXAC9IVRw", result.SourceUrl);
        Assert.Equal(@"C:\cache\info.json", result.InfoJsonPath);

        Assert.Equal("jNQXAC9IVRw", v.Id);
        Assert.Equal("Me at the zoo", v.Title);
        Assert.Equal("jawed", v.Channel);
        Assert.Equal(19, v.Duration);
        Assert.True(v.IsYouTube);
        Assert.False(v.IsLive);
        Assert.False(v.IsUpcoming);
        Assert.Equal(25, v.Formats.Count);
        Assert.Equal(new[] { "en", "de" }, v.SubtitleLanguages);
        Assert.Equal(2, v.AutoCaptionLanguages.Count);
        Assert.Equal("https://i.ytimg.com/vi/jNQXAC9IVRw/mqdefault.jpg", v.DisplayThumbnailUrl);
    }

    [Fact]
    public void Reads_format_fields()
    {
        var v = TestData.Video("zoo.json");
        var f18 = v.Formats.Single(f => f.Id == "18");
        Assert.True(f18.HasVideo);
        Assert.True(f18.HasAudio);
        Assert.Equal(240, f18.Resolution);
        Assert.Null(f18.FileSize);
        Assert.Equal(635110, f18.KnownSize); // filesize가 없으면 filesize_approx

        var drc = v.Formats.Single(f => f.Id == "140-drc");
        Assert.True(drc.IsAudioOnly);
        Assert.True(drc.IsDrc);

        var hls = v.Formats.Single(f => f.Id == "233");
        Assert.True(hls.IsAudioOnly); // acodec가 없으면 '알 수 없음' → 오디오가 있는 것으로 본다
        Assert.Null(hls.ACodec);
    }

    [Fact]
    public void Parses_multi_language_audio()
    {
        var v = TestData.Video("multi_audio.json");
        Assert.Equal("$456,000 Squid Game In Real Life!", v.Title);
        Assert.Equal(209, v.Formats.Count);
        var original = v.Formats.Single(f => f.Id == "140-23");
        Assert.Equal("en-US", original.Language);
        Assert.True(original.IsOriginalAudio);
        Assert.False(v.Formats.Single(f => f.Id == "140-11").IsOriginalAudio);
        Assert.Contains("ko", v.SubtitleLanguages);
    }

    [Fact]
    public void Non_standard_numbers_become_null_but_strings_are_untouched()
    {
        const string json = """
            {"id":"x1","title":"NaN and Infinity \"NaN\"","duration":NaN,"view_count":Infinity,
             "formats":[{"format_id":"1","vcodec":"avc1","acodec":"none","height":360,"tbr":-Infinity}]}
            """;
        var v = TestData.VideoFromJson(json);
        Assert.Equal("NaN and Infinity \"NaN\"", v.Title);
        Assert.Null(v.Duration);
        Assert.Null(v.ViewCount);
        Assert.Null(v.Formats[0].Tbr);
        Assert.Equal(360, v.Formats[0].Height);
    }

    [Fact]
    public void Replace_non_standard_numbers_returns_same_instance_when_nothing_changes()
    {
        const string json = """{"a":"NaN","b":1}""";
        Assert.Same(json, VideoInfoParser.ReplaceNonStandardNumbers(json));
        Assert.Equal("""{"a":null,"b":[null,null]}""", VideoInfoParser.ReplaceNonStandardNumbers("""{"a":NaN,"b":[Infinity,-Infinity]}"""));
    }

    [Fact]
    public void Byte_order_mark_is_ignored()
    {
        var v = TestData.VideoFromJson("\uFEFF" + """{"id":"abc","title":"BOM"}""");
        Assert.Equal("BOM", v.Title);
    }

    [Fact]
    public void Invalid_documents_throw()
    {
        Assert.ThrowsAny<JsonException>(() => VideoInfoParser.Parse("{not json", "u"));
        Assert.Throws<FormatException>(() => VideoInfoParser.Parse("[1,2]", "u"));
    }

    [Fact]
    public void Missing_or_odd_values_fall_back_safely()
    {
        const string json = """
            {"id":"abc","title":"  ","fulltitle":"Full title","uploader":"Uploader",
             "duration":"12.5","age_limit":18,"is_live":true,"extractor":"generic",
             "thumbnails":[{"url":"https://example.com/s.jpg"},{"url":"https://example.com/l.jpg"}],
             "subtitles":{"live_chat":[],"ko":[]},
             "format_id":"0","ext":"mp4","url":"https://example.com/v.mp4","height":1080.4}
            """;
        var v = TestData.VideoFromJson(json);
        Assert.Equal("Full title", v.Title);
        Assert.Equal("Uploader", v.Channel);
        Assert.Equal(12.5, v.Duration);
        Assert.Equal(18, v.AgeLimit);
        Assert.Equal("is_live", v.LiveStatus);
        Assert.True(v.IsLive);
        Assert.False(v.IsYouTube);
        Assert.Equal("https://example.com/l.jpg", v.ThumbnailUrl);
        Assert.Equal(v.ThumbnailUrl, v.DisplayThumbnailUrl); // YouTube가 아니면 원래 썸네일
        Assert.Equal(new[] { "ko" }, v.SubtitleLanguages);    // 실시간 채팅은 자막이 아니다
        var single = Assert.Single(v.Formats);               // formats 배열이 없는 단일 형식 사이트
        Assert.Equal(1080, single.Height);
    }

    [Fact]
    public void Title_falls_back_to_id()
    {
        var v = TestData.VideoFromJson("""{"id":"only-id","formats":[{"format_id":""},{"vcodec":"avc1"},3]}""");
        Assert.Equal("only-id", v.Title);
        Assert.Empty(v.Formats); // format_id가 없거나 객체가 아닌 항목은 버린다
    }

    [Fact]
    public void Parses_playlist_with_hidden_and_unavailable_entries()
    {
        var result = VideoInfoParser.Parse(TestData.Read("playlist_hidden.json"), "https://www.youtube.com/playlist?list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5");
        Assert.Null(result.Video);
        var pl = Assert.IsType<PlaylistInfo>(result.Playlist);
        Assert.Equal("PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5", pl.Id);
        Assert.Equal("No copyright lofi music", pl.Title);
        Assert.Equal("Chillpeach", pl.Channel);

        // 객체가 아닌 항목 2개와 주소가 없는 항목 1개는 건너뛴다
        Assert.Equal(10, pl.Entries.Count);
        Assert.Equal(5, pl.Entries.Count(e => e.IsUnavailable));

        var first = pl.Entries[0];
        Assert.Equal("DSWYAclv2I8", first.Id);
        Assert.Equal("https://www.youtube.com/watch?v=DSWYAclv2I8", first.Url);
        Assert.Equal(187, first.Duration);
        Assert.Equal("Chillpeach", first.Channel);
        Assert.Equal("https://i.ytimg.com/vi/DSWYAclv2I8/mqdefault.jpg", first.ThumbnailUrl);
        Assert.False(first.IsUnavailable);

        // "볼 수 없는 동영상이 숨겨졌습니다": 제목·채널·길이 없이 ID만 온다
        var hidden = pl.Entries[1];
        Assert.Equal("HsNoGjdNneI", hidden.Id);
        Assert.Equal("볼 수 없는 영상", hidden.Title);
        Assert.True(hidden.IsUnavailable);
        Assert.Equal("볼 수 없는 영상", pl.Entries[3].Title);

        Assert.Equal("CozyEra", pl.Entries[4].Channel);
        Assert.False(pl.Entries[4].IsUnavailable);

        Assert.Equal("비공개 영상", pl.Entries[5].Title);
        Assert.True(pl.Entries[5].IsUnavailable);
        Assert.Equal("삭제된 영상", pl.Entries[6].Title);
        Assert.True(pl.Entries[6].IsUnavailable);

        var members = pl.Entries[7];
        Assert.Equal("Members only clip", members.Title);
        Assert.True(members.IsUnavailable); // availability: subscriber_only

        var generic = pl.Entries[8];
        Assert.Equal("https://example.com/media/clip-1.mp4", generic.Url);
        Assert.Equal("https://example.com/t-large.jpg", generic.ThumbnailUrl);
        Assert.Equal("example", generic.Channel);
        Assert.Equal(12.5, generic.Duration);
        Assert.False(generic.IsUnavailable);

        // 주소가 없어도 YouTube ID가 올바르면 주소를 만든다(제목이 있으므로 숨김 항목 아님)
        var noUrl = pl.Entries[9];
        Assert.Equal("https://www.youtube.com/watch?v=DDDDDDDDDDD", noUrl.Url);
        Assert.False(noUrl.IsUnavailable);
    }
}
