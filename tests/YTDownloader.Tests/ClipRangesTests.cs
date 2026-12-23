namespace YTDownloader.Tests;

/// <summary>한 영상에서 여러 구간 고르기.</summary>
public class ClipRangesTests
{
    /// <summary>이 시각들로 구간을 만든다(시간 순서대로).</summary>
    private static ClipRanges Make(double duration, params (double Start, double End)[] ranges)
    {
        var r = new ClipRanges(duration);
        for (int i = 0; i < ranges.Length; i++)
        {
            var (start, end) = ranges[i];
            if (i > 0) Assert.NotNull(r.Draw(start, end));
            Assert.True(r.TrySet(r.Active, start, end, out _));
        }
        Assert.Equal(ranges.Length, r.Items.Count);
        return r;
    }

    private static string Text(ClipRanges r)
        => string.Join(" ", r.Items.Select(i => FormattableString.Invariant($"{i.Start}-{i.End}")));

    [Theory]
    [InlineData(1.9)]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Too_short_or_unknown_durations_are_rejected(double duration)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ClipRanges(duration));

    [Fact]
    public void Starts_as_the_whole_video()
    {
        var r = new ClipRanges(634.5);
        Assert.True(r.IsWhole);
        Assert.Equal("0-634.5", Text(r));
        Assert.Same(r.Items[0], r.Active);
        Assert.Equal(0, r.Active.Color);
        Assert.Equal(634.5, r.TotalLength);
        Assert.True(r.CanAdd);
        Assert.True(r.CanDraw(100));
    }

    // ───────────── 추가 ─────────────

    [Theory]
    [InlineData(600, "0-240 360-600")]
    [InlineData(19.3, "0-8 11-19.3")]
    [InlineData(2, "0-1 1-2")]
    [InlineData(2.9, "0-1 1-2.9")]
    [InlineData(3, "0-1 2-3")]
    [InlineData(5, "0-2 3-5")]
    public void Adding_to_the_whole_video_gives_two_ranges_with_different_colors(double duration, string expected)
    {
        var r = new ClipRanges(duration);
        var first = r.Active;
        var added = r.Add();
        Assert.Equal(expected, Text(r));
        Assert.Same(first, r.Items[0]);
        Assert.Same(added, r.Items[1]);
        Assert.Same(added, r.Active);
        Assert.Equal(0, first.Color);
        Assert.NotEqual(first.Color, added!.Color);
        Assert.False(r.IsWhole);
    }

    [Fact]
    public void Adding_uses_the_middle_of_the_widest_gap_and_keeps_the_others()
    {
        var r = Make(600, (60, 180));
        r.Add();
        Assert.Equal("60-180 320-460", Text(r)); // 빈 곳 180~600의 가운데 3분의 1
        Assert.Same(r.Items[1], r.Active);
        r.Add();
        Assert.Equal("60-180 226-273 320-460", Text(r)); // 180~320과 460~600은 너비가 같다 → 앞쪽
    }

    [Fact]
    public void Adding_splits_the_longest_range_when_the_gaps_are_too_narrow_to_use()
    {
        var r = Make(600, (5, 600));
        r.Add();
        Assert.Equal("5-243 362-600", Text(r)); // 5초짜리 빈 곳에 보이지도 않는 구간을 만들지 않는다
    }

    [Fact]
    public void Adding_uses_a_narrow_gap_when_nothing_can_be_split()
    {
        var r = Make(4, (0, 1), (1, 2), (3, 4));
        Assert.True(r.CanAdd);
        r.Add();
        Assert.Equal("0-1 1-2 2-3 3-4", Text(r));
        Assert.False(r.CanAdd);
        Assert.Null(r.Add());
    }

    [Theory]
    [InlineData(600)]
    [InlineData(19.3)]
    [InlineData(8)]
    public void Eight_ranges_at_most_each_with_its_own_color(double duration)
    {
        var r = new ClipRanges(duration);
        for (int n = 2; n <= ClipRanges.MaxCount; n++)
        {
            Assert.True(r.CanAdd);
            Assert.NotNull(r.Add());
            Assert.Equal(n, r.Items.Count);
        }
        Assert.Equal(ClipRanges.MaxCount, r.Items.Select(i => i.Color).Distinct().Count());
        Assert.False(r.CanAdd);
        Assert.Null(r.Add());
        Assert.False(r.CanDraw(0));
        Assert.Equal(ClipRanges.MaxCount, r.Items.Count);
        Check(r);
    }

    // ───────────── 끌어서 만들기 ─────────────

    [Theory]
    [InlineData(100, 200, "100-200")]
    [InlineData(200, 100, "100-200")] // 오른쪽에서 왼쪽으로
    [InlineData(100.4, 199.6, "100-200")]
    [InlineData(100, 100, "100-101")]
    [InlineData(-50, 30, "0-30")]
    [InlineData(599.8, 900, "599-600")]
    public void Drawing_on_the_whole_video_selects_only_that_part(double anchor, double value, string expected)
    {
        var r = new ClipRanges(600);
        Assert.NotNull(r.Draw(anchor, value));
        Assert.Equal(expected, Text(r));
        Assert.Equal(0, r.Active.Color);
    }

    [Fact]
    public void Drawing_stays_inside_the_gap_where_it_began()
    {
        var r = Make(600, (100, 200), (300, 400));
        var made = r.Draw(250, 280)!;
        Assert.Equal("100-200 250-280 300-400", Text(r));
        r.Stretch(made, 250, 500);
        Assert.Equal("100-200 250-300 300-400", Text(r));
        r.Stretch(made, 250, 10);
        Assert.Equal("100-200 200-250 300-400", Text(r));
        r.Stretch(made, 250, 250);
        Assert.Equal("100-200 250-251 300-400", Text(r));
    }

    [Fact]
    public void Drawing_needs_an_empty_place()
    {
        var r = Make(600, (100, 200), (200, 400));
        Assert.False(r.CanDraw(150));
        Assert.Null(r.Draw(150, 500));
        Assert.Null(r.Draw(200, 500)); // 맞닿은 경계
        Assert.Equal("100-200 200-400", Text(r));
        Assert.True(r.CanDraw(50));
        Assert.True(r.CanDraw(400));
    }

    [Fact]
    public void Drawing_can_reach_the_exact_end()
    {
        var r = Make(19.3, (0, 5));
        r.Draw(18.7, 19.1);
        Assert.Equal("0-5 18-19.3", Text(r));
    }

    // ───────────── 고치기 ─────────────

    [Fact]
    public void Edges_stop_at_neighbors_and_keep_a_second()
    {
        var r = Make(600, (100, 200), (300, 400), (500, 600));
        var mid = r.Items[1];
        Assert.True(r.MoveStart(mid, 50));
        Assert.True(r.MoveEnd(mid, 550));
        Assert.Equal("100-200 200-500 500-600", Text(r));
        Assert.False(r.MoveStart(mid, 50)); // 더 갈 곳이 없으면 바뀐 것이 없다고 알린다
        Assert.True(r.MoveStart(mid, 900));
        Assert.Equal("100-200 499-500 500-600", Text(r));
        Assert.True(r.MoveStart(mid, 300));
        Assert.True(r.MoveEnd(mid, 0));
        Assert.Equal("100-200 300-301 500-600", Text(r));
    }

    [Fact]
    public void Fractional_end_is_kept_and_can_be_left_again()
    {
        var r = new ClipRanges(19.3);
        var a = r.Active;
        Assert.False(r.MoveEnd(a, 19)); // 마지막 1초 안은 영상 끝
        Assert.True(r.MoveEnd(a, 18));
        Assert.Equal("0-18", Text(r));
        Assert.True(r.MoveEnd(a, 19));
        Assert.Equal("0-19.3", Text(r));
        Assert.True(r.MoveStart(a, 100));
        Assert.Equal("18-19.3", Text(r));
    }

    [Fact]
    public void Shifting_keeps_the_length_and_stops_at_neighbors()
    {
        var r = Make(600, (100, 160), (300, 400));
        var a = r.Items[0];
        Assert.True(r.Shift(a, 220.4));
        Assert.Equal("220-280 300-400", Text(r));
        Assert.True(r.Shift(a, 500));
        Assert.Equal("240-300 300-400", Text(r));
        Assert.True(r.Shift(a, -20));
        Assert.Equal("0-60 300-400", Text(r));
        Assert.False(r.Shift(a, -40));
    }

    [Fact]
    public void Shifting_to_the_end_and_back_does_not_change_the_length()
    {
        var r = Make(19.3, (5, 10));
        var a = r.Active;
        r.Shift(a, 100);
        Assert.Equal("14-19.3", Text(r));
        r.Shift(a, 5);
        Assert.Equal("5-10", Text(r));
    }

    [Theory]
    [InlineData(50, true, "50-200")]
    [InlineData(149, true, "149-200")]
    [InlineData(150, false, "100-150")]
    [InlineData(500, false, "100-500")]
    public void Nearest_edge_moves(double value, bool isStart, string expected)
    {
        var r = Make(600, (100, 200));
        Assert.Equal(isStart, r.MoveNearest(r.Active, value));
        Assert.Equal(expected, Text(r));
    }

    // ───────────── 직접 입력 ─────────────

    [Fact]
    public void Typed_times_may_jump_over_another_range()
    {
        var r = Make(600, (100, 200), (300, 400));
        var a = r.Items[0];
        Assert.True(r.TrySet(a, 450, 500, out _));
        Assert.Equal("300-400 450-500", Text(r));
        Assert.Same(a, r.Items[1]);
        Assert.True(r.TrySet(a, 400, 9999, out _)); // 영상보다 길게 쓰면 끝까지
        Assert.Equal("300-400 400-600", Text(r));
    }

    [Theory]
    [InlineData(250, 301, true)]
    [InlineData(310, 320, true)] // 다른 구간 안
    [InlineData(250, 500, true)] // 다른 구간을 덮음
    [InlineData(200, 200, false)]
    [InlineData(210, 200, false)]
    [InlineData(390, 310, false)] // 순서가 뒤바뀐 것은 겹침이 아니다
    [InlineData(-1, 50, false)]
    [InlineData(600, 700, false)]
    public void Bad_typed_times_change_nothing(double start, double end, bool overlapping)
    {
        var r = Make(600, (100, 200), (300, 400));
        Assert.False(r.TrySet(r.Items[0], start, end, out var overlaps));
        Assert.Equal(overlapping, overlaps);
        Assert.Equal("100-200 300-400", Text(r));
    }

    [Fact]
    public void Touching_is_not_overlapping()
    {
        var r = Make(600, (100, 200), (300, 400));
        Assert.True(r.TrySet(r.Items[0], 200, 300, out _));
        Assert.True(r.TrySet(r.Items[1], 350, 390, out _)); // 자기 자신과는 겹치지 않는다
        Assert.Equal("200-300 350-390", Text(r));
    }

    // ───────────── 지우기·고르기 ─────────────

    [Fact]
    public void Removing_selects_a_neighbor_and_the_last_one_gives_the_whole_video_again()
    {
        var r = Make(600, (0, 100), (200, 300), (400, 500));
        var (a, b, c) = (r.Items[0], r.Items[1], r.Items[2]);
        r.Select(b);
        r.Remove(b);
        Assert.Equal("0-100 400-500", Text(r));
        Assert.Same(c, r.Active);
        r.Remove(b); // 이미 없는 것
        Assert.Equal(2, r.Items.Count);
        r.Remove(a); // 고르지 않은 것을 지우면 고른 구간은 그대로
        Assert.Same(c, r.Active);
        r.Remove(c);
        Assert.True(r.IsWhole);
        Assert.Same(r.Items[0], r.Active);
        Assert.Equal(0, r.Active.Color);
        r.Select(c); // 지운 구간은 고를 수 없다
        Assert.Same(r.Items[0], r.Active);
    }

    [Fact]
    public void Colors_stay_with_their_range_and_are_reused_after_removal()
    {
        var r = Make(600, (0, 100), (200, 300), (400, 500));
        var colors = r.Items.ToDictionary(i => i, i => i.Color);
        r.Remove(r.Items[0]);
        Assert.All(r.Items, i => Assert.Equal(colors[i], i.Color));
        Assert.Equal(0, r.Draw(50, 100)!.Color); // 흰색이 다시 비었다
        Assert.Equal(3, r.Items.Select(i => i.Color).Distinct().Count());
    }

    [Fact]
    public void Reset_gives_the_whole_video()
    {
        var r = Make(600, (0, 100), (200, 300));
        r.Reset();
        Assert.True(r.IsWhole);
        Assert.Same(r.Items[0], r.Active);
    }

    /// <summary>아무 순서로나 조작해도 구간은 겹치지 않고, 1초 이상이고, 색이 모두 다르다.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(2.6)]
    [InlineData(3)]
    [InlineData(11.5)]
    [InlineData(19.3)]
    [InlineData(634.5)]
    [InlineData(36000)]
    public void Random_edits_never_break_the_rules(double duration)
    {
        var rnd = new Random(20261223);
        var r = new ClipRanges(duration);
        for (int step = 0; step < 20_000; step++)
        {
            var any = r.Items[rnd.Next(r.Items.Count)];
            double v = rnd.NextDouble() * (duration + 6) - 3, w = rnd.NextDouble() * (duration + 6) - 3;
            switch (rnd.Next(11))
            {
                case 0: Assert.Equal(r.CanAdd, r.Add() != null); break;
                case 1: Assert.Equal(r.CanDraw(v), r.Draw(v, w) != null); break;
                case 2: r.Stretch(any, v, w); break;
                case 3: r.MoveStart(any, v); break;
                case 4: r.MoveEnd(any, v); break;
                case 5: r.MoveNearest(any, v); break;
                case 6: r.Shift(any, v); break;
                case 7: r.TrySet(any, Math.Floor(v), Math.Floor(w), out _); break;
                case 8: r.Select(any); break;
                case 9: r.Remove(any); break;
                default: if (rnd.Next(20) == 0) r.Reset(); break;
            }
            Check(r);
        }
    }

    private static void Check(ClipRanges r)
    {
        Assert.InRange(r.Items.Count, 1, ClipRanges.MaxCount);
        Assert.Contains(r.Active, r.Items);
        Assert.Equal(r.Items.Count, r.Items.Select(i => i.Color).Distinct().Count());
        double from = 0;
        foreach (var i in r.Items)
        {
            Assert.True(i.Start >= from && i.Length >= ClipRanges.MinLength && i.End <= r.Duration, Text(r));
            Assert.True(i.Start == Math.Floor(i.Start) && (i.End == Math.Floor(i.End) || i.End == r.Duration), Text(r));
            Assert.InRange(i.Color, 0, ClipRanges.MaxCount - 1);
            from = i.End;
        }
    }

    // ───────────── 표시·다운로드 요청 ─────────────

    [Fact]
    public void Labels_show_the_rounded_length_at_the_end()
    {
        var r = Make(634.7, (60, 180), (300, 634.7));
        Assert.Equal("1:00~3:00", r.Label(r.Items[0]));
        Assert.Equal("5:00~10:35", r.Label(r.Items[1]));
        Assert.Equal(" (1.00-3.00)", r.FileSuffix(r.Items[0]));
        Assert.Equal(" (5.00-10.35)", r.FileSuffix(r.Items[1]));

        var hour = Make(4000, (5, 10));
        Assert.Equal("0:00:05~0:00:10", hour.Label(hour.Active));
    }

    [Fact]
    public void Each_range_gets_its_own_options()
    {
        var o = new DownloadOptions { QualityLabel = "720p", Subtitles = true };
        var r = Make(600, (0, 60), (120, 180), (500, 600));
        var made = r.Items.Select(i => r.Apply(o, i)).ToList();
        Assert.Equal(new double?[] { null, 120, 500 }, made.Select(m => m.ClipStart));
        Assert.Equal(new double?[] { 60, 180, null }, made.Select(m => m.ClipEnd));
        Assert.All(made, m => Assert.True(m.IsClip && m.Subtitles && m.QualityLabel == "720p"));
        Assert.False(o.IsClip); // 원본은 그대로
        Assert.Equal(3, made.Select(m => TimeCode.SectionArg(m.ClipStart, m.ClipEnd)).Distinct().Count());

        var whole = new ClipRanges(600);
        Assert.False(whole.Apply(o, whole.Active).IsClip);
    }

    [Fact]
    public void Size_is_shared_by_length()
    {
        var r = Make(600, (0, 60), (300, 450));
        Assert.Equal(1000, r.Share(10_000, r.Items[0].Length));
        Assert.Equal(2500, r.Share(10_000, r.Items[1].Length));
        Assert.Equal(3500, r.Share(10_000, r.TotalLength));
        Assert.Null(r.Share(null, 60));
        var whole = new ClipRanges(634.5);
        Assert.Equal(123_456_789, whole.Share(123_456_789, whole.TotalLength));
    }
}
