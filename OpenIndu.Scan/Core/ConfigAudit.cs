using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenIndu.Scan.Core;

/// <summary>参数设置的四个页面。配置校验出错时用它指出问题在哪一页。</summary>
public enum ConfigSection { Scanners, Plc, Rules, Runtime }

/// <summary>一处配置问题:出在哪一页、怎么改。</summary>
public sealed record ConfigError(ConfigSection Section, string Message);

/// <summary>一条参数改动:哪个配置项、从什么值改成什么值。值统一用 JSON 形式表示,字符串带引号。</summary>
public sealed record ConfigChange(string Path, string OldValue, string NewValue);

/// <summary>一次参数保存尝试的审计记录。</summary>
public sealed record ConfigAuditEntry
{
    /// <summary>审计结果码。它是要被检索和比对的数据,各语言下都写这同一个中文值,不随界面语言翻译。</summary>
    public const string ResultSaved = "已保存";
    public const string ResultRejected = "已拒绝";
    public const string ResultCancelled = "已取消";
    public const string ResultFailed = "失败";
    /// <summary>数据库目录改了但用户没确认时的原因,同样是固定的中文数据。</summary>
    public const string ReasonDataDirectoryChangeUnconfirmed = "未确认数据库目录变更";

    public required string BatchId { get; init; }
    public required DateTime Time { get; init; }
    public required string Operator { get; init; }
    public required string Role { get; init; }
    /// <summary>ResultSaved / ResultRejected / ResultCancelled / ResultFailed。</summary>
    public required string Result { get; init; }
    public string Reason { get; init; } = "";
    public IReadOnlyList<ConfigChange> Changes { get; init; } = [];
}

/// <summary>
/// 参数改动的比对与脱敏。比较保存前后的配置,逐项给出"配置路径、旧值、新值";
/// 密码、密钥这类值只记录"有没有改",不记录内容。
/// </summary>
public static class ConfigAudit
{
    private static readonly Regex SensitiveName = new("secret|password|pwd|token|apikey|api_key|credential",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static List<ConfigChange> Diff(AppConfig before, AppConfig after)
    {
        var changes = new List<ConfigChange>();
        // 顶层配置不含扫码器列表,扫码器在下面按设备 ID 单独配对
        Compare(Flatten(before, "Scanners"), Flatten(after, "Scanners"), "", changes);
        // 扫码器按设备 ID 配对:改名不算"删一个再加一个"
        var remaining = after.Scanners.ToDictionary(scanner => scanner.DeviceId, StringComparer.Ordinal);
        foreach (var old in before.Scanners)
        {
            if (remaining.Remove(old.DeviceId, out var current))
                Compare(Flatten(old), Flatten(current), $"Scanners[{current.Name}]", changes);
            else
                foreach (var (path, value) in Flatten(old))
                    changes.Add(new ConfigChange($"Scanners[{old.Name}].{path}", Redact(path, value), "null"));
        }
        foreach (var added in remaining.Values)
            foreach (var (path, value) in Flatten(added))
                changes.Add(new ConfigChange($"Scanners[{added.Name}].{path}", "null", Redact(path, value)));
        changes.Sort((x, y) => string.CompareOrdinal(x.Path, y.Path));
        return changes;
    }

    /// <summary>把一个值转成审计用的文本;名称含密码、密钥的项和网址里的凭据会被遮盖。</summary>
    public static string Redact(string path, object? value)
    {
        if (value == null) return "null";
        if (value is bool flag) return flag ? "true" : "false";
        if (value is not string text) return Convert.ToString(value, CultureInfo.InvariantCulture)!;
        var name = path[(path.LastIndexOf('.') + 1)..];
        if (SensitiveName.IsMatch(name))
            return JsonSerializer.Serialize(text.Length == 0 ? "" : "******", Json);
        return JsonSerializer.Serialize(text.Contains("://") ? RedactUrl(text) : text, Json);
    }

    private static string RedactUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        var builder = new UriBuilder(uri);
        if (uri.UserInfo.Length > 0)
        {
            builder.UserName = "***";
            builder.Password = "";
        }
        builder.Query = string.Join("&", uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=')[0] is { } key && SensitiveName.IsMatch(key) ? key + "=***" : part));
        return builder.Uri.AbsoluteUri;
    }

    private static SortedDictionary<string, object?> Flatten(object root, string skip = "")
    {
        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        Walk(root, "", values, skip);
        return values;
    }

    private static void Walk(object? value, string path, SortedDictionary<string, object?> sink, string skip)
    {
        if (value == null || value is string || value.GetType().IsPrimitive || value.GetType().IsEnum || value is decimal)
        {
            sink[path] = value;
            return;
        }
        if (value is System.Collections.IEnumerable list)
        {
            var index = 0;
            foreach (var item in list) Walk(item, $"{path}[{index++}]", sink, skip);
            return;
        }
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetGetMethod() == null ||
                Attribute.IsDefined(property, typeof(JsonIgnoreAttribute)) ||
                (path.Length == 0 && property.Name == skip)) continue;
            Walk(property.GetValue(value), path.Length == 0 ? property.Name : $"{path}.{property.Name}", sink, skip);
        }
    }

    private static void Compare(SortedDictionary<string, object?> before, SortedDictionary<string, object?> after,
        string prefix, List<ConfigChange> changes)
    {
        foreach (var path in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            var oldValue = before.GetValueOrDefault(path);
            var newValue = after.GetValueOrDefault(path);
            if (Equals(oldValue, newValue)) continue;
            changes.Add(new ConfigChange(prefix.Length == 0 ? path : $"{prefix}.{path}",
                Redact(path, oldValue), Redact(path, newValue)));
        }
    }
}
