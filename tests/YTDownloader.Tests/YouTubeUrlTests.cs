namespace YTDownloader.Tests;

public class YouTubeUrlTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw", "jNQXAC9IVRw")]
    [InlineData("www.youtube.com/watch?v=jNQXAC9IVRw&t=10s", "jNQXAC9IVRw")]
    [InlineData("youtube.com/watch?feature=share&v=jNQXAC9IVRw", "jNQXAC9IVRw")]
    [InlineData("https://m.youtube.com/watch?v=jNQXAC9IVRw", "jNQXAC9IVRw")]
    [InlineData("https://music.youtube.com/watch?v=jNQXAC9IVRw&si=abc", "jNQXAC9IVRw")]
    [InlineData("https://youtu.be/jNQXAC9IVRw?si=xyz&t=3", "jNQXAC9IVRw")]
    [InlineData("https://www.youtube.com/shorts/jNQXAC9IVRw?feature=share", "jNQXAC9IVRw")]
    [InlineData("https://www.youtube.com/live/jNQXAC9IVRw", "jNQXAC9IVRw")]
    [InlineData("https://www.youtube-nocookie.com/embed/jNQXAC9IVRw", "jNQXAC9IVRw")]
    [InlineData("  https://WWW.YOUTUBE.COM/watch?v=jNQXAC9IVRw  ", "jNQXAC9IVRw")]
    [InlineData("//www.youtube.com/watch?v=jNQXAC9IVRw", "jNQXAC9IVRw")]
    public void Parses_video_links(string input, string id)
    {
        Assert.True(YouTubeUrl.TryParse(input, out var link));
        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal(id, link.VideoId);
        Assert.Equal("https://www.youtube.com/watch?v=" + id, link.CanonicalVideoUrl);
    }

    [Fact]
    public void Video_inside_playlist_keeps_both_ids()
    {
        Assert.True(YouTubeUrl.TryParse("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5&index=3", out var link));
        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5", link.PlaylistId);
        Assert.True(link.HasDownloadablePlaylist);
        Assert.Equal("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5", link.BrowseUrl);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5")]
    [InlineData("https://www.youtube.com/embed/videoseries?list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5")]
    public void Parses_playlist_links(string input)
    {
        Assert.True(YouTubeUrl.TryParse(input, out var link));
        Assert.Equal(LinkKind.Playlist, link.Kind);
        Assert.Null(link.VideoId);
        Assert.Equal("PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5", link.PlaylistId);
    }

    [Fact]
    public void Auto_generated_mix_is_not_downloadable_as_playlist()
    {
        Assert.True(YouTubeUrl.TryParse("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=RDjNQXAC9IVRw", out var link));
        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.False(link.HasDownloadablePlaylist);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("고양이 영상")]
    [InlineData("https://example.com/watch?v=jNQXAC9IVRw")]
    [InlineData("https://www.youtube.com.evil.com/watch?v=jNQXAC9IVRw")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw%22onerror")]
    [InlineData("https://www.youtube.com/@channel")]
    [InlineData("ftp://www.youtube.com/watch?v=jNQXAC9IVRw")]
    [InlineData("javascript:alert(1)")]
    public void Rejects_non_video_input(string? input)
    {
        Assert.False(YouTubeUrl.TryParse(input, out var link));
        Assert.Equal(LinkKind.None, link.Kind);
    }

    [Fact]
    public void Playlist_link_has_browse_url_and_no_thumbnail()
    {
        Assert.True(YouTubeUrl.TryParse("youtube.com/playlist?list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5", out var link));
        Assert.Equal("https://www.youtube.com/playlist?list=PLQwRmTwWx0ubcpv0SkHroupj1LqW5_Va5", link.BrowseUrl);
        Assert.Equal(link.CanonicalPlaylistUrl, link.BrowseUrl);
        Assert.Null(link.ThumbnailUrl);
        Assert.Null(link.CanonicalVideoUrl);
    }

    [Fact]
    public void Video_link_has_light_thumbnail()
    {
        Assert.True(YouTubeUrl.TryParse("https://youtu.be/jNQXAC9IVRw", out var link));
        Assert.Equal("https://i.ytimg.com/vi/jNQXAC9IVRw/mqdefault.jpg", link.ThumbnailUrl);
        Assert.Equal("https://www.youtube.com/watch?v=jNQXAC9IVRw", link.BrowseUrl);
        Assert.False(link.HasDownloadablePlaylist);
    }

    [Fact]
    public void Attribution_link_is_unwrapped()
    {
        var url = "https://www.youtube.com/attribution_link?a=x&u=%2Fwatch%3Fv%3DjNQXAC9IVRw%26feature%3Dshare";
        Assert.True(YouTubeUrl.TryParse(url, out var link));
        Assert.Equal("jNQXAC9IVRw", link.VideoId);
    }

    [Theory]
    [InlineData("https://youtu.be/")]
    [InlineData("https://www.youtube.com/watch")]
    [InlineData("https://www.youtube.com/embed/videoseries")]
    [InlineData("https://www.youtube.com/playlist?list=a")]
    public void Rejects_links_without_usable_ids(string input)
        => Assert.False(YouTubeUrl.TryParse(input, out _));

    [Fact]
    public void Very_long_input_is_rejected_quickly()
        => Assert.False(YouTubeUrl.TryParse("https://www.youtube.com/watch?v=jNQXAC9IVRw&x=" + new string('a', 5000), out _));

    [Fact]
    public void Playlist_id_with_injection_characters_is_dropped()
    {
        Assert.True(YouTubeUrl.TryParse("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=PL%22%3B%20rm%20-rf", out var link));
        Assert.Null(link.PlaylistId);
    }

    [Theory]
    [InlineData("youtube.com", true)]
    [InlineData("www.youtube.com.", true)]
    [InlineData("youtu.be", true)]
    [InlineData("evilyoutube.com", false)]
    [InlineData("youtube.com.evil.org", false)]
    [InlineData(null, false)]
    public void Recognises_youtube_hosts(string? host, bool expected)
        => Assert.Equal(expected, YouTubeUrl.IsYouTubeHost(host));

    [Fact]
    public void Finds_first_link_in_free_text()
    {
        var text = "이거 봐 (https://youtu.be/jNQXAC9IVRw?si=a). 재밌어!";
        Assert.Equal("https://youtu.be/jNQXAC9IVRw?si=a", YouTubeUrl.FindFirstYouTubeUrl(text));
        Assert.Null(YouTubeUrl.FindFirstYouTubeUrl("링크 없음"));
    }

    [Theory]
    [InlineData("(3) Me at the zoo - YouTube", "Me at the zoo")]
    [InlineData("YouTube", null)]
    [InlineData("  ", null)]
    public void Cleans_page_titles(string input, string? expected)
        => Assert.Equal(expected, YouTubeUrl.CleanPageTitle(input));

    [Fact]
    public void Search_url_escapes_query()
        => Assert.Equal("https://www.youtube.com/results?search_query=lofi%20%26%20jazz", YouTubeUrl.SearchUrl(" lofi & jazz "));

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("고양이 영상", false)]
    [InlineData("file:///C:/x", false)]
    [InlineData("https://a b", false)]
    public void Distinguishes_urls_from_search_terms(string input, bool isUrl)
        => Assert.Equal(isUrl, YouTubeUrl.TryGetHttpUrl(input, out _));
}
