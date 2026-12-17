using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using Xunit;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 配置里的语言字段:持久化、缺省值和不认识的值。
/// </summary>
public sealed class LanguageTests
{
    [Theory]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]           // 大小写不敏感
    [InlineData(" en ", "en")]
    [InlineData("", "zh-CN")]          // 没配置:默认中文
    [InlineData("fr", "zh-CN")]        // 不支持的语言:回退中文
    [InlineData(null, "zh-CN")]
    public void UnsupportedOrMissingLanguage_FallsBackToChinese(string? configured, string expected)
    {
        Assert.Equal(expected, Strings.Normalize(configured));
        Assert.Equal(expected == "en", Strings.IsEnglish(new AppConfig { Language = configured! }));
    }

    [Fact]
    public void DefaultLanguage_IsChinese_AndOnlyChineseAndEnglishAreOffered()
    {
        Assert.Equal("zh-CN", new AppConfig().Language);
        Assert.Equal(["zh-CN", "en"], Strings.SupportedLanguages);
    }

    [Fact]
    public void Language_IsPersisted_AndSurvivesRoundTrip()
    {
        var config = new AppConfig { Language = "en" };
        var copy = config.Clone();
        Assert.Equal("en", copy.Language);
        copy.Language = "zh-CN";
        Assert.Equal("zh-CN", copy.Language); // 改的是副本
        Assert.NotEqual(config.Language, copy.Language); // Clone 是深拷贝,改副本不能影响原配置
    }

    [Fact]
    public void Language_IsReadFromTheConfigFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"lang-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "config.json"), "{\"Language\":\"en\"}");
            Assert.Equal("en", AppConfig.LoadFrom(directory).Language);
            File.Delete(Path.Combine(directory, "config.json"));
            Assert.Equal("zh-CN", AppConfig.LoadFrom(directory).Language); // 没有配置文件:默认中文
        }
        finally { Directory.Delete(directory, true); }
    }
}

/// <summary>
/// 取文案和格式化的行为。会切换全局语言,而 SettingsFormTests 的测试按当前语言生成默认配置里的
/// 设备名和工位名,所以两类测试共用同一个不并行的集合。
/// </summary>
[Collection("Settings form")]
public sealed class StringsTests
{
    private static T InLanguage<T>(string language, Func<T> action)
    {
        var previous = Strings.Language;
        Strings.Use(language);
        try { return action(); }
        finally { Strings.Use(previous); }
    }

    [Fact]
    public void ChineseIsTheDefault_AndEnglishIsUsedOnlyInEnglishMode()
    {
        Assert.Equal("参数设置", Strings.Tr("参数设置"));
        Assert.Equal("Settings", InLanguage("en", () => Strings.Tr("参数设置")));
        Assert.Equal("zh-CN", Strings.Language); // 切换之后恢复成原来的语言
    }

    [Fact]
    public void UnknownKeys_StillReturnTheChineseText_InsteadOfEmptyOrCrashing()
    {
        // 尚未录入对照表的文案:照常显示中文,不抛异常,也不会出现空字符串
        Assert.Equal("随便一句话", InLanguage("en", () => Strings.Tr("随便一句话")));
    }

    [Fact]
    public void FormatTemplates_AreTranslatedAndArgumentsAreInterleaved()
    {
        Assert.Equal("工位 S1 的请求、结果或心跳地址存在冲突", Strings.TrF("工位 {0} 的请求、结果或心跳地址存在冲突", "S1"));
        Assert.Equal("Station S1: the request, result or heartbeat address conflicts with another address",
            InLanguage("en", () => Strings.TrF("工位 {0} 的请求、结果或心跳地址存在冲突", "S1")));
        // 没有参数时原样返回模板
        Assert.Equal("工位 {0}", Strings.TrF("工位 {0}"));
    }

    [Fact]
    public void ArgumentsInAHole_AreFormattedTheSameWayInBothLanguages()
    {
        var time = new DateTime(2026, 12, 15, 9, 5, 7);
        Assert.Equal("Settings saved at 09:05:07", InLanguage("en", () => Strings.TrF("{0} 已保存 {1:HH:mm:ss}", "Settings", time)));
        Assert.Equal("1,234,567 matches", InLanguage("en", () => Strings.TrF("匹配 {0:N0} 条{1}{2}", 1234567, "", "")));
        Assert.Equal("MC 响应副头部异常: AB CD", Strings.TrF("MC 响应副头部异常: {0:X2} {1:X2}", 0xAB, 0xCD));
    }

    [Fact]
    public void EnglishMode_FormatsWithTheUsCulture_SoDateNamesComeOutInEnglish()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // 在中文系统上运行英文界面:如果仍按系统区域格式化,英文日期格式里的星期和月份会输出成中文
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
            var date = new DateTime(2026, 12, 16);
            const string englishFormat = "ddd, MMM d, yyyy";           // 英文界面下 yyyy年MM月dd日 对应的格式
            Assert.Equal("Wed, Dec 16, 2026", date.ToString(englishFormat, CultureInfo.GetCultureInfo("en-US")));
            Assert.Equal("周三, 12月 16, 2026", date.ToString(englishFormat, CultureInfo.CurrentCulture)); // 按系统区域会变成中文星期
            Assert.Equal("Wed, Dec 16, 2026", InLanguage("en", () => date.ToString(Strings.Tr("yyyy年MM月dd日"), Strings.FormatCulture)));
            Assert.Equal("2026年12月16日", date.ToString(Strings.Tr("yyyy年MM月dd日"), Strings.FormatCulture)); // 中文界面仍按系统区域
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void ModelNames_ShowATranslatedWildcard_ButKeepTheStoredValue()
    {
        Assert.Equal("其他", Strings.Tr(ScannerDrivers.AnyModel));
        Assert.Equal("Other", InLanguage("en", () => Strings.Tr(ScannerDrivers.AnyModel)));
        // 通配型号是写进配置文件的值,不随语言变化
        Assert.Contains(ScannerDrivers.AnyModel, ScannerDrivers.Models("Keyence", "Tcp"));
    }
}

/// <summary>
/// 对照表与源码的契约:界面代码里每一处 Tr / TrF 用的中文都必须有英文,英文的参数位必须和中文一致,
/// 界面层不允许再出现没包进 Tr / TrF 的中文字面量。新增界面文案时漏了翻译,这里会先红。
/// </summary>
public sealed class TranslationTableTests
{
    private static readonly Regex Chinese = new(@"[\u3000-\u303f\u4e00-\u9fff\uff00-\uffef]", RegexOptions.Compiled);
    private static readonly Regex Wrapped = new(@"\b(?:Tr|TrF)\($", RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"\{(\d+)([^}]*)\}", RegexOptions.Compiled);
    private static readonly Regex TranslationCall = new(@"\b(?:Tr|TrF)\(", RegexOptions.Compiled);

    // 这些位置的中文字面量是日志、审计或标识符,按设计不翻译
    private static readonly Regex[] KeptInChinese =
    [
        new(@"\bLogger\.\w+\(", RegexOptions.Compiled),
        new(@"\bAudit\($", RegexOptions.Compiled),                        // SettingsForm:审计摘要和文件日志
        new(@"\bAppendLog\(", RegexOptions.Compiled),                      // MainForm:写进界面日志面板的日志行
        new(@"\bconst\s+string\s+\w+\s*=\s*$", RegexOptions.Compiled),
        new(@"\bstring\s+\w+\s*=\s*$", RegexOptions.Compiled),            // 默认参数值,调用处再翻译
        new(@"\bcase\s+$", RegexOptions.Compiled),                        // switch 的分支标识
        new(@"PageTitlesZh\s*=\s*\[[^;]*$", RegexOptions.Compiled),     // 页名列表,取用时经 PageTitles 翻译
    ];

    // 不以字面量作参数的取文案调用。它们的键在源码里搜不到,所以要对照表单独收录(见 Strings.English 开头)
    private static readonly string[] DynamicLookups = ["Select(Tr)", "Tr(title)", "Tr(Value)"];

    internal static string AppDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "OpenIndu.Scan");
            if (File.Exists(Path.Combine(directory.FullName, "OpenIndu.Scan.sln")) && Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("找不到 openindu-scan 源码目录(OpenIndu.Scan.sln 所在处)");
    }

    internal static IEnumerable<(string File, string Source)> Sources()
    {
        var root = AppDirectory();
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(path => (Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path)));
    }

    private static int LineOf(string source, int index) => source.AsSpan(0, index).Count('\n') + 1;

    private static IEnumerable<(int Line, string Text)> Keys(string source) =>
        CSharpLiterals.In(source).Where(literal => literal.Wrapped(source) && literal.Kind == CSharpLiterals.LiteralKind.Regular)
            .Select(literal => (LineOf(source, literal.Start), CSharpLiterals.Decode(literal.Body(source))));

    [Fact]
    public void EveryTextUsedByTheInterface_HasEnglish_WithTheSamePlaceholders()
    {
        var keys = new List<(string File, int Line, string Key)>();
        foreach (var (file, source) in Sources())
        {
            if (file.EndsWith("Core/Strings.cs")) continue;
            keys.AddRange(Keys(source).Select(key => (file, key.Line, key.Text)));
        }

        var missing = keys.Where(item => !Strings.English.TryGetValue(item.Key, out var english) || english.Trim().Length == 0)
            .Select(item => $"{item.File}:{item.Line}  {item.Key}").ToArray();
        Assert.True(missing.Length == 0, "没有英文对照的界面文案:\n" + string.Join("\n", missing));

        var mismatched = keys.Where(item => Strings.English.TryGetValue(item.Key, out var english) &&
                !Placeholders(item.Key).SequenceEqual(Placeholders(english)))
            .Select(item => $"{item.File}:{item.Line}  {item.Key}").Distinct().ToArray();
        Assert.True(mismatched.Length == 0, "中英文的参数位({0} {1} 及格式)不一致:\n" + string.Join("\n", mismatched));

        var untranslated = Strings.English.Where(entry => Chinese.IsMatch(entry.Value))
            .Select(entry => $"{entry.Key} → {entry.Value}").ToArray();
        Assert.True(untranslated.Length == 0, "英文对照里还留有中文:\n" + string.Join("\n", untranslated));
        Assert.NotEmpty(keys);
    }

    [Fact]
    public void LanguageCatalogs_AreLoadedFromTheLanguageFolder()
    {
        var languageDirectory = Path.Combine(AppContext.BaseDirectory, "language");
        Assert.True(File.Exists(Path.Combine(languageDirectory, "en.json")));
        Assert.True(File.Exists(Path.Combine(languageDirectory, "zh-CN.json")));
        Assert.NotEmpty(Strings.English);
        Assert.Equal(Strings.English.Keys.OrderBy(key => key, StringComparer.Ordinal),
            Strings.Chinese.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.All(Strings.Chinese, entry => Assert.Equal(entry.Key, entry.Value));
    }

    [Fact]
    public void EveryEnglishEntry_IsStillUsed_ByALiteralOrAKnownDynamicLookup()
    {
        var used = new HashSet<string>(Sources().Where(item => !item.File.EndsWith("Core/Strings.cs"))
            .SelectMany(item => Keys(item.Source).Select(key => key.Text)), StringComparer.Ordinal);
        used.Add(ScannerDrivers.AnyModel); // ModelItem 按变量取文案

        var stale = Strings.English.Keys.Where(key => !used.Contains(key)).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "对照表里有多余的条目(源码已不再使用):\n" + string.Join("\n", stale));
    }

    [Fact]
    public void LookupCalls_PassALiteralOrAreKnownDynamicLookups()
    {
        var unexpected = new List<string>();
        foreach (var (file, source) in Sources())
        {
            if (file.EndsWith("Core/Strings.cs")) continue;
            foreach (Match call in Regex.Matches(source, @"\b(Tr|TrF)\("))
            {
                if (source.AsSpan(call.Index + call.Length).TrimStart().StartsWith("\"")) continue;
                var callText = source[call.Index..];
                if (DynamicLookups.Any(known => callText.StartsWith(known, StringComparison.Ordinal))) continue;
                unexpected.Add($"{file}:{LineOf(source, call.Index)}  {CSharpLiterals.LineAt(source, call.Index).Trim()}");
            }
        }
        Assert.True(unexpected.Count == 0, "取文案时传入的不是中文字面量,对照表测试查不到它。改成字面量," +
            "或把这种写法加进 DynamicLookups 并确认对照表里有对应的键:\n" + string.Join("\n", unexpected));
    }

    [Fact]
    public void InterfaceSources_DoNotContainChineseTextOutsideTranslationCalls()
    {
        var offenders = new List<string>();
        foreach (var (file, source) in Sources())
        {
            // SimpleFormChrome 里的"最小化/关闭"等是按钮标识,按钮本身画的是图形;Core 和驱动层只翻译会显示给用户的异常与校验文案
            if (!file.StartsWith("UI/") && file != "Program.cs" || file.EndsWith("SimpleFormChrome.cs")) continue;
            foreach (var literal in CSharpLiterals.In(source))
            {
                var body = literal.Body(source);
                if (literal.Wrapped(source) || body == "微软雅黑") continue;
                // 内插字符串花括号里已经写了 Tr("…") 的部分是翻译过的;只看其余部分有没有中文
                var hasChinese = literal.Kind is CSharpLiterals.LiteralKind.Interpolated or CSharpLiterals.LiteralKind.VerbatimInterpolated
                    ? Chinese.IsMatch(OutsideTranslationCalls(body))
                    : Chinese.IsMatch(body);
                if (!hasChinese) continue;
                var statement = source[(source.LastIndexOfAny(new[] { ';', '{', '}' }, literal.Start - 1) + 1)..literal.Start];
                if (KeptInChinese.Any(allowed => allowed.IsMatch(statement))) continue;
                offenders.Add($"{file}:{LineOf(source, literal.Start)}  {body.Replace("\n", "\\n")}");
            }
            // 静态字段在类型第一次被用到时求值。那里取的文案会停在当时的语言,所以界面类的静态字段不能直接调用 Tr / TrF
            foreach (Match call in Regex.Matches(source, @"\b(?:Tr|TrF)\("))
            {
                var statement = source[(source.LastIndexOfAny(new[] { ';', '{', '}' }, call.Index - 1) + 1)..call.Index];
                if (statement.Contains("static") && statement.Contains('=') && !statement.Contains("=>"))
                    offenders.Add($"{file}:{LineOf(source, call.Index)}  静态字段初始化时取文案,应改成属性: {CSharpLiterals.LineAt(source, call.Index).Trim()}");
            }
        }
        Assert.True(offenders.Count == 0, "界面代码里有没包进 Tr / TrF 的中文,英文界面下会露出中文:\n" +
            string.Join("\n", offenders));
    }

    /// <summary>去掉内插表达式里已有的 Tr("…") / TrF("…", …) 调用,留下其余文本。</summary>
    private static string OutsideTranslationCalls(string text)
    {
        var rest = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var match = TranslationCall.Match(text[i..]);
            if (!match.Success)
            {
                rest.Append(text.AsSpan(i));
                break;
            }
            var start = i + match.Index;
            rest.Append(text.AsSpan(i, start - i));
            var depth = 0;
            var j = start;
            var inString = false;
            for (; j < text.Length; j++)
            {
                var c = text[j];
                if (c == '"' && (j == 0 || text[j - 1] != '\\')) inString = !inString;
                else if (!inString)
                {
                    if (c == '(') depth++;
                    else if (c == ')' && --depth == 0) break;
                }
            }
            i = j + 1;
        }
        return rest.ToString();
    }

    [Fact]
    public void DashboardPage_HasMatchingTextInBothLanguages_AndFollowsTheLanguageItIsGiven()
    {
        // 检出的行尾随平台和 git 配置变化(CI 上是 CRLF),先归一化再按 \n 切分
        var html = File.ReadAllText(Path.Combine(AppDirectory(), "resources", "dashboard", "index.html"))
            .Replace("\r\n", "\n");
        var script = html[html.IndexOf("<script>", html.IndexOf("</section>", StringComparison.Ordinal))..];
        var start = script.IndexOf("const TEXT = {", StringComparison.Ordinal);
        var end = script.IndexOf("const STATIC", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "看板页面的文案表(TEXT)找不到了");
        var table = script[start..end];
        var chinese = KeysOf(table, "'zh-CN': {", "},\n      en: {");
        var english = KeysOf(table, "en: {", "}\n    }");

        Assert.NotEmpty(chinese);
        Assert.Equal(chinese.Keys.ToArray(), english.Keys.ToArray()); // 两种语言的文案项一一对应(值各自不同)
        Assert.Contains("data.language", html);               // 页面按数据里带的语言显示
        Assert.Contains("openinduLanguage", html);            // 首份数据到达之前也能按语言显示静态文案
        Assert.False(Chinese.IsMatch(string.Join("\n", english.Values)), "英文文案里还有中文");
        Assert.True(Chinese.IsMatch(string.Join("\n", chinese.Values)), "中文文案里应该有中文");

        static Dictionary<string, string> KeysOf(string text, string from, string to)
        {
            var a = text.IndexOf(from, StringComparison.Ordinal);
            var z = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
            Assert.True(a >= 0 && z > a, $"看板文案表里找不到 {from}");
            return Regex.Matches(text[(a + from.Length)..z], @"(\w+):\s*([^\n]+),?\n")
                .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value.Trim().TrimEnd(','), StringComparer.Ordinal);
        }
    }

    private static string[] Placeholders(string text) =>
        Placeholder.Matches(text).Select(match => "{" + match.Groups[1].Value + match.Groups[2].Value + "}").ToArray();
}
