using System.Text.Json;
using System.Text.Json.Serialization;

namespace YTDownloader.Core;

/// <summary>리플렉션 없이 빠르게 직렬화하기 위한 System.Text.Json 소스 생성 컨텍스트(시작 속도·메모리 절약).</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class AppJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(
    WriteIndented = false,
    UseStringEnumConverter = true,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(List<DownloadRecord>))]
[JsonSerializable(typeof(GitHubRelease))]
internal partial class CompactJsonContext : JsonSerializerContext
{
}
