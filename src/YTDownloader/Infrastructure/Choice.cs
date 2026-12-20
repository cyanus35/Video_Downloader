namespace YTDownloader;

/// <summary>콤보 상자 항목(값 + 표시 글자).</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
