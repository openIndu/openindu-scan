using System.Text;
using System.Text.RegularExpressions;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 够用的 C# 字符串字面量扫描:跳过注释,区分普通、逐字和内插字符串(内插字符串的花括号里可以再嵌套字符串)。
/// 对照表测试用它找出源码里的中文字面量,以及传给 Tr / TrF 的参数。
/// </summary>
internal static class CSharpLiterals
{
    internal enum LiteralKind { Regular, Verbatim, Interpolated, VerbatimInterpolated, Raw }

    /// <param name="Start">字面量(含 $ @ 前缀)在源码里的起始位置。</param>
    /// <param name="Quote">开始引号的位置;原始字符串字面量指第三个引号。</param>
    internal readonly record struct Literal(int Start, LiteralKind Kind, int Quote, int End)
    {
        /// <summary>引号之间的原文,没有反转义;内插字符串包含花括号里的表达式。</summary>
        public string Body(string source) => source[(Quote + 1)..(End - 1)];

        /// <summary>这个字面量是不是直接作为 Tr( 或 TrF( 的第一个参数。</summary>
        public bool Wrapped(string source) =>
            Regex.IsMatch(source[Math.Max(0, Start - 8)..Start], @"\b(?:Tr|TrF)\($", RegexOptions.Compiled);
    }

    internal static IEnumerable<Literal> In(string source)
    {
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '/' && source.AsSpan(i).StartsWith("//"))
            {
                i = Next(source, '\n', i);
                continue;
            }
            if (c == '/' && source.AsSpan(i).StartsWith("/*"))
            {
                var close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? source.Length : close + 2;
                continue;
            }
            if (c == '\'')
            {
                i = CharEnd(source, i);
                continue;
            }
            if (c is '"' or '@' or '$' && Kind(source, i) is { } kind)
            {
                var start = i;
                i = StringEnd(source, i, kind);
                yield return new Literal(start, kind, Quote(source, start, kind), i);
                continue;
            }
            i++;
        }
    }

    /// <summary>普通字符串字面量引号里的原文 → 运行时的文本(反转义,{{ }} 还原成单个花括号)。</summary>
    internal static string Decode(string body)
    {
        var text = new StringBuilder(body.Length);
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] != '\\')
            {
                text.Append(body[i]);
                continue;
            }
            var code = body[i + 1];
            switch (code)
            {
                case 'n': text.Append('\n'); break;
                case 't': text.Append('\t'); break;
                case 'r': text.Append('\r'); break;
                case '0': text.Append('\0'); break;
                case 'u': text.Append((char)Convert.ToInt32(body.Substring(i + 2, 4), 16)); i += 4; break;
                case 'x': text.Append((char)Convert.ToInt32(body.Substring(i + 2, 2), 16)); i += 2; break;
                default: text.Append(code); break;   // \" \' \\ \a \b \f \v
            }
            i++;
        }
        return text.ToString().Replace("{{", "{").Replace("}}", "}");
    }

    internal static string LineAt(string source, int index)
    {
        var start = source.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        return source[start..Next(source, '\n', index)].TrimEnd();
    }

    private static int Next(string source, char value, int from)
    {
        var index = source.IndexOf(value, from);
        return index < 0 ? source.Length : index + 1;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int CharEnd(string source, int i)
    {
        var j = i + 1;
        if (j < source.Length && source[j] == '\\') j += 2;
        else if (j < source.Length) j++;
        return j < source.Length && source[j] == '\'' ? j + 1 : j;
    }

    /// <summary>位置 i 如果是字符串字面量的开头,返回它的种类。</summary>
    private static LiteralKind? Kind(string source, int i)
    {
        if (i > 0 && IsIdentifierChar(source[i - 1])) return null;
        var j = i;
        var interpolated = false;
        var verbatim = false;
        while (j < source.Length && source[j] is '$' or '@' && source[j] != '"')
        {
            if (source[j] == '$')
            {
                if (interpolated) return null;
                interpolated = true;
            }
            else
            {
                if (verbatim) return null;
                verbatim = true;
            }
            j++;
        }
        if (j >= source.Length || source[j] != '"') return null;
        if (source.AsSpan(j).StartsWith("\"\"\"")) return LiteralKind.Raw;
        if (verbatim) return interpolated ? LiteralKind.VerbatimInterpolated : LiteralKind.Verbatim;
        return interpolated ? LiteralKind.Interpolated : LiteralKind.Regular;
    }

    private static int Quote(string source, int start, LiteralKind kind)
    {
        var index = source.IndexOf('"', start);
        return kind == LiteralKind.Raw ? index + 2 : index;
    }

    /// <summary>从字面量开头(含前缀)跳到整个字面量之后。</summary>
    private static int StringEnd(string source, int start, LiteralKind kind)
    {
        var quote = Quote(source, start, kind);
        switch (kind)
        {
            case LiteralKind.Raw:
            {
                var close = source.IndexOf("\"\"\"", quote + 1, StringComparison.Ordinal);
                return close < 0 ? source.Length : close + 3;
            }
            case LiteralKind.Regular:
            case LiteralKind.Verbatim:
                return RegularEnd(source, quote, kind == LiteralKind.Verbatim);
            default:
            {
                var j = quote + 1;
                while (j < source.Length)
                {
                    var c = source[j];
                    if (c == '\\' && kind == LiteralKind.Interpolated)
                    {
                        j += 2;
                        continue;
                    }
                    if (kind == LiteralKind.VerbatimInterpolated && source.AsSpan(j).StartsWith("\"\""))
                    {
                        j += 2;
                        continue;
                    }
                    if (source.AsSpan(j).StartsWith("{{") || source.AsSpan(j).StartsWith("}}"))
                    {
                        j += 2;
                        continue;
                    }
                    if (c == '{')
                    {
                        j = HoleEnd(source, j);
                        continue;
                    }
                    if (c == '"') return j + 1;
                    j++;
                }
                return j;
            }
        }
    }

    private static int RegularEnd(string source, int quote, bool verbatim)
    {
        for (var j = quote + 1; j < source.Length; j++)
        {
            if (!verbatim && source[j] == '\\')
            {
                j++;
                continue;
            }
            if (verbatim && source.AsSpan(j).StartsWith("\"\""))
            {
                j++;
                continue;
            }
            if (source[j] == '"') return j + 1;
        }
        return source.Length;
    }

    /// <summary>从内插花括号 { 跳到与它配对的 } 之后。</summary>
    private static int HoleEnd(string source, int open)
    {
        var depth = 0;
        var j = open + 1;
        while (j < source.Length)
        {
            var c = source[j];
            if (c == '"')
            {
                j = Kind(source, j) is { } kind ? StringEnd(source, j, kind) : j + 1;
                continue;
            }
            if (c == '\'')
            {
                j = CharEnd(source, j);
                continue;
            }
            if (source.AsSpan(j).StartsWith("//"))
            {
                j = Next(source, '\n', j);
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}')
            {
                if (depth == 0) return j + 1;
                depth--;
            }
            j++;
        }
        return j;
    }
}
