namespace YTDownloader.Tests;

public class FileNameSanitizerTests
{
    [Theory]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a⧸b⧹c：d＊e？f＂g＜h＞i｜j")]
    [InlineData("  여러   칸\t띄어쓰기\n제목  ", "여러 칸 띄어쓰기 제목")]
    [InlineData("끝에 마침표...", "끝에 마침표")]
    [InlineData("\u202Eevil\u200Fname", "evilname")]
    [InlineData("bell\u0007char", "bellchar")]
    public void Replaces_forbidden_and_invisible_characters(string input, string expected)
        => Assert.Equal(expected, FileNameSanitizer.Sanitize(input));

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("NUL.txt")]
    [InlineData("COM1")]
    [InlineData("LPT9 ")]
    public void Avoids_reserved_device_names(string input)
        => Assert.StartsWith("_", FileNameSanitizer.Sanitize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData("\u200E\u200F")]
    public void Uses_fallback_for_empty_names(string? input)
        => Assert.Equal("video", FileNameSanitizer.Sanitize(input));

    [Fact]
    public void Truncation_never_splits_surrogate_pairs_or_emoji_sequences()
    {
        var family = "👨‍👩‍👧"; // ZWJ 시퀀스(한 글자)
        var input = "가" + family + "나";
        var cut = FileNameSanitizer.TruncateTextElements(input, 3);
        Assert.Equal("가", cut); // 다음 글자(가족 이모지)는 3자를 넘으므로 통째로 뺀다
        var result = FileNameSanitizer.Sanitize(string.Concat(Enumerable.Repeat("😀", 100)), maxLength: 15);
        Assert.Equal(14, result.Length); // 😀는 2 UTF-16 단위 → 7개
        Assert.False(char.IsHighSurrogate(result[^1]));
    }

    [Fact]
    public void Truncation_keeps_combining_marks_with_their_base_letter()
    {
        var input = "e\u0301e\u0301e\u0301"; // é를 결합 문자로 3번
        Assert.Equal("e\u0301", FileNameSanitizer.TruncateTextElements(input, 3));
        Assert.Equal(input, FileNameSanitizer.TruncateTextElements(input, 6));
    }

    [Fact]
    public void Reserved_name_check_survives_truncation()
    {
        // 잘라낸 뒤 예약어가 되는 경우도 피해야 한다("CON.long title" → "CON")
        var result = FileNameSanitizer.Sanitize("CON. long title", maxLength: 4);
        Assert.StartsWith("_", result);
    }

    [Fact]
    public void Long_titles_are_limited()
    {
        var result = FileNameSanitizer.Sanitize(new string('가', 500), maxLength: 150);
        Assert.Equal(150, result.Length);
    }

    [Theory]
    [InlineData(5, 12, 19)]
    [InlineData(65, 4000, 7200)]
    [InlineData(0, 360000, 360000)]
    public void Shortening_keeps_the_range_at_the_end(double start, double end, double duration)
    {
        var suffix = TimeCode.FileSuffix(start, end, duration);
        var result = FileNameSanitizer.Sanitize(new string('가', 500) + suffix, maxLength: 60);
        Assert.Equal(new string('가', 60 - suffix.Length) + suffix, result);
    }

    [Theory]
    [InlineData("가나다라마바사아자차카타파하 (1.00-3.00)", "가나다라마바사아자차카타파하 (")] // 제목이 거의 남지 않게 되면 표시를 버린다
    [InlineData("가나다라마바사아자차카타파하 (live 1.00)", "가나다라마바사아자차카타파하 (")] // 구간 표시가 아님
    public void Shortening_prefers_the_title_when_room_is_short(string name, string expected)
        => Assert.Equal(expected, FileNameSanitizer.Sanitize(name, maxLength: 16));

    [Fact]
    public void Unique_path_adds_number_when_taken()
    {
        var dir = Directory.CreateTempSubdirectory("ytd-test-").FullName;
        try
        {
            var first = FileNameSanitizer.UniquePath(dir, "영상", "mp4");
            Assert.Equal(Path.Combine(dir, "영상.mp4"), first);
            File.WriteAllText(first, "x");
            var second = FileNameSanitizer.UniquePath(dir, "영상", ".mp4");
            Assert.Equal(Path.Combine(dir, "영상 (2).mp4"), second);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
