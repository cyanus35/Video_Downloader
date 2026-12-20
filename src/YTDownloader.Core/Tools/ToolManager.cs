using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace YTDownloader.Core;

public enum ToolKind { YtDlp, Ffmpeg, Deno }

public enum ToolOrigin { None, Managed, Bundled, SystemPath }

public sealed class ToolInfo
{
    public required ToolKind Kind { get; init; }
    public string? Path { get; init; }
    public string? Version { get; init; }
    public ToolOrigin Origin { get; init; }
    /// <summary>앱이 설치한 경우 릴리스 태그(업데이트 비교용)</summary>
    public string? ReleaseTag { get; init; }
    public bool IsInstalled => Path != null;
    public string DisplayName => ToolManager.DisplayName(Kind);

    public string OriginText => Origin switch
    {
        ToolOrigin.Managed => L.T("앱 설치"),
        ToolOrigin.Bundled => L.T("동봉"),
        ToolOrigin.SystemPath => L.T("시스템(PATH)"),
        _ => L.T("없음"),
    };
}

public sealed record ToolProgress(ToolKind Kind, string Stage, long? Done = null, long? Total = null)
{
    public double? Fraction => Total is > 0 && Done is { } d ? Math.Clamp((double)d / Total.Value, 0, 1) : null;
}

public sealed record ToolUpdateInfo(ToolKind Kind, string? CurrentVersion, string LatestVersion, bool UpdateAvailable);

/// <summary>
/// yt-dlp / FFmpeg / Deno 찾기·설치·업데이트.
/// - 공식 GitHub 릴리스에서만 받고 SHA-256을 반드시 검증
/// - 새 버전은 별도 폴더에 풀어 실행 확인 후 폴더 교체(설치 중 실패해도 기존 버전 유지)
/// - 도구를 쓰는 작업은 임대(lease)를 잡고, 교체는 임대가 모두 끝났을 때만 수행
/// </summary>
public sealed class ToolManager
{
    private sealed record ToolSpec(ToolKind Kind, ReleaseSource Source,
        string FolderName, string ExeRelative, string[] VersionArgs, string ExeName);

    private static readonly ToolSpec[] Specs =
    {
        new(ToolKind.YtDlp, new ReleaseSource("yt-dlp/yt-dlp", "yt-dlp_win.zip", "SHA2-256SUMS"),
            "yt-dlp", "yt-dlp.exe", new[] { "--version" }, "yt-dlp.exe"),
        // FFmpeg 자동 빌드(FFmpeg-Builds). 날짜 태그 릴리스의 "ffmpeg-N-…" 파일은 올린 뒤 바뀌지 않으므로 먼저 쓰고,
        // 없으면 매일 같은 이름으로 다시 올라오는 'latest' 태그의 파일을 쓴다(다시 올리는 중에 받으면 검증에서 걸러 한 번 더 확인).
        new(ToolKind.Ffmpeg, new ReleaseSource("FFmpeg-Builds/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl-shared.zip", "checksums.sha256",
                PreferredAsset: new Regex(@"^ffmpeg-N-\d+-g[0-9a-f]+-win64-gpl-shared\.zip$", RegexOptions.CultureInvariant),
                FallbackTag: "latest"),
            "ffmpeg", @"bin\ffmpeg.exe", new[] { "-hide_banner", "-version" }, "ffmpeg.exe"),
        new(ToolKind.Deno, new ReleaseSource("denoland/deno", "deno-x86_64-pc-windows-msvc.zip", "deno-x86_64-pc-windows-msvc.zip.sha256sum"),
            "deno", "deno.exe", new[] { "--version" }, "deno.exe"),
    };

    private static readonly Version MinDeno = new(2, 3, 0);
    private const int MinNodeMajor = 22;
    private const string MarkerFile = ".installed";

    private readonly string _toolsDir;
    private readonly string _bundledDir;
    private readonly string _tempDir;
    private readonly string _cacheDir;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _installLock = new(1, 1);
    private int _leases;
    private int _swapPending;
    private bool _swapping;
    private ToolInfo _ytdlp = new() { Kind = ToolKind.YtDlp };
    private ToolInfo _ffmpeg = new() { Kind = ToolKind.Ffmpeg };
    private ToolInfo _deno = new() { Kind = ToolKind.Deno };

    public ToolManager(string toolsDir, string bundledDir, string tempDir, string cacheDir)
    {
        _toolsDir = toolsDir;
        _bundledDir = bundledDir;
        _tempDir = tempDir;
        _cacheDir = cacheDir;
    }

    public event Action? Changed;

    public ToolInfo YtDlp => Volatile.Read(ref _ytdlp);
    public ToolInfo Ffmpeg => Volatile.Read(ref _ffmpeg);
    public ToolInfo Deno => Volatile.Read(ref _deno);
    public string? NodePath { get; private set; }
    public string? NodeVersion { get; private set; }
    public string ToolsDirectory => _toolsDir;

    public ToolInfo Get(ToolKind kind) => kind switch
    {
        ToolKind.YtDlp => YtDlp,
        ToolKind.Ffmpeg => Ffmpeg,
        _ => Deno,
    };

    public string? FfmpegDir => Ffmpeg.Path is { } p ? Path.GetDirectoryName(p) : null;
    public bool HasJsRuntime => Deno.IsInstalled || NodePath != null;
    public bool IsReady => YtDlp.IsInstalled && Ffmpeg.IsInstalled && HasJsRuntime;

    /// <summary>설치가 필요한 도구(Node 22+가 있으면 Deno는 선택).</summary>
    public IReadOnlyList<ToolKind> GetMissing()
    {
        var list = new List<ToolKind>();
        if (!YtDlp.IsInstalled) list.Add(ToolKind.YtDlp);
        if (!Ffmpeg.IsInstalled) list.Add(ToolKind.Ffmpeg);
        if (!HasJsRuntime) list.Add(ToolKind.Deno);
        return list;
    }

    public static string DisplayName(ToolKind kind) => kind switch
    {
        ToolKind.YtDlp => "yt-dlp",
        ToolKind.Ffmpeg => "FFmpeg",
        _ => "Deno",
    };

    public static string Description(ToolKind kind) => kind switch
    {
        ToolKind.YtDlp => L.T("영상 정보 확인·다운로드 엔진"),
        ToolKind.Ffmpeg => L.T("영상·오디오 합치기, MP3 변환"),
        _ => L.T("YouTube 보안 검사 처리(자바스크립트 실행기)"),
    };

    public YtDlpContext CreateContext(AppSettings settings)
    {
        var yt = YtDlp.Path ?? throw new YtDlpException(new ErrorInfo(
            L.T("다운로드 엔진(yt-dlp)이 설치되어 있지 않습니다. 구성 요소를 설치하세요."), ErrorHint.InstallTools));
        return new YtDlpContext
        {
            YtDlpPath = yt,
            FfmpegDir = FfmpegDir,
            DenoPath = Deno.Path,
            NodePath = Deno.Path == null ? NodePath : null,
            CacheDir = _cacheDir,
            CookieBrowser = settings.Cookies == CookieSource.Firefox ? "firefox" : null,
        };
    }

    // ───────────── 찾기 ─────────────

    /// <summary>
    /// 도구 위치·버전 확인. 앱이 설치한 도구는 설치 기록을 신뢰해 실행하지 않는다(시작 속도).
    /// verify=true면 모두 실제로 실행해 확인(자가 진단).
    /// </summary>
    public async Task RefreshAsync(bool verify = false, CancellationToken ct = default)
    {
        var tasks = Specs.Select(s => DetectAsync(s, verify, ct)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var r in results) SetInfo(r);
        if (verify || !Deno.IsInstalled)
        {
            await DetectNodeAsync(verify, ct).ConfigureAwait(false);
        }
        else
        {
            NodePath = null;
            NodeVersion = null;
        }
        Log.Info("구성 요소: " + string.Join(", ", results.Select(r =>
            $"{r.DisplayName}={(r.IsInstalled ? r.Version + " (" + r.OriginText + ")" : "없음")}")) +
            (NodePath != null ? $", Node={NodeVersion}" : ""));
        RaiseChanged();
    }

    private void SetInfo(ToolInfo info)
    {
        switch (info.Kind)
        {
            case ToolKind.YtDlp: Volatile.Write(ref _ytdlp, info); break;
            case ToolKind.Ffmpeg: Volatile.Write(ref _ffmpeg, info); break;
            default: Volatile.Write(ref _deno, info); break;
        }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Error("구성 요소 변경 알림 처리 오류", ex); }
    }

    private IEnumerable<(string Path, ToolOrigin Origin)> Candidates(ToolSpec spec)
    {
        yield return (Path.Combine(_toolsDir, spec.FolderName, spec.ExeRelative), ToolOrigin.Managed);
        yield return (Path.Combine(_bundledDir, spec.FolderName, spec.ExeRelative), ToolOrigin.Bundled);
        yield return (Path.Combine(_bundledDir, spec.ExeName), ToolOrigin.Bundled);
        foreach (var p in SearchPath(spec.ExeName)) yield return (p, ToolOrigin.SystemPath);
    }

    private async Task<ToolInfo> DetectAsync(ToolSpec spec, bool verify, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, origin) in Candidates(spec))
        {
            string full;
            try { full = Path.GetFullPath(path); } catch { continue; }
            if (!seen.Add(full) || !File.Exists(full)) continue;
            if (spec.Kind == ToolKind.Ffmpeg && !File.Exists(Path.Combine(Path.GetDirectoryName(full)!, "ffprobe.exe")))
            {
                Log.Warn($"ffprobe.exe가 없어 이 FFmpeg는 사용하지 않습니다: {full}");
                continue;
            }

            if (origin == ToolOrigin.Managed && !verify)
            {
                var marker = ReadMarker(Path.Combine(_toolsDir, spec.FolderName));
                if (marker != null)
                    return new ToolInfo { Kind = spec.Kind, Path = full, Version = marker.Value.Version, Origin = origin, ReleaseTag = marker.Value.Tag };
            }

            var (ok, version) = await QueryVersionAsync(spec, full, ct).ConfigureAwait(false);
            if (!ok)
            {
                Log.Warn($"{DisplayName(spec.Kind)}을(를) 실행할 수 없어 건너뜁니다: {full}");
                continue;
            }
            if (spec.Kind == ToolKind.Deno && TryParseVersion(version) is { } dv && dv < MinDeno)
            {
                Log.Warn($"Deno {version}은(는) 너무 오래되어 사용하지 않습니다(최소 {MinDeno}): {full}");
                continue;
            }
            var tag = origin == ToolOrigin.Managed ? ReadMarker(Path.Combine(_toolsDir, spec.FolderName))?.Tag : null;
            return new ToolInfo { Kind = spec.Kind, Path = full, Version = version, Origin = origin, ReleaseTag = tag };
        }
        return new ToolInfo { Kind = spec.Kind };
    }

    private async Task DetectNodeAsync(bool verify, CancellationToken ct)
    {
        NodePath = null;
        NodeVersion = null;
        // Deno가 있으면 Node는 필요 없으므로 PATH 검사만(가벼움)
        foreach (var p in SearchPath("node.exe"))
        {
            try
            {
                var (code, output) = await ProcessRunner.RunSimpleAsync(p, new[] { "--version" }, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
                var v = output.Trim().TrimStart('v');
                if (code == 0 && TryParseVersion(v) is { } ver && ver.Major >= MinNodeMajor)
                {
                    NodePath = p;
                    NodeVersion = v;
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Debug($"node 확인 실패: {ex.Message}");
            }
            if (!verify) return;
        }
    }

    private static async Task<(bool Ok, string? Version)> QueryVersionAsync(ToolSpec spec, string exe, CancellationToken ct)
    {
        try
        {
            var (code, output) = await ProcessRunner.RunSimpleAsync(exe, spec.VersionArgs, TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
            if (code != 0) return (false, null);
            return (true, ParseVersion(spec.Kind, output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"{DisplayName(spec.Kind)} 버전 확인 실패: {exe}", ex);
            return (false, null);
        }
    }

    internal static string? ParseVersion(ToolKind kind, string output)
    {
        var first = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(first)) return null;
        switch (kind)
        {
            case ToolKind.Ffmpeg:
            {
                // "ffmpeg version N-130249-g1a2b3c-20261218 Copyright (c) ..."
                var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var i = Array.IndexOf(parts, "version");
                return i >= 0 && i + 1 < parts.Length ? parts[i + 1] : first;
            }
            case ToolKind.Deno:
            {
                // "deno 2.9.9 (stable, release, x86_64-pc-windows-msvc)"
                var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2 ? parts[1] : first;
            }
            default:
                return first;
        }
    }

    internal static Version? TryParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var core = new string(s.Trim().TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        if (core.Length == 0) return null;
        if (!core.Contains('.')) core += ".0";
        return Version.TryParse(core, out var v) ? v : null;
    }

    private static IEnumerable<string> SearchPath(string exeName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) yield break;
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                var d = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
                if (d.Length == 0 || !Path.IsPathFullyQualified(d)) continue;
                candidate = Path.Combine(d, exeName);
            }
            catch { continue; }
            if (File.Exists(candidate)) yield return candidate;
        }
    }

    // ───────────── 설치·업데이트 ─────────────

    public async Task<ToolUpdateInfo> CheckUpdateAsync(ToolKind kind, CancellationToken ct)
    {
        var spec = SpecOf(kind);
        var info = Get(kind);
        var asset = await GitHubReleases.ResolveAsync(spec.Source, ct).ConfigureAwait(false);
        bool available = info.Origin != ToolOrigin.Managed || !string.Equals(info.ReleaseTag, asset.Version, StringComparison.OrdinalIgnoreCase);
        return new ToolUpdateInfo(kind, info.Version, asset.Version, available);
    }

    public async Task InstallAsync(ToolKind kind, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var spec = SpecOf(kind);
        await _installLock.WaitAsync(ct).ConfigureAwait(false);
        string? newDir = null;
        try
        {
            Log.Info($"{DisplayName(kind)} 설치 시작");
            Directory.CreateDirectory(_tempDir);
            Directory.CreateDirectory(_toolsDir);
            var zipPath = Path.Combine(_tempDir, spec.Source.AssetName + ".download");
            var metaPath = zipPath + ".sha256";
            ResolvedAsset asset;
            for (int round = 1; ; round++)
            {
                progress?.Report(new ToolProgress(kind, L.T("최신 버전 확인 중")));
                asset = await GitHubReleases.ResolveAsync(spec.Source, ct).ConfigureAwait(false);
                Log.Info($"{DisplayName(kind)} {asset.Version}: {asset.Url} (SHA-256 {asset.Sha256})");

                // 같은 파일일 때만 이어받기
                if (File.Exists(zipPath) && (!File.Exists(metaPath) || !string.Equals(File.ReadAllText(metaPath).Trim(), asset.Sha256, StringComparison.OrdinalIgnoreCase)))
                    TryDeleteFile(zipPath);
                File.WriteAllText(metaPath, asset.Sha256);

                var dlProgress = new ActionProgress<TransferProgress>(p => progress?.Report(new ToolProgress(kind, L.T("내려받는 중"), p.Done, p.Total ?? asset.Size)));
                await Http.DownloadFileAsync(asset.Url, zipPath, asset.Size, dlProgress, ct).ConfigureAwait(false);

                progress?.Report(new ToolProgress(kind, L.T("파일 검증 중")));
                var actual = await ComputeSha256Async(zipPath, ct).ConfigureAwait(false);
                if (string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase)) break;

                TryDeleteFile(zipPath);
                Log.Error($"{DisplayName(kind)} SHA-256 불일치: 기대 {asset.Sha256}, 실제 {actual}");
                // 배포 쪽에서 같은 이름의 파일을 내려받는 도중에 바꿔 올렸을 수 있다 → 버전을 다시 확인해 한 번만 더 시도
                if (round >= 2) throw new InvalidDataException(L.T("내려받은 파일의 무결성 검증(SHA-256)에 실패했습니다. 다시 시도하세요."));
                Log.Warn($"{DisplayName(kind)}: 내려받는 중 배포 파일이 바뀌었을 수 있어 버전을 다시 확인합니다.");
            }

            progress?.Report(new ToolProgress(kind, L.T("압축 푸는 중")));
            newDir = Path.Combine(_toolsDir, $"{spec.FolderName}.new-{RandomSuffix()}");
            var map = BuildMap(spec, zipPath);
            await Task.Run(() => ZipSafe.Extract(zipPath, newDir, map, ct), ct).ConfigureAwait(false);
            var exe = Path.Combine(newDir, spec.ExeRelative);
            if (!File.Exists(exe)) throw new InvalidDataException(L.F("압축 파일에서 {0}을(를) 찾지 못했습니다.", spec.ExeName));

            progress?.Report(new ToolProgress(kind, L.T("동작 확인 중")));
            var (ok, version) = await QueryVersionAsync(spec, exe, ct).ConfigureAwait(false);
            if (!ok)
                throw new InvalidOperationException(L.F("{0}을(를) 실행할 수 없습니다. 백신 프로그램이 차단했다면 앱 폴더를 예외로 등록한 뒤 다시 시도하세요.", DisplayName(kind)));
            WriteMarker(newDir, asset.Version, asset.Sha256, version ?? asset.Version);

            progress?.Report(new ToolProgress(kind, L.T("설치하는 중")));
            var target = Path.Combine(_toolsDir, spec.FolderName);
            await SwapAsync(target, newDir, ct).ConfigureAwait(false);
            newDir = null;

            TryDeleteFile(zipPath);
            TryDeleteFile(metaPath);

            SetInfo(new ToolInfo
            {
                Kind = kind,
                Path = Path.Combine(target, spec.ExeRelative),
                Version = version ?? asset.Version,
                Origin = ToolOrigin.Managed,
                ReleaseTag = asset.Version,
            });
            Log.Info($"{DisplayName(kind)} {version} 설치 완료");
            progress?.Report(new ToolProgress(kind, L.T("완료")));
        }
        finally
        {
            if (newDir != null) TryDeleteDirectory(newDir);
            _installLock.Release();
        }
        RaiseChanged();
    }

    /// <summary>앱이 설치한 yt-dlp의 새 버전이 있고, 진행 중인 작업이 없을 때만 업데이트.</summary>
    public async Task<string?> TryAutoUpdateYtDlpAsync(Func<bool> isIdle, CancellationToken ct)
    {
        if (YtDlp.Origin != ToolOrigin.Managed) return null;
        var info = await CheckUpdateAsync(ToolKind.YtDlp, ct).ConfigureAwait(false);
        if (!info.UpdateAvailable)
        {
            Log.Info($"yt-dlp 최신 버전 사용 중 ({info.CurrentVersion})");
            return null;
        }
        if (!isIdle())
        {
            Log.Info("작업이 진행 중이라 yt-dlp 자동 업데이트를 미룹니다.");
            return null;
        }
        await InstallAsync(ToolKind.YtDlp, null, ct).ConfigureAwait(false);
        return info.LatestVersion;
    }

    private static Func<ZipArchiveEntry, string?> BuildMap(ToolSpec spec, string zipPath)
    {
        if (spec.Kind == ToolKind.Ffmpeg)
        {
            // ffmpeg-xxx/bin/* 만, ffplay 제외
            return e =>
            {
                var parts = e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                int bin = Array.FindIndex(parts, p => p.Equals("bin", StringComparison.OrdinalIgnoreCase));
                if (bin < 0 || bin != parts.Length - 2) return null;
                if (e.Name.Equals("ffplay.exe", StringComparison.OrdinalIgnoreCase)) return null;
                return Path.Combine("bin", e.Name);
            };
        }

        // 최상위 폴더 하나로 감싸진 압축이면 그 폴더를 벗겨낸다
        string? prefix = null;
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var firsts = zip.Entries
                .Select(e => e.FullName.Replace('\\', '/'))
                .Where(n => n.Length > 0)
                .Select(n => n.Contains('/') ? n[..(n.IndexOf('/') + 1)] : null)
                .Distinct()
                .ToList();
            if (firsts.Count == 1 && firsts[0] != null) prefix = firsts[0];
        }
        return e =>
        {
            var name = e.FullName.Replace('\\', '/');
            if (prefix != null)
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
                name = name[prefix.Length..];
            }
            return name.Length == 0 ? null : name.Replace('/', Path.DirectorySeparatorChar);
        };
    }

    private async Task SwapAsync(string target, string newDir, CancellationToken ct)
    {
        await BeginSwapAsync(ct).ConfigureAwait(false);
        try
        {
            string? oldDir = null;
            if (Directory.Exists(target))
            {
                oldDir = target + ".old-" + RandomSuffix();
                await RetryIoAsync(() => Directory.Move(target, oldDir), ct).ConfigureAwait(false);
            }
            try
            {
                await RetryIoAsync(() => Directory.Move(newDir, target), ct).ConfigureAwait(false);
            }
            catch
            {
                if (oldDir != null)
                {
                    try { Directory.Move(oldDir, target); } catch (Exception ex) { Log.Error("이전 버전 복구 실패", ex); }
                }
                throw;
            }
            if (oldDir != null) TryDeleteDirectory(oldDir);
        }
        finally
        {
            EndSwap();
        }
    }

    // ───────────── 임대(lease) ─────────────

    /// <summary>도구를 실행하는 동안 잡아 두는 임대. 교체(업데이트)가 대기 중이면 끝날 때까지 기다린다.</summary>
    public async Task<IDisposable> AcquireLeaseAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_swapping && _swapPending == 0)
                {
                    _leases++;
                    return new Lease(this);
                }
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    public bool HasActiveLeases { get { lock (_gate) return _leases > 0; } }

    private void ReleaseLease()
    {
        lock (_gate) _leases = Math.Max(0, _leases - 1);
    }

    private async Task BeginSwapAsync(CancellationToken ct)
    {
        lock (_gate) _swapPending++;
        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_leases == 0 && !_swapping)
                    {
                        _swapping = true;
                        return;
                    }
                }
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_gate) _swapPending--;
        }
    }

    private void EndSwap()
    {
        lock (_gate) _swapping = false;
    }

    private sealed class Lease : IDisposable
    {
        private ToolManager? _owner;
        public Lease(ToolManager owner) => _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseLease();
    }

    // ───────────── 도우미 ─────────────

    private static ToolSpec SpecOf(ToolKind kind) => Specs.First(s => s.Kind == kind);

    private static (string Tag, string Version)? ReadMarker(string dir)
    {
        try
        {
            var path = Path.Combine(dir, MarkerFile);
            if (!File.Exists(path)) return null;
            string? tag = null, version = null;
            foreach (var line in File.ReadAllLines(path))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (key == "tag") tag = value;
                else if (key == "version") version = value;
            }
            return tag != null && version != null ? (tag, version) : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"설치 기록을 읽지 못했습니다: {dir}", ex);
            return null;
        }
    }

    private static void WriteMarker(string dir, string tag, string sha256, string version)
    {
        var sb = new StringBuilder();
        sb.Append("tag=").Append(tag).Append('\n');
        sb.Append("version=").Append(version).Append('\n');
        sb.Append("sha256=").Append(sha256).Append('\n');
        sb.Append("installed=").Append(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)).Append('\n');
        AtomicFile.WriteAllText(Path.Combine(dir, MarkerFile), sb.ToString());
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task RetryIoAsync(Action action, CancellationToken ct)
    {
        for (int i = 1; ; i++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (i < 8 && ex is IOException or UnauthorizedAccessException)
            {
                // 백신이 새 파일을 검사하는 동안 잠시 잠길 수 있음
                await Task.Delay(400 * i, ct).ConfigureAwait(false);
            }
        }
    }

    private static string RandomSuffix() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    internal static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Debug($"파일 삭제 실패(무시): {path} — {ex.Message}"); }
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Debug($"폴더 삭제 실패(다음 시작 때 정리): {path} — {ex.Message}");
        }
    }

    /// <summary>시작 시 이전 설치/업데이트의 잔여 폴더(.new-*, .old-*)와 임시 파일 정리.</summary>
    public void CleanupLeftovers()
    {
        try
        {
            if (!Directory.Exists(_toolsDir)) return;
            foreach (var d in Directory.EnumerateDirectories(_toolsDir))
            {
                var name = Path.GetFileName(d);
                if (name.Contains(".new-", StringComparison.Ordinal) || name.Contains(".old-", StringComparison.Ordinal))
                    TryDeleteDirectory(d);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("도구 폴더 정리 실패: " + ex.Message);
        }
    }
}

/// <summary>동기화 컨텍스트로 넘기지 않고 바로 호출하는 IProgress(백그라운드에서 사용).</summary>
public sealed class ActionProgress<T> : IProgress<T>
{
    private readonly Action<T> _action;
    public ActionProgress(Action<T> action) => _action = action;
    public void Report(T value)
    {
        try { _action(value); }
        catch (Exception ex) { Log.Warn("진행률 처리 오류", ex); }
    }
}
