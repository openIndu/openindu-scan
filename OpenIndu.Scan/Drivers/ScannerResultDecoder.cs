using System.Text;
using OpenIndu.Scan.Core;

namespace OpenIndu.Scan.Drivers;

internal static class ScannerResultDecoder
{
    internal static ScanResultEventArgs? Decode(ScannerChannelConfig config, Encoding encoding, string raw)
    {
        var frame = raw;
        if (config.Brand.Equals("Cognex", StringComparison.OrdinalIgnoreCase) && raw.StartsWith("||", StringComparison.Ordinal))
        {
            var match = System.Text.RegularExpressions.Regex.Match(raw, @"^\|\|(?:0(?::\d+)?)?\[(\d+)\](.*)$");
            if (!match.Success)
            {
                Logger.Warn($"扫码枪[{config.Name}] 无法解析 DMCC 响应,已忽略");
                return null;
            }
            if (match.Groups[1].Value != "1")
            {
                if (match.Groups[1].Value != "0")
                    Logger.Error($"扫码枪[{config.Name}] DMCC 错误状态 {match.Groups[1].Value}");
                return null;
            }
            try { raw = encoding.GetString(Convert.FromBase64String(match.Groups[2].Value)); }
            catch (FormatException)
            {
                Logger.Error($"扫码枪[{config.Name}] DMCC 结果 Base64 无效");
                return null;
            }
        }
        var code = raw.Trim('\r', '\n', '\0', ' ');
        if (config.ResultPrefix.Length > 0 && code.StartsWith(config.ResultPrefix, StringComparison.Ordinal))
            code = code[config.ResultPrefix.Length..].Trim('\r', '\n', '\0', ' ');
        if (code.Length == 0) return null; // 只含前缀的帧(如状态帧)忽略
        if (config.NoReadString.Length > 0 && string.Equals(code, config.NoReadString, StringComparison.Ordinal))
        {
            Logger.Warn($"扫码枪[{config.Name}] 未读到条码");
            return new ScanResultEventArgs { Channel = config.Name, Barcode = "", RawFrame = frame };
        }
        return new ScanResultEventArgs { Channel = config.Name, Barcode = code, RawFrame = frame };
    }

}
