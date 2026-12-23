using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace YTDownloader.Core;

/// <summary>영상 제목을 Windows에서 안전한 파일 이름으로 바꾼다.</summary>
public static partial class FileNameSanitizer
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>
    /// 금지 문자는 yt-dlp와 같은 방식으로 비슷하게 생긴 전각 문자로 바꾸고(제목이 자연스럽게 보이도록),
    /// 제어/방향 제어 문자 제거, 공백 정리, 끝의 마침표/공백 제거, 예약어 회피, 길이 제한(문자 단위가 깨지지 않게)을 수행한다.
    /// </summary>
    public static string Sanitize(string? name, int maxLength = 150, string fallback = "video")
    {
        if (maxLength < 1) maxLength = 1;
        var sb = new StringBuilder(name?.Length ?? 0);
        if (name != null)
        {
            foreach (var ch in name)
            {
                switch (ch)
                {
                    case '"': sb.Append('＂'); break;
                    case '*': sb.Append('＊'); break;
                    case ':': sb.Append('：'); break;
                    case '<': sb.Append('＜'); break;
                    case '>': sb.Append('＞'); break;
                    case '?': sb.Append('？'); break;
                    case '|': sb.Append('｜'); break;
                    case '/': sb.Append('⧸'); break;
                    case '\\': sb.Append('⧹'); break;
                    case '\t':
                    case '\r':
                    case '\n':
                        sb.Append(' ');
                        break;
                    default:
                        if (char.IsControl(ch) || IsInvisibleFormatting(ch)) continue;
                        sb.Append(ch);
                        break;
                }
            }
        }

        var text = CollapseWhitespace(sb.ToString()).Trim().TrimEnd('.', ' ');
        if (text.Length == 0) text = fallback;
        text = Shorten(text, maxLength);
        if (text.Length == 0) text = fallback;

        var stem = text.Split('.')[0].TrimEnd();
        if (Reserved.Contains(stem)) text = "_" + text;
        return text;
    }

    /// <summary>
    /// 길면 뒤를 자른다. 끝에 구간 표시(<see cref="TimeCode.FileSuffix"/>)가 있으면 그 앞을 잘라 표시는 남긴다:
    /// 한 영상에서 받은 여러 구간을 이름으로 구별할 수 있게.
    /// </summary>
    private static string Shorten(string s, int maxLength)
    {
        if (s.Length <= maxLength) return s;
        var suffix = RangeSuffixRegex().Match(s).Value;
        if (maxLength - suffix.Length < 8) suffix = ""; // 제목이 거의 남지 않으면 제목이 먼저
        return TruncateTextElements(s[..^suffix.Length], maxLength - suffix.Length).TrimEnd('.', ' ') + suffix;
    }

    [GeneratedRegex(@" \(\d+(\.\d\d){1,2}-\d+(\.\d\d){1,2}\)$")]
    private static partial Regex RangeSuffixRegex();

    /// <summary>글자(서로게이트 쌍, 결합 문자, 이모지 시퀀스)를 쪼개지 않고 자른다.</summary>
    public static string TruncateTextElements(string s, int maxChars)
    {
        if (s.Length <= maxChars) return s;
        int len = 0;
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext())
        {
            var element = (string)e.Current;
            if (len + element.Length > maxChars) break;
            len += element.Length;
        }
        return s[..len];
    }

    /// <summary>같은 이름의 파일이 있으면 "제목 (2).mp4"처럼 겹치지 않는 경로를 만든다.</summary>
    public static string UniquePath(string folder, string baseName, string extension)
    {
        if (!string.IsNullOrEmpty(extension) && !extension.StartsWith('.')) extension = "." + extension;
        var first = Path.Combine(folder, baseName + extension);
        if (!File.Exists(first) && !Directory.Exists(first)) return first;
        for (int i = 2; i < 10_000; i++)
        {
            var candidate = Path.Combine(folder, $"{baseName} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(folder, $"{baseName} ({Guid.NewGuid():N}){extension}");
    }

    private static bool IsInvisibleFormatting(char ch) => ch is
        '\u200E' or '\u200F' or '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E' or
        '\u2066' or '\u2067' or '\u2068' or '\u2069' or '\uFEFF';

    private static string CollapseWhitespace(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool prevSpace = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace) sb.Append(' ');
                prevSpace = true;
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }
}
