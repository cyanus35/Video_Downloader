using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace YTDownloader.Core;

public enum LogLevel { Debug = 0, Info = 1, Warn = 2, Error = 3, Fatal = 4 }

/// <summary>
/// 가벼운 비동기 파일 로거.
/// - 호출 스레드는 디스크 I/O로 막히지 않음(전용 저우선순위 스레드가 기록)
/// - 날짜/크기 기준으로 파일을 나누고 오래된 로그는 자동 삭제
/// - 최근 로그를 메모리 링 버퍼에 보관해 오류 보고서에 첨부
/// - 로깅 자체는 절대 예외를 던지지 않음
/// </summary>
public static class Log
{
    private const int RingCapacity = 600;
    private const long MaxFileBytes = 8L * 1024 * 1024;
    private const int RetentionDays = 14;

    private static readonly BlockingCollection<string> Queue = new(new ConcurrentQueue<string>(), 20_000);
    private static readonly string?[] Ring = new string?[RingCapacity];
    private static readonly object RingLock = new();
    private static int _ringNext;
    private static int _ringCount;
    private static Thread? _thread;
    private static string? _dir;
    private static StreamWriter? _writer;
    private static string? _currentPath;
    private static DateTime _currentDay;
    private static int _currentPart;
    private static long _currentSize;
    private static int _pending;
    private static int _dropped;

    public static LogLevel MinLevel { get; set; } = LogLevel.Info;
    public static string? LogDirectory => _dir;
    public static string? CurrentFile => _currentPath;

    public static void Initialize(string directory)
    {
        if (_thread != null) return;
        _dir = directory;
        try { System.IO.Directory.CreateDirectory(directory); } catch { /* 로그 폴더를 못 만들어도 앱은 계속 */ }
        CleanupOldFiles();
        _thread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "LogWriter",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    public static bool IsEnabled(LogLevel level) => level >= MinLevel;

    public static void Debug(string message) => Write(LogLevel.Debug, message, null);
    public static void Info(string message) => Write(LogLevel.Info, message, null);
    public static void Warn(string message, Exception? ex = null) => Write(LogLevel.Warn, message, ex);
    public static void Error(string message, Exception? ex = null) => Write(LogLevel.Error, message, ex);
    public static void Fatal(string message, Exception? ex = null) => Write(LogLevel.Fatal, message, ex);

    public static void Write(LogLevel level, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder(64 + (message?.Length ?? 0));
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
              .Append(' ').Append(Tag(level))
              .Append(" [").Append(Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture)).Append("] ")
              .Append(message);
            if (ex != null)
            {
                sb.AppendLine().Append("    ").Append(ex.ToString().Replace("\n", "\n    ", StringComparison.Ordinal));
            }
            var line = sb.ToString();

            // 링 버퍼에는 레벨과 무관하게 보관(오류 보고서에서 직전 상황을 보기 위함)
            lock (RingLock)
            {
                Ring[_ringNext] = line;
                _ringNext = (_ringNext + 1) % RingCapacity;
                if (_ringCount < RingCapacity) _ringCount++;
            }

            if (level < MinLevel) return;
#if DEBUG
            System.Diagnostics.Debug.WriteLine(line);
#endif
            if (_thread == null || Queue.IsAddingCompleted) return;
            Interlocked.Increment(ref _pending);
            if (!Queue.TryAdd(line))
            {
                Interlocked.Decrement(ref _pending);
                Interlocked.Increment(ref _dropped);
            }
        }
        catch
        {
            // 로깅 실패는 무시
        }
    }

    /// <summary>대기 중인 로그를 디스크에 쓸 때까지(최대 timeout) 기다림. 비정상 종료 직전에 사용.</summary>
    public static void Flush(int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref _pending) > 0 && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
    }

    public static void Shutdown()
    {
        try
        {
            if (_dropped > 0) Write(LogLevel.Warn, $"로그 대기열이 가득 차 {_dropped}개 메시지를 버렸습니다.", null);
            Queue.CompleteAdding();
            _thread?.Join(3000);
        }
        catch { }
    }

    public static IReadOnlyList<string> GetRecentLines()
    {
        lock (RingLock)
        {
            var result = new List<string>(_ringCount);
            int start = (_ringNext - _ringCount + RingCapacity) % RingCapacity;
            for (int i = 0; i < _ringCount; i++)
            {
                var l = Ring[(start + i) % RingCapacity];
                if (l != null) result.Add(l);
            }
            return result;
        }
    }

    private static void WriterLoop()
    {
        foreach (var line in Queue.GetConsumingEnumerable())
        {
            try
            {
                EnsureWriter();
                if (_writer != null)
                {
                    _writer.WriteLine(line);
                    _currentSize += Encoding.UTF8.GetByteCount(line) + 2;
                    if (Queue.Count == 0) _writer.Flush();
                }
            }
            catch
            {
                // 디스크 가득 참 등: 해당 줄은 버림
                try { _writer?.Dispose(); } catch { }
                _writer = null;
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        }
        try { _writer?.Flush(); _writer?.Dispose(); } catch { }
        _writer = null;
    }

    private static void EnsureWriter()
    {
        var today = DateTime.Now.Date;
        if (_writer != null)
        {
            if (today == _currentDay && _currentSize < MaxFileBytes) return;
            if (today == _currentDay) _currentPart++;
            else { _currentDay = today; _currentPart = 0; }
            try { _writer.Flush(); _writer.Dispose(); } catch { }
            _writer = null;
        }
        else if (today != _currentDay)
        {
            _currentDay = today;
            _currentPart = 0;
        }

        if (_dir == null) return;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var name = _currentPart == 0
                ? $"app-{today:yyyyMMdd}.log"
                : $"app-{today:yyyyMMdd}.{_currentPart}.log";
            var path = Path.Combine(_dir, name);
            try
            {
                var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length >= MaxFileBytes)
                {
                    fs.Dispose();
                    _currentPart++;
                    continue;
                }
                _currentSize = fs.Length;
                _writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = false };
                _currentPath = path;
                return;
            }
            catch (IOException)
            {
                _currentPart++;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private static void CleanupOldFiles()
    {
        try
        {
            if (_dir == null || !System.IO.Directory.Exists(_dir)) return;
            var cutoff = DateTime.Now.AddDays(-RetentionDays);
            foreach (var f in System.IO.Directory.EnumerateFiles(_dir, "app-*.log"))
            {
                try { if (File.GetLastWriteTime(f) < cutoff) File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    private static string Tag(LogLevel level) => level switch
    {
        LogLevel.Debug => "DBG",
        LogLevel.Info => "INF",
        LogLevel.Warn => "WRN",
        LogLevel.Error => "ERR",
        _ => "FTL",
    };
}
