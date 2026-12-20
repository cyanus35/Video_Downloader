using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace YTDownloader.Core;

public sealed class ProcessRunOptions
{
    public required string FileName { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
    public string? WorkingDirectory { get; init; }
    public bool LowPriority { get; init; }
    /// <summary>stdout 전체를 문자열로 모을지(-J 등). 줄 콜백과 함께 쓸 수 있다.</summary>
    public bool CaptureStdOut { get; init; }
    /// <summary>stdout 수집 최대 문자 수(초과 시 예외). 비정상 출력으로 메모리가 폭증하는 것을 방지.</summary>
    public int MaxStdOutChars { get; init; } = 64 * 1024 * 1024;
    public Action<string>? OnStdOutLine { get; init; }
    public Action<string>? OnStdErrLine { get; init; }
    public TimeSpan? Timeout { get; init; }
    public int StdErrTailLines { get; init; } = 300;
    /// <summary>로그에 남길 이름(예: "yt-dlp 정보")</summary>
    public string? DisplayName { get; init; }
}

public sealed record ProcessResult(int ExitCode, string StdOut, IReadOnlyList<string> StdErr, bool TimedOut, TimeSpan Elapsed);

/// <summary>
/// 외부 프로그램 실행기.
/// - UTF-8 고정, 창 없음, 작업 개체 등록, 선택적 낮은 우선순위
/// - stdout/stderr를 각각 줄 단위로 비동기 읽기(버퍼가 차서 교착되는 문제 방지)
/// - 취소/시간 초과 시 프로세스 트리 전체 종료
/// </summary>
public static class ProcessRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static async Task<ProcessResult> RunAsync(ProcessRunOptions o, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo
        {
            FileName = o.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            WorkingDirectory = o.WorkingDirectory ?? Path.GetDirectoryName(o.FileName) ?? "",
        };
        foreach (var a in o.Arguments) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["DENO_NO_UPDATE_CHECK"] = "1";
        psi.Environment["DENO_NO_PROMPT"] = "1";

        var name = o.DisplayName ?? Path.GetFileNameWithoutExtension(o.FileName);
        if (Log.IsEnabled(LogLevel.Debug))
            Log.Debug($"[{name}] 실행: {YtDlpArgs.ToDisplayString(o.FileName, o.Arguments)}");

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var sw = Stopwatch.StartNew();
        try
        {
            if (!process.Start()) throw new InvalidOperationException(L.F("{0} 프로세스를 시작하지 못했습니다.", name));
        }
        catch (Win32Exception ex)
        {
            Log.Error($"[{name}] 시작 실패: {o.FileName}", ex);
            throw new ProcessStartException(o.FileName, ex);
        }

        JobObject.TryAssign(process);
        if (o.LowPriority)
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* 이미 종료되었을 수 있음 */ }
        }
        try { process.StandardInput.Close(); } catch { }

        var stdout = o.CaptureStdOut ? new StringBuilder() : null;
        var stderrTail = new Queue<string>();
        var errLock = new object();
        int pid = SafePid(process);
        bool overflow = false;

        var outTask = Task.Run(async () =>
        {
            var reader = process.StandardOutput;
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (stdout != null && !overflow)
                {
                    if (stdout.Length + line.Length > o.MaxStdOutChars)
                    {
                        overflow = true;
                        stdout.Clear();
                        KillTree(process, name);
                        continue;
                    }
                    stdout.Append(line).Append('\n');
                }
                try { o.OnStdOutLine?.Invoke(line); }
                catch (Exception ex) { Log.Warn($"[{name}] 출력 처리 오류", ex); }
            }
        }, CancellationToken.None);

        var errTask = Task.Run(async () =>
        {
            var reader = process.StandardError;
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                lock (errLock)
                {
                    stderrTail.Enqueue(line);
                    while (stderrTail.Count > o.StdErrTailLines) stderrTail.Dequeue();
                }
                try { o.OnStdErrLine?.Invoke(line); }
                catch (Exception ex) { Log.Warn($"[{name}] 오류 출력 처리 오류", ex); }
            }
        }, CancellationToken.None);

        bool timedOut = false;
        using var timeoutCts = o.Timeout is { } t ? new CancellationTokenSource(t) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
            KillTree(process, name);
            Log.Info(timedOut ? $"[{name}] 시간 초과로 종료 (pid {pid})" : $"[{name}] 취소로 종료 (pid {pid})");
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            catch (TimeoutException) { Log.Warn($"[{name}] 종료 대기 시간 초과 (pid {pid})"); }
        }

        // 손자 프로세스가 파이프를 물고 있으면 EOF가 늦을 수 있으므로 제한 시간만 기다린다
        try
        {
            await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Warn($"[{name}] 출력 스트림이 닫히지 않아 읽기를 중단합니다.");
        }
        catch (Exception ex)
        {
            Log.Warn($"[{name}] 출력 읽기 오류", ex);
        }

        sw.Stop();
        if (overflow) throw new InvalidDataException(L.F("{0} 출력이 비정상적으로 큽니다.", name));
        int exitCode;
        try { exitCode = process.HasExited ? process.ExitCode : -1; }
        catch { exitCode = -1; }

        ct.ThrowIfCancellationRequested();

        List<string> errLines;
        lock (errLock) errLines = stderrTail.ToList();
        Log.Debug($"[{name}] 종료 코드 {exitCode}, {sw.Elapsed.TotalSeconds:0.0}초");
        return new ProcessResult(exitCode, stdout?.ToString() ?? "", errLines, timedOut, sw.Elapsed);
    }

    /// <summary>짧은 명령(버전 확인 등)을 실행하고 stdout+stderr를 돌려준다.</summary>
    public static async Task<(int ExitCode, string Output)> RunSimpleAsync(string fileName, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        var lines = new List<string>();
        var r = await RunAsync(new ProcessRunOptions
        {
            FileName = fileName,
            Arguments = args,
            CaptureStdOut = true,
            Timeout = timeout,
            StdErrTailLines = 50,
            DisplayName = Path.GetFileNameWithoutExtension(fileName),
        }, ct).ConfigureAwait(false);
        var text = r.StdOut + string.Join("\n", r.StdErr);
        return (r.TimedOut ? -2 : r.ExitCode, text.Trim());
    }

    private static void KillTree(Process p, string name)
    {
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            Log.Debug($"[{name}] 종료 중 오류(무시): {ex.Message}");
        }
    }

    private static int SafePid(Process p)
    {
        try { return p.Id; } catch { return -1; }
    }
}
