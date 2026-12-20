using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace YTDownloader.Core;

public sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("published_at")] public DateTime? PublishedAt { get; set; }
    [JsonPropertyName("assets")] public List<GitHubAsset>? Assets { get; set; }
}

public sealed class GitHubAsset
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("digest")] public string? Digest { get; set; }
    [JsonPropertyName("updated_at")] public DateTime? UpdatedAt { get; set; }
}

/// <summary>설치할 파일: 주소와 반드시 검증할 SHA-256.</summary>
public sealed record ResolvedAsset(string Name, string Url, long? Size, string Sha256, string Version);

/// <summary>
/// 내려받을 파일을 찾는 방법.
/// <para><paramref name="PreferredAsset"/>: 최신 릴리스에 이 패턴과 맞는 파일(빌드마다 이름이 달라 올린 뒤 바뀌지 않는 파일)이
/// 있으면 <paramref name="AssetName"/>보다 먼저 쓴다.</para>
/// <para><paramref name="FallbackTag"/>: 최신 릴리스에 둘 다 없을 때 볼 고정 태그(예: FFmpeg 빌드의 'latest').</para>
/// </summary>
public sealed record ReleaseSource(string Repo, string AssetName, string? SumsAssetName,
    Regex? PreferredAsset = null, string? FallbackTag = null);

/// <summary>
/// GitHub 릴리스에서 파일 주소와 SHA-256을 찾는다.
/// API(digest 필드) → 체크섬 파일 → (API 제한 시) 웹 주소 + 체크섬 파일 순으로 시도.
/// 체크섬을 끝내 확인할 수 없으면 설치를 거부한다(변조된 파일 실행 방지).
/// </summary>
public static partial class GitHubReleases
{
    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"(?<!\d)(\d{4})-(\d{2})-(\d{2})(?!\d)")]
    private static partial Regex DateInTagRegex();

    private static string ChecksumMissing => L.T("검증용 체크섬을 확인할 수 없어 설치를 중단했습니다.");

    public static async Task<ResolvedAsset> ResolveAsync(ReleaseSource src, CancellationToken ct)
    {
        // 1) GitHub API: 최신 릴리스 → (없으면) 고정 태그
        try
        {
            var r = await ResolveViaApiAsync(src, null, ct).ConfigureAwait(false);
            if (r == null && src.FallbackTag != null)
                r = await ResolveViaApiAsync(src, src.FallbackTag, ct).ConfigureAwait(false);
            if (r != null) return r;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"{src.Repo}: GitHub API 조회 실패, 대체 경로 사용 — {ex.Message}");
        }

        // 2) 대체 경로(API 사용량 제한 403/429 등): 웹 주소와 체크섬 파일만으로 확인
        if (src.SumsAssetName == null) throw new InvalidOperationException(ChecksumMissing);
        var latest = await LatestTagViaWebAsync(src.Repo, ct).ConfigureAwait(false);
        var hit = await ResolveViaSumsAsync(src, latest, ct).ConfigureAwait(false);
        if (hit == null && src.FallbackTag != null && src.FallbackTag != latest)
            hit = await ResolveViaSumsAsync(src, src.FallbackTag, ct).ConfigureAwait(false);
        return hit ?? throw new InvalidOperationException(ChecksumMissing);
    }

    private static async Task<ResolvedAsset?> ResolveViaApiAsync(ReleaseSource src, string? tag, CancellationToken ct)
    {
        var url = tag == null
            ? $"https://api.github.com/repos/{src.Repo}/releases/latest"
            : $"https://api.github.com/repos/{src.Repo}/releases/tags/{Uri.EscapeDataString(tag)}";
        var rel = await Http.GetJsonAsync(url, CompactJsonContext.Default.GitHubRelease, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        var assets = rel?.Assets?.Where(a => a.Name != null && a.BrowserDownloadUrl != null && IsGitHubUrl(a.BrowserDownloadUrl)).ToList();
        var asset = (src.PreferredAsset is { } pattern ? assets?.FirstOrDefault(a => pattern.IsMatch(a.Name!)) : null)
                    ?? assets?.FirstOrDefault(a => a.Name == src.AssetName);
        if (rel == null || asset == null)
        {
            Log.Warn($"{src.Repo}: {(tag == null ? "최신 릴리스" : $"'{tag}' 릴리스")}({rel?.TagName ?? "?"})에서 {src.AssetName}을(를) 찾지 못했습니다.");
            return null;
        }

        var sha = ParseDigest(asset.Digest);
        if (sha == null && src.SumsAssetName != null)
        {
            var sumsUrl = rel.Assets!.FirstOrDefault(a => a.Name == src.SumsAssetName)?.BrowserDownloadUrl;
            if (sumsUrl != null && IsGitHubUrl(sumsUrl))
                sha = await FetchSumAsync(sumsUrl, asset.Name!, ct).ConfigureAwait(false);
        }
        if (sha == null)
        {
            Log.Warn($"{src.Repo}: {asset.Name}의 체크섬을 찾지 못했습니다.");
            return null;
        }
        return new ResolvedAsset(asset.Name!, asset.BrowserDownloadUrl!, asset.Size > 0 ? asset.Size : null, sha,
            VersionOf(src, rel.TagName, asset.UpdatedAt ?? rel.PublishedAt));
    }

    private static async Task<ResolvedAsset?> ResolveViaSumsAsync(ReleaseSource src, string tag, CancellationToken ct)
    {
        var baseUrl = $"https://github.com/{src.Repo}/releases/download/{Uri.EscapeDataString(tag)}/";
        if (await FetchTextAsync(baseUrl + src.SumsAssetName, ct).ConfigureAwait(false) is not { } text) return null;
        if (src.PreferredAsset != null && FindSum(text, src.PreferredAsset) is { } pref)
            return new ResolvedAsset(pref.Name, baseUrl + Uri.EscapeDataString(pref.Name), null, pref.Sha256, VersionOf(src, tag, null));
        return ParseSums(text, src.AssetName) is { } sha
            ? new ResolvedAsset(src.AssetName, baseUrl + src.AssetName, null, sha, VersionOf(src, tag, null))
            : null;
    }

    /// <summary>
    /// 버전 표시·비교용 이름. 일반 릴리스는 태그 그대로.
    /// 고정 태그를 쓰는 배포(FFmpeg 자동 빌드)는 같은 빌드가 'latest'와 날짜 태그 두 곳에 올라오므로
    /// 어느 쪽에서 받았든 같은 이름이 되도록 "latest-빌드날짜"로 맞춘다.
    /// </summary>
    internal static string VersionOf(ReleaseSource src, string? releaseTag, DateTime? stamp)
    {
        if (src.FallbackTag == null) return string.IsNullOrEmpty(releaseTag) ? "?" : releaseTag;
        DateTime date;
        if (stamp is { } s) date = s.ToUniversalTime();
        else if (releaseTag != null && DateInTagRegex().Match(releaseTag) is { Success: true } m &&
                 DateTime.TryParseExact(m.Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                     System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d))
            date = d;
        else date = DateTime.UtcNow;
        return $"{src.FallbackTag}-{date:yyyyMMdd}";
    }

    private static async Task<string> LatestTagViaWebAsync(string repo, CancellationToken ct)
    {
        var final = await Http.GetFinalUrlAsync($"https://github.com/{repo}/releases/latest", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return TagFromReleaseUrl(final) ?? throw new InvalidOperationException(L.T("최신 버전 정보를 가져오지 못했습니다. 인터넷 연결을 확인하세요."));
    }

    internal static string? ParseDigest(string? digest)
    {
        if (string.IsNullOrEmpty(digest)) return null;
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[prefix.Length..].Trim();
        return Sha256Regex().IsMatch(hex) ? hex.ToLowerInvariant() : null;
    }

    internal static string? TagFromReleaseUrl(Uri? uri)
    {
        if (uri == null) return null;
        var path = uri.AbsolutePath;
        var i = path.IndexOf("/releases/tag/", StringComparison.Ordinal);
        if (i < 0) return null;
        var tag = Uri.UnescapeDataString(path[(i + "/releases/tag/".Length)..].Trim('/'));
        return tag.Length is > 0 and < 100 ? tag : null;
    }

    private static bool IsGitHubUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
           (u.Host == "github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));

    private static async Task<string?> FetchTextAsync(string url, CancellationToken ct)
    {
        try
        {
            return await Http.GetStringAsync(url, TimeSpan.FromSeconds(30), ct, maxChars: 1024 * 1024).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"체크섬 파일을 가져오지 못했습니다: {url} — {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> FetchSumAsync(string url, string assetName, CancellationToken ct)
        => await FetchTextAsync(url, ct).ConfigureAwait(false) is { } text ? ParseSums(text, assetName) : null;

    /// <summary>
    /// "해시  파일명" / "해시 *파일명" 형식의 목록, 또는 해시 하나만 담긴 파일(PowerShell Get-FileHash 출력 포함)을 해석.
    /// </summary>
    internal static string? ParseSums(string text, string assetName)
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hash, names) in SumLines(text))
        {
            all.Add(hash);
            if (names.Any(n => string.Equals(n, assetName, StringComparison.Ordinal))) return hash;
        }
        // 해시가 하나뿐이면 그 해시(다른 파일의 해시라면 내려받은 뒤 검증에서 걸러진다)
        return all.Count == 1 ? all.First() : null;
    }

    /// <summary>체크섬 목록에서 이름이 패턴과 맞는 첫 파일.</summary>
    internal static (string Name, string Sha256)? FindSum(string text, Regex namePattern)
    {
        foreach (var (hash, names) in SumLines(text))
        {
            var name = names.FirstOrDefault(namePattern.IsMatch);
            if (name != null) return (name, hash);
        }
        return null;
    }

    private static IEnumerable<(string Hash, List<string> Names)> SumLines(string text)
    {
        foreach (var rawLine in text.Split('\n'))
        {
            var tokens = rawLine.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var hashToken = tokens.FirstOrDefault(t => Sha256Regex().IsMatch(t));
            if (hashToken == null) continue;
            var names = new List<string>();
            foreach (var t in tokens)
            {
                if (ReferenceEquals(t, hashToken)) continue;
                var name = t.TrimStart('*');
                var slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
                if (slash >= 0) name = name[(slash + 1)..];
                if (name.Length > 0) names.Add(name);
            }
            yield return (hashToken.ToLowerInvariant(), names);
        }
    }
}
