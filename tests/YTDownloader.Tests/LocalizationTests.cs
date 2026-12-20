using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace YTDownloader.Tests;

/// <summary>표시 언어: 시스템 언어 따르기, 언어별 번역표가 코드·XAML의 모든 문구를 덮고 형식이 맞는지.</summary>
public class LocalizationTests
{
    private static readonly Regex Hangul = new("[\uAC00-\uD7A3]");
    private static readonly Regex CodeKey = new("""L\.(T|F)\("((?:[^"\\]|\\.)*)"[,)]""");
    private static readonly Regex XamlKey = new(@"^\{local:T '((?:[^'\\]|\\.)*)'\}$");
    private static readonly Regex Placeholder = new(@"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}");
    private static readonly string[] UiAttributes = { "Text", "Content", "Header", "ToolTip", "Title", "AutomationProperties.Name" };

    [Theory]
    [InlineData("ko-KR", DisplayLanguage.Korean)]
    [InlineData("ko", DisplayLanguage.Korean)]
    [InlineData("en-US", DisplayLanguage.English)]
    [InlineData("en-GB", DisplayLanguage.English)]
    [InlineData("es-MX", DisplayLanguage.Spanish)]
    [InlineData("zh-CN", DisplayLanguage.Chinese)]
    [InlineData("zh-TW", DisplayLanguage.Chinese)]
    [InlineData("ja-JP", DisplayLanguage.Japanese)]
    [InlineData("ru-RU", DisplayLanguage.Russian)]
    [InlineData("de-AT", DisplayLanguage.German)]
    [InlineData("fr-CA", DisplayLanguage.French)]
    [InlineData("pt-BR", DisplayLanguage.English)]
    [InlineData("vi-VN", DisplayLanguage.English)]
    public void System_follows_windows_display_language(string culture, DisplayLanguage expected)
        => Assert.Equal(expected, L.Resolve(DisplayLanguage.System, CultureInfo.GetCultureInfo(culture)));

    [Theory]
    [InlineData(DisplayLanguage.Korean, "en-US")]
    [InlineData(DisplayLanguage.English, "ko-KR")]
    [InlineData(DisplayLanguage.French, "ja-JP")]
    [InlineData(DisplayLanguage.Japanese, "de-DE")]
    public void Explicit_choice_wins_over_system(DisplayLanguage setting, string culture)
        => Assert.Equal(setting, L.Resolve(setting, CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Language_setting_defaults_to_system_and_survives_save()
    {
        Assert.Equal(DisplayLanguage.System, new AppSettings().Language);
        using var dir = new TestData.TempDir();
        var path = dir.File("settings.json");
        foreach (var lang in L.Choices)
        {
            var s = new AppSettings { Language = lang };
            Assert.True(SettingsStore.Save(path, s));
            Assert.Equal(lang, SettingsStore.Load(path).Language);
        }
    }

    [Fact]
    public void Invalid_language_value_falls_back_to_system()
    {
        var s = new AppSettings { Language = (DisplayLanguage)42 };
        s.Normalize();
        Assert.Equal(DisplayLanguage.System, s.Language);
    }

    public static TheoryData<DisplayLanguage> Translated => new(L.Choices.Where(l => l != DisplayLanguage.Korean));

    [Fact]
    public void Language_choices_are_complete_and_named_in_their_own_language()
    {
        Assert.Equal(8, L.Choices.Distinct().Count());
        Assert.DoesNotContain(DisplayLanguage.System, L.Choices);
        Assert.Equal(Enum.GetValues<DisplayLanguage>().Length - 1, L.Choices.Length);
        Assert.Equal(L.Choices.Length, L.Choices.Select(L.NativeName).Distinct().Count());
        Assert.Equal("日本語", L.NativeName(DisplayLanguage.Japanese));
        Assert.Equal("Español", L.NativeName(DisplayLanguage.Spanish));
        Assert.Equal(L.Choices.Length, L.Choices.Select(L.Code).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Every_ui_string_is_translated(DisplayLanguage lang)
    {
        var table = Strings.For(lang);
        Assert.NotNull(table);
        var keys = AllKeys().ToList();
        Assert.True(keys.Count > 300, $"찾은 문구가 너무 적습니다: {keys.Count}");
        var missing = new List<string>();
        foreach (var (key, where) in keys)
        {
            if (!Hangul.IsMatch(key)) continue;
            if (!table!.ContainsKey(key)) missing.Add($"{where}: {key}");
        }
        Assert.True(missing.Count == 0, $"{lang} 번역 없음:\n" + string.Join("\n", missing.Distinct()));
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Every_language_has_the_same_keys_as_english(DisplayLanguage lang)
    {
        var table = Strings.For(lang)!;
        var stale = table.Keys.Except(Strings.English.Keys).ToList();
        var missing = Strings.English.Keys.Except(table.Keys).ToList();
        Assert.True(stale.Count == 0 && missing.Count == 0,
            $"{lang}: 영어 표에 없는 키 {stale.Count}개, 빠진 키 {missing.Count}개\n" + string.Join("\n", stale.Concat(missing)));
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void Translations_keep_placeholders_edges_and_have_no_korean(DisplayLanguage lang)
    {
        var cjk = lang is DisplayLanguage.Chinese or DisplayLanguage.Japanese;
        var problems = new List<string>();
        foreach (var (ko, text) in Strings.For(lang)!)
        {
            if (Hangul.IsMatch(text)) problems.Add("한글 남음: " + text);
            if (!Placeholders(ko).SetEquals(Placeholders(text))) problems.Add($"자리 표시자 다름: {ko} → {text}");
            var args = Enumerable.Range(0, 10).Select(i => (object)i).ToArray();
            try { _ = string.Format(CultureInfo.InvariantCulture, text, args); }
            catch (FormatException) { problems.Add("서식 오류: " + text); }
            // 이어 붙이는 조각: 앞뒤 줄바꿈은 같아야 하고, 앞뒤 공백도 같아야 한다(중·일은 전각 문장부호 옆 공백 생략 가능, "~"로 끝나면 뒤 공백 생략 가능)
            var (kl, kt) = Edges(ko);
            var (tl, tt) = Edges(text);
            if (cjk) { kl = kl.Replace(" ", ""); kt = kt.Replace(" ", ""); tl = tl.Replace(" ", ""); tt = tt.Replace(" ", ""); }
            else if (kt == " " && tt.Length == 0 && text.EndsWith('~')) kt = "";
            if (kl != tl || kt != tt) problems.Add($"앞뒤 공백·줄바꿈 다름: [{ko}] → [{text}]");
        }
        Assert.True(problems.Count == 0, $"{lang}:\n" + string.Join("\n", problems));
    }

    [Theory]
    [InlineData(DisplayLanguage.Spanish, "MX", "es-MX")]
    [InlineData(DisplayLanguage.Spanish, "KR", "es-ES")]
    [InlineData(DisplayLanguage.English, "GB", "en-GB")]
    [InlineData(DisplayLanguage.English, "KR", "en-US")]
    [InlineData(DisplayLanguage.Korean, "US", "ko-KR")]
    [InlineData(DisplayLanguage.Chinese, "TW", "zh-CN")]
    [InlineData(DisplayLanguage.Chinese, "SG", "zh-SG")]
    [InlineData(DisplayLanguage.Japanese, "us", "ja-JP")]
    [InlineData(DisplayLanguage.Russian, "KZ", "ru-KZ")]
    [InlineData(DisplayLanguage.German, "AT", "de-AT")]
    [InlineData(DisplayLanguage.French, "CA", "fr-CA")]
    [InlineData(DisplayLanguage.French, null, "fr-FR")]
    public void Culture_follows_language_and_windows_country(DisplayLanguage lang, string? country, string expected)
        => Assert.Equal(expected, L.CultureName(lang, country));

    [Fact]
    public void Translate_falls_back_to_english_then_korean()
    {
        Assert.Equal("Herunterladen", L.Translate(DisplayLanguage.German, "다운로드"));
        Assert.Equal("ダウンロード", L.Translate(DisplayLanguage.Japanese, "다운로드"));
        Assert.Equal("다운로드", L.Translate(DisplayLanguage.Korean, "다운로드"));
        Assert.Equal("목록에 없는 문구", L.Translate(DisplayLanguage.French, "목록에 없는 문구"));
        // "|문맥"은 같은 원문을 쓰임새별로 달리 번역할 때만 쓰고, 한국어에서는 떼어 낸다
        Assert.Equal("다운로드", L.Translate(DisplayLanguage.Korean, "다운로드|목록"));
        Assert.Equal("Downloads", L.Translate(DisplayLanguage.German, "다운로드|목록"));
        Assert.Equal("Herunterladen", L.Translate(DisplayLanguage.German, "다운로드"));
    }

    [Theory]
    [InlineData("en", "ja-JP", "英語")]
    [InlineData("en", "fr-FR", "Anglais")]
    [InlineData("ko", "de-DE", "Koreanisch")]
    [InlineData("ja", "ru-RU", "Японский")]
    [InlineData("es-419", "es-ES", "Español (Latinoamérica)")]
    [InlineData("zh-Hans", "zh-CN", "中文（简体）")]
    public void Audio_language_names_use_the_display_language(string code, string display, string expected)
        => Assert.Equal(expected, LanguageNames.Localized(code, CultureInfo.GetCultureInfo(display)));

    [Fact]
    public void Xaml_has_no_untranslated_korean_text()
    {
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "YTDownloader"), "*.xaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file)) continue;
            var doc = XDocument.Load(file);
            foreach (var el in doc.Descendants())
            {
                foreach (var attr in el.Attributes())
                {
                    if (!UiAttributes.Contains(attr.Name.LocalName) && attr.Name.LocalName != "Name") continue;
                    if (Hangul.IsMatch(attr.Value) && !XamlKey.IsMatch(attr.Value))
                        problems.Add($"{Path.GetFileName(file)}: {attr.Name.LocalName}=\"{attr.Value}\"");
                }
                if (!el.HasElements && el.Nodes().OfType<XText>().Any(t => Hangul.IsMatch(t.Value)))
                    problems.Add($"{Path.GetFileName(file)}: <{el.Name.LocalName}> {el.Value.Trim()}");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Korean_is_returned_unchanged_by_default()
    {
        // 테스트는 기본(한국어) 상태에서 돈다: 전역 언어를 바꾸지 않는다(다른 테스트와 동시에 실행되므로).
        if (L.Current != DisplayLanguage.Korean) return;
        Assert.Equal("다운로드", L.T("다운로드"));
        Assert.Equal("영상 3개", L.F("영상 {0}개", 3));
        Assert.Equal("Download", Strings.English["다운로드"]);
    }

    [Fact]
    public void Default_download_folder_is_plain_downloads()
    {
        var folder = AppPaths.GetDefaultDownloadFolder();
        Assert.True(Path.IsPathFullyQualified(folder));
        if (AppPaths.GetDownloadsFolder() is { } downloads) Assert.Equal(downloads, folder);
    }

    // ───────────── 도우미 ─────────────

    private static (string Lead, string Trail) Edges(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && s[a] is ' ' or '\n') a++;
        while (b > a && s[b - 1] is ' ' or '\n') b--;
        return (s[..a], s[b..]);
    }

    private static HashSet<string> Placeholders(string s)
        => Placeholder.Matches(s).Select(m => m.Groups[1].Value).ToHashSet();

    private static IEnumerable<(string Key, string Where)> AllKeys()
    {
        var src = Path.Combine(RepoRoot(), "src");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file) || file.EndsWith("Strings.cs", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(file);
            foreach (Match m in CodeKey.Matches(text))
                yield return (UnescapeCSharp(m.Groups[2].Value), Path.GetFileName(file));
        }
        foreach (var file in Directory.EnumerateFiles(src, "*.xaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file)) continue;
            var doc = XDocument.Load(file);
            foreach (var attr in doc.Descendants().SelectMany(e => e.Attributes()))
            {
                var m = XamlKey.Match(attr.Value);
                if (m.Success) yield return (Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"), Path.GetFileName(file));
            }
        }
    }

    private static string UnescapeCSharp(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            char c = s[++i];
            sb.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => c });
        }
        return sb.ToString();
    }

    private static bool IsBuildOutput(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
           || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "YTDownloader.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("저장소 루트를 찾지 못했습니다.");
    }
}
