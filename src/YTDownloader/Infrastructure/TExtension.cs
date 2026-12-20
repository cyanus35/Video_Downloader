using System.Windows.Markup;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>XAML 문구 번역: <c>Text="{local:T '다운로드'}"</c>. 원문(한국어)을 현재 표시 언어로 바꾼다.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }

    public TExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
