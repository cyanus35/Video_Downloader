using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace YTDownloader.Core;

public readonly record struct TransferProgress(long Done, long? Total);

/// <summary>앱 전체가 공유하는 HttpClient(연결 재사용)와 재시도·이어받기 다운로드.</summary>
public static class Http
{
    public static HttpClient Client { get; } = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // 요청별 제한 시간 사용
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"VideoDownloader/{SystemInfo.AppVersion}");
        return client;
    }

    private static void AddGitHubHeaders(HttpRequestMessage req)
    {
        if (req.RequestUri?.Host == "api.github.com")
        {
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        }
    }

    public static async Task<string> GetStringAsync(string url, TimeSpan timeout, CancellationToken ct, int maxChars = 4 * 1024 * 1024)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddGitHubHeaders(req);
        using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength > maxChars * 4L) throw new InvalidDataException(L.T("응답이 너무 큽니다."));
        var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (text.Length > maxChars) throw new InvalidDataException(L.T("응답이 너무 큽니다."));
        return text;
    }

    public static async Task<T?> GetJsonAsync<T>(string url, JsonTypeInfo<T> typeInfo, TimeSpan timeout, CancellationToken ct)
    {
        var text = await GetStringAsync(url, timeout, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize(text, typeInfo);
    }

    /// <summary>리디렉션을 따라간 최종 주소(본문은 읽지 않음).</summary>
    public static async Task<Uri?> GetFinalUrlAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return resp.RequestMessage?.RequestUri;
    }

    /// <summary>
    /// 파일 다운로드. 끊기면 Range 요청으로 이어받고, 30초 동안 데이터가 없으면 다시 연결한다.
    /// </summary>
    public static async Task DownloadFileAsync(string url, string destPath, long? expectedSize, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        const int maxAttempts = 6;
        var stallTimeout = TimeSpan.FromSeconds(30);
        for (int attempt = 1; ; attempt++)
        {
            long existing = File.Exists(destPath) ? new FileInfo(destPath).Length : 0;
            if (expectedSize is { } es)
            {
                if (existing == es) { progress?.Report(new TransferProgress(es, es)); return; }
                if (existing > es) { File.Delete(destPath); existing = 0; }
            }

            try
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(stallTimeout);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);
                using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);

                if (existing > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    File.Delete(destPath);
                    continue;
                }
                resp.EnsureSuccessStatusCode();

                bool append = existing > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                if (!append) existing = 0;
                long? total = resp.Content.Headers.ContentLength is { } len ? len + existing : expectedSize;

                await using var input = await resp.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                await using var output = new FileStream(destPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write,
                    FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);

                var buffer = new byte[1 << 16];
                long done = existing;
                long lastReport = 0;
                progress?.Report(new TransferProgress(done, total));
                while (true)
                {
                    stall.CancelAfter(stallTimeout);
                    int n = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    long now = Environment.TickCount64;
                    if (now - lastReport > 200)
                    {
                        lastReport = now;
                        progress?.Report(new TransferProgress(done, total));
                    }
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
                progress?.Report(new TransferProgress(done, total));
                if (total is { } t && done != t)
                    throw new IOException(L.F("다운로드가 완전하지 않습니다({0}/{1} 바이트).", done, t));
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && attempt < maxAttempts && IsTransient(ex))
            {
                var delay = TimeSpan.FromSeconds(Math.Min(30, 2 * attempt * attempt));
                Log.Warn($"다운로드 재시도 {attempt}/{maxAttempts - 1} ({delay.TotalSeconds:0}초 후): {url} — {ex.Message}");
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    public static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException h => h.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                                  or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                                  or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout,
        OperationCanceledException => true, // 정체(stall) 시간 초과
        IOException io => !YtDlpErrors.IsDiskFull(io),
        _ => false,
    };
}
