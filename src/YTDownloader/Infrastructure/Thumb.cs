using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>
/// 썸네일 비동기 로더(첨부 속성). 목록 항목이 화면에 보일 때만 불러오고,
/// 표시 크기로 작게 디코딩해 메모리를 아낀다. 최근 이미지는 작은 캐시에 보관.
/// 사용: &lt;Image local:Thumb.Url="{Binding ThumbnailUrl}" local:Thumb.DecodeWidth="160"/&gt;
/// </summary>
public static class Thumb
{
    private const int CacheCapacity = 120;
    private static readonly SemaphoreSlim Gate = new(4);
    private static readonly LinkedList<(string Key, ImageSource Image)> Lru = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image)>> Map = new();

    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url", typeof(string), typeof(Thumb), new PropertyMetadata(null, OnUrlChanged));

    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.RegisterAttached(
        "DecodeWidth", typeof(int), typeof(Thumb), new PropertyMetadata(160));

    public static string? GetUrl(DependencyObject d) => (string?)d.GetValue(UrlProperty);
    public static void SetUrl(DependencyObject d, string? value) => d.SetValue(UrlProperty, value);
    public static int GetDecodeWidth(DependencyObject d) => (int)d.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(DependencyObject d, int value) => d.SetValue(DecodeWidthProperty, value);

    private static async void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image img) return;
        var url = e.NewValue as string;
        img.Source = null;
        if (string.IsNullOrWhiteSpace(url)) return;
        int width = GetDecodeWidth(img);
        var key = width + "|" + url;
        if (TryGetCached(key, out var cached))
        {
            img.Source = cached;
            return;
        }
        try
        {
            var image = await LoadAsync(url, width);
            if (image == null) return;
            AddCached(key, image);
            // 재활용된 항목이면 그새 다른 주소가 지정되었을 수 있음
            if (string.Equals(GetUrl(img), url, StringComparison.Ordinal)) img.Source = image;
        }
        catch (Exception ex)
        {
            Log.Debug($"썸네일 불러오기 실패: {url} — {ex.Message}");
        }
    }

    private static async Task<ImageSource?> LoadAsync(string url, int width)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return null;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var resp = await Http.Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength > 4 * 1024 * 1024) return null;
            var data = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            if (data.Length == 0 || data.Length > 4 * 1024 * 1024) return null;
            return Decode(data, width);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static BitmapSource? Decode(byte[] data, int width)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > 0) bmp.DecodePixelWidth = width;
            bmp.StreamSource = new MemoryStream(data, writable: false);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or IOException)
        {
            return null;
        }
    }

    private static bool TryGetCached(string key, out ImageSource image)
    {
        lock (Lru)
        {
            if (Map.TryGetValue(key, out var node))
            {
                Lru.Remove(node);
                Lru.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }
        image = null!;
        return false;
    }

    private static void AddCached(string key, ImageSource image)
    {
        lock (Lru)
        {
            if (Map.ContainsKey(key)) return;
            var node = Lru.AddFirst((key, image));
            Map[key] = node;
            while (Lru.Count > CacheCapacity)
            {
                var last = Lru.Last!;
                Lru.RemoveLast();
                Map.Remove(last.Value.Key);
            }
        }
    }
}
