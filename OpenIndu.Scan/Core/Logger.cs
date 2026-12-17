using System.Text;

namespace OpenIndu.Scan.Core;

public enum LogLevel { Info, Ok, Warn, Error }

/// <summary>
/// 简单日志:按天写文件(logs/yyyyMMdd.log)+ 事件通知 UI。
/// 所有错误必须落到日志,不得静默吞掉。
/// </summary>
public static class Logger
{
    private static readonly object Gate = new();
    private static string _dir = Path.Combine(AppContext.BaseDirectory, "logs");

    public static event Action<LogLevel, string, DateTime>? Logged;

    public static void SetLogDir(string dir)
    {
        _dir = dir;
        try { Directory.CreateDirectory(dir); } catch { /* 保持默认目录 */ }
    }

    public static void Info(string msg) => Write(LogLevel.Info, msg);
    public static void Ok(string msg) => Write(LogLevel.Ok, msg);
    public static void Warn(string msg) => Write(LogLevel.Warn, msg);
    public static void Error(string msg) => Write(LogLevel.Error, msg);

    public static void Error(string msg, Exception ex) =>
        Write(LogLevel.Error, $"{msg}: {ex.GetType().Name} {ex.Message}");

    /// <summary>引擎等模块带级别直接写日志(同时落盘并通知 UI)。</summary>
    public static void WritePublic(LogLevel level, string msg) => Write(level, msg);

    private static void Write(LogLevel level, string msg)
    {
        var now = DateTime.Now;
        Logged?.Invoke(level, msg, now);
        try
        {
            Directory.CreateDirectory(_dir);
            var file = Path.Combine(_dir, $"{now:yyyyMMdd}.log");
            var line = $"{now:HH:mm:ss.fff} [{level.ToString().ToUpperInvariant()}] {msg}{Environment.NewLine}";
            lock (Gate) File.AppendAllText(file, line, Encoding.UTF8);
        }
        catch
        {
            // 日志写盘失败不抛出,避免影响主流程;UI 侧仍收到事件。
        }
    }
}
