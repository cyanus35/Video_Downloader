using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using YTDownloader.Core;

namespace YTDownloader;

/// <summary>
/// 한 번에 하나만 실행. 두 번째 실행은 주소(있으면)를 첫 번째 프로그램에 넘기고 끝난다.
/// 파이프는 현재 사용자만 접속 가능(PipeOptions.CurrentUserOnly).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly string _id;
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public SingleInstance()
    {
        string user;
        try { user = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName; }
        catch { user = Environment.UserName; }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user + "|" + AppPaths.DataDir.ToLowerInvariant())))[..16];
        _id = "VideoDownloader-" + hash;
    }

    public bool TryAcquire()
    {
        try
        {
            _mutex = new Mutex(true, @"Local\" + _id, out bool created);
            if (!created)
            {
                // 이전 실행이 비정상 종료되어 버려진 뮤텍스면 소유권을 얻는다
                try
                {
                    if (_mutex.WaitOne(0)) return true;
                }
                catch (AbandonedMutexException)
                {
                    return true;
                }
                _mutex.Dispose();
                _mutex = null;
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("단일 실행 확인 실패(계속 진행)", ex);
            return true;
        }
    }

    /// <summary>이미 실행 중인 프로그램에 메시지 전달. 실패하면 false.</summary>
    public bool SendToPrimary(string? url)
    {
        try
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            using var client = new NamedPipeClientStream(".", _id, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var msg = string.IsNullOrWhiteSpace(url) ? "ACTIVATE" : "URL " + url.Trim();
            var bytes = Encoding.UTF8.GetBytes(msg);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("실행 중인 프로그램에 전달 실패", ex);
            return false;
        }
    }

    /// <summary>다른 실행에서 오는 메시지 수신 시작. 콜백 인수: 주소(없으면 null).</summary>
    public void StartServer(Action<string?> onMessage)
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var ms = new MemoryStream();
                    var buffer = new byte[4096];
                    int n;
                    while (ms.Length < 64 * 1024 && (n = await server.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                        ms.Write(buffer, 0, n);
                    var msg = Encoding.UTF8.GetString(ms.ToArray()).Trim();
                    Log.Info($"다른 실행에서 메시지 받음: {(msg.Length > 200 ? msg[..200] : msg)}");
                    onMessage(msg.StartsWith("URL ", StringComparison.Ordinal) ? msg[4..].Trim() : null);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warn("단일 실행 파이프 오류", ex);
                    try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, CancellationToken.None);
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
    }
}
