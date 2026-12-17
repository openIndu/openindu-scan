using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

internal static class PlcLinks
{
    internal static IPlcLink Create(AppConfig config)
    {
        var plc = config.Plc;
        if (config.IsSim)
            return new SimWordPlcLink(config);
        return plc.Protocol switch
        {
            "Mc3E" => new McPlcLink(plc.Ip, plc.Port),
            "ModbusTcp" => new ModbusTcpLink(plc.Ip, plc.Port, plc.UnitId),
            "S7" => new S7PlcLink(plc),
            "FinsUdp" => new FinsUdpLink(plc),
            _ when Plc4xLink.IsPlc4x(plc.Protocol) => new Plc4xLink(plc),
            _ => throw new ArgumentException(Tr("未知 PLC 协议")),
        };
    }

    /// <summary>整体校验:启动自动扫码前调用,要求配置能完整运行。</summary>
    internal static void Validate(AppConfig config)
    {
        if (FindError(config, null) is { } error) throw new ArgumentException(error.Message);
    }

    /// <summary>
    /// 找出第一处配置问题。section 为 null 时做整体校验;指定某一页时只看这一页自己的内容,
    /// 跨页的联动问题(例如新加的扫码器还没绑定工位)不算,留给整体校验兜底。
    /// </summary>
    internal static ConfigError? FindError(AppConfig config, ConfigSection? section)
    {
        if (section == ConfigSection.Scanners) return ScannerError(config);
        if (section == ConfigSection.Plc) return PlcError(config);
        if (section == ConfigSection.Rules) return RuleError(config, strict: false);
        if (section == ConfigSection.Runtime) return RuntimeError(config);
        return ScannerError(config) ?? PlcError(config) ?? RuntimeError(config) ?? RuleError(config, strict: true);
    }

    private static ConfigError? ScannerError(AppConfig config)
    {
        foreach (var scanner in config.Scanners.Where(s => s.Enabled))
        {
            try { ScannerDrivers.Validate(scanner); }
            catch (ArgumentException ex) { return new ConfigError(ConfigSection.Scanners, ex.Message); }
        }
        return null;
    }

    private static ConfigError? RuntimeError(AppConfig config) =>
        config.ScanMode is "PlcTrigger" or "Listener" ? null : new(ConfigSection.Runtime, Tr("未知扫码运行模式"));

    private static ConfigError? PlcError(AppConfig config)
    {
        var plc = config.Plc;
        ConfigError Fail(string message) => new(ConfigSection.Plc, message);
        if (plc.Protocol is not ("Mc3E" or "ModbusTcp" or "S7" or "FinsUdp") && !Plc4xLink.IsPlc4x(plc.Protocol))
            return Fail(Tr("请选择支持的 PLC 协议"));
        // 未启用 PLC 通信时,地址和端口不参与运行,不因它们拦住保存
        if (plc.Enabled && (plc.Port is < 1 or > 65535 || (!config.IsSim && string.IsNullOrWhiteSpace(plc.Ip))))
            return Fail(Tr("PLC 地址或端口无效"));
        if (!plc.Enabled) return null;
        try
        {
            if (plc.Protocol is "S7" or "Plc4xS7") S7PlcLink.ParseCpu(plc.S7Cpu);
            if (plc.HeartbeatEnabled && !string.IsNullOrWhiteSpace(plc.HeartbeatDevice))
                Address(plc, plc.HeartbeatDevice, true);
        }
        catch (ArgumentException ex) { return Fail(ex.Message); }
        if (plc.Protocol == "FinsUdp" &&
            (plc.FinsSourceNode is 0 or 255 || plc.FinsDestinationNode is 0 or 255 || plc.FinsSourceNode == plc.FinsDestinationNode))
            return Fail(Tr("FINS 源节点与目标节点应为不同的 1–254"));
        return null;
    }

    private static ConfigError? RuleError(AppConfig config, bool strict)
    {
        var plc = config.Plc;
        if (!plc.Enabled) return null;
        ConfigError Fail(string message) => new(ConfigSection.Rules, message);
        (string Canonical, string? Error) Parse(string input)
        {
            try { return (Address(plc, input, true), null); }
            catch (ArgumentException ex) { return ("", ex.Message); }
        }
        var (heartbeat, heartbeatError) = plc.HeartbeatEnabled && !string.IsNullOrWhiteSpace(plc.HeartbeatDevice)
            ? Parse(plc.HeartbeatDevice) : ("", null);
        if (heartbeatError != null) return Fail(heartbeatError);
        if (strict && plc.WordRules.Count == 0) return Fail(Tr("请至少添加一条字寄存器工位规则"));

        var enabled = config.Scanners.Where(s => s.Enabled).ToDictionary(s => s.DeviceId, StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        if (heartbeat.Length > 0) addresses.Add(heartbeat);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in plc.WordRules)
        {
            if (string.IsNullOrWhiteSpace(rule.Name) || !names.Add(rule.Name.Trim()))
                return Fail(Tr("工位名称不能为空或重复"));
            var (request, requestError) = Parse(rule.RequestAddress);
            var (result, resultError) = Parse(rule.ResultAddress);
            if (requestError != null) return Fail(requestError);
            if (resultError != null) return Fail(resultError);
            if (!addresses.Add(request) || !addresses.Add(result))
                return Fail(TrF("工位 {0} 的请求、结果或心跳地址存在冲突", rule.Name));
            if (rule.RequestValue == rule.IdleValue || rule.SuccessValue == rule.FailureValue ||
                rule.SuccessValue == rule.IdleValue || rule.FailureValue == rule.IdleValue)
                return Fail(TrF("工位 {0} 的请求、空闲或结果值存在冲突", rule.Name));
            // 整体校验时扫码器必须存在;只保存工位页时允许先引用一个还没保存的扫码器。
            // PLC 触发轮询逐工位串行处理,可复用扫码器;监听事件不包含工位 ID,同一扫码器只能归属一个工位。
            if (rule.ScannerIds.Count == 0 || rule.ScannerIds.Distinct(StringComparer.Ordinal).Count() != rule.ScannerIds.Count ||
                (strict && rule.ScannerIds.Any(id => !enabled.ContainsKey(id))))
                return Fail(TrF("工位 {0} 必须绑定至少一台启用的扫码器", rule.Name));
            if (config.IsListener && rule.ScannerIds.Any(assigned.Contains))
                return Fail(TrF("监听模式下，扫码器只能绑定到一个工位：{0}", rule.Name));
            foreach (var scannerId in rule.ScannerIds) assigned.Add(scannerId);
            if (!config.IsSim && !config.IsListener && rule.ScannerIds.Any(id =>
                enabled.TryGetValue(id, out var scanner) &&
                (!scanner.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(scanner.TriggerCommand))))
                return Fail(TrF("工位 {0} 的扫码器必须配置软件触发命令", rule.Name));
        }
        if (config.IsListener)
        {
            foreach (var rule in plc.WordRules.Where(rule => !string.IsNullOrWhiteSpace(rule.BarcodeAddress)))
            {
                if (rule.BarcodeWords is < 1 or > 120) return Fail(Tr("条码寄存器长度必须为 1–120 个字"));
                var (canonical, barcodeError) = Parse(rule.BarcodeAddress);
                if (barcodeError != null) return Fail(barcodeError);
                var delimiter = canonical.IndexOf(':');
                var offset = delimiter < 0 ? int.Parse(canonical[1..]) : int.Parse(canonical[(delimiter + 1)..]);
                var prefix = delimiter < 0 ? canonical[..1] : canonical[..(delimiter + 1)];
                var stride = plc.Protocol is "S7" or "Plc4xS7" ? 2 : 1;
                var limit = plc.Protocol switch { "S7" or "Plc4xS7" => 2097152, "Mc3E" or "Plc4xSlmp" => 0x1000000, _ => 65536 };
                if (offset + rule.BarcodeWords * stride > limit) return Fail(TrF("工位 {0} 的条码地址范围溢出", rule.Name));
                for (var i = 0; i < rule.BarcodeWords; i++)
                    if (!addresses.Add(prefix + (offset + i * stride))) return Fail(TrF("工位 {0} 的条码范围与其他点位重叠", rule.Name));
            }
        }
        if (strict && config.IsListener && enabled.Keys.Any(id => !assigned.Contains(id)))
            return Fail(Tr("监听模式中，启用的扫码器都要绑定一个 PLC 推送工位：") +
                string.Join(Tr("、"), enabled.Where(pair => !assigned.Contains(pair.Key)).Select(pair => pair.Value.Name)));
        return null;
    }

    /// <summary>
    /// 把用户填写的点位地址规范化,用于判断各点位有没有重叠;格式或类型不对时抛 ArgumentException。
    /// PLC4X 的三种协议沿用各自原生驱动的写法,所以规范化结果与原生驱动相同,另外用 PLC4X 的标签规则再校验一次。
    /// </summary>
    private static string Address(PlcConfig plc, string input, bool word)
    {
        var plc4x = Plc4xLink.IsPlc4x(plc.Protocol);
        if (plc4x) Plc4xLink.Tag(plc.Protocol, input);
        if (plc.Protocol is "ModbusTcp" or "Plc4xModbusTcp")
        {
            var offset = ModbusTcpLink.Address(input, word ? 'H' : 'C');
            return $"{(word ? 'H' : 'C')}{offset}";
        }
        if (plc.Protocol is "S7" or "Plc4xS7")
        {
            var (block, start) = S7PlcLink.Address(input);
            return $"DB{block}:{start}";
        }
        if (plc.Protocol == "FinsUdp") return $"F{FinsUdpLink.Address(input)}";
        var (code, offset2) = McPlcLink.ParseDevice(input);
        var wordDevice = code is 0xA8 or 0xA9 or 0xB4 or 0xAF or 0xB0;
        if (word != wordDevice || offset2 is < 0 or > 0xFFFFFF)
            throw new ArgumentException(TrF("PLC 地址 {0} 的类型或范围不匹配", input));
        return $"{code}:{offset2}";
    }
}

internal sealed class SimWordPlcLink(AppConfig config) : IPlcLink
{
    private readonly Dictionary<string, ushort> _words = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _next;
    private int _station;
    public string Name => Tr("PLC 字寄存器（模拟）");
    public bool IsConnected { get; private set; }

    public void Connect()
    {
        IsConnected = true;
        _next = DateTime.UtcNow.AddMilliseconds(Math.Max(500, config.SimTriggerIntervalMs));
        foreach (var rule in config.Plc.WordRules)
        {
            _words.TryAdd(rule.RequestAddress, rule.IdleValue);
            _words.TryAdd(rule.ResultAddress, rule.IdleValue);
        }
    }

    public ushort ReadWord(string device)
    {
        var rules = config.Plc.WordRules;
        if (!config.IsListener && config.SimAutoTrigger && rules.Count > 0 && DateTime.UtcNow >= _next)
        {
            var rule = rules[_station % rules.Count];
            if (_words[rule.RequestAddress] == rule.IdleValue && _words[rule.ResultAddress] == rule.IdleValue)
            {
                _words[rule.RequestAddress] = rule.RequestValue;
                _station = (_station + 1) % rules.Count;
            }
            _next = DateTime.UtcNow.AddMilliseconds(Math.Max(500, config.SimTriggerIntervalMs));
        }
        return _words.GetValueOrDefault(device);
    }

    public void WriteWord(string device, ushort value)
    {
        _words[device] = value;
        var rule = config.Plc.WordRules.FirstOrDefault(r => r.ResultAddress.Equals(device, StringComparison.OrdinalIgnoreCase));
        if (rule != null && value != rule.IdleValue)
        {
            if (config.IsListener) _words[rule.ResultAddress] = rule.IdleValue;
            else _words[rule.RequestAddress] = rule.IdleValue;
        }
    }

    public void WriteWords(string device, ushort[] values)
    {
        if (values.Length > 0) _words[device] = values[0];
    }

    public bool[] ReadBits(string device, int count) => throw new NotSupportedException();
    public void WriteBits(string device, bool[] values) => throw new NotSupportedException();
    public void Close() => IsConnected = false;
    public void Dispose() => Close();
}
