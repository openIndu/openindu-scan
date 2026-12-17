using System.Text.Json;
using System.Text.Json.Serialization;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Core;

/// <summary>PLC 通信配置。触发与结果都走「字寄存器工位规则」(见 PlcWordRule);位触发模式已移除。</summary>
public sealed class PlcConfig
{
    public bool Enabled { get; set; } = true;
    public string Protocol { get; set; } = "Mc3E";
    public byte UnitId { get; set; } = 1;
    public string S7Cpu { get; set; } = "S71200";
    public short S7Rack { get; set; }
    public short S7Slot { get; set; }
    public byte FinsSourceNode { get; set; } = 1;
    public byte FinsDestinationNode { get; set; } = 2;
    public List<PlcWordRule> WordRules { get; set; } = [];
    public string Ip { get; set; } = "192.0.2.39";
    public int Port { get; set; } = 2000;
    public int PollIntervalMs { get; set; } = 100;
    public bool HeartbeatEnabled { get; set; } = true;
    /// <summary>心跳地址默认放在 D900,避开默认工位使用的 D100/D101。</summary>
    public string HeartbeatDevice { get; set; } = AppConfig.DefaultHeartbeatDevice;
    public int HeartbeatIntervalMs { get; set; } = 1000;
}

public sealed class PlcWordRule
{
    /// <summary>工位名称是写进配置文件的数据,这里的默认值按创建时的界面语言生成。</summary>
    public string Name { get; set; } = Tr("上料");
    public string RequestAddress { get; set; } = "D100";
    public string ResultAddress { get; set; } = "D101";
    public ushort IdleValue { get; set; }
    public ushort RequestValue { get; set; } = 111;
    public ushort SuccessValue { get; set; } = 222;
    public ushort FailureValue { get; set; } = 333;
    public List<string> ScannerIds { get; set; } = [];
    public bool RequireAll { get; set; }
    public string BarcodeAddress { get; set; } = "";
    public int BarcodeWords { get; set; } = 16;
    /// <summary>Allow, Alert, or Reject repeated product IDs within the configured scope and lookback.</summary>
    public string DuplicatePolicy { get; set; } = "Alert";
    public string DuplicateScope { get; set; } = "Station";
    public int DuplicateLookbackDays { get; set; } = 1;
}

/// <summary>单个扫码枪通道配置。协议细节全部可配,现场按说明书调整即可。</summary>
public sealed class ScannerChannelConfig
{
    /// <summary>稳定设备标识，显示名称修改后历史记录归属保持不变。</summary>
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = Tr("扫码枪1");
    /// <summary>Keyence / Cognex / Generic。</summary>
    public string Brand { get; set; } = "Keyence";
    /// <summary>Optional external native SDK adapter id; empty for TCP and serial transports.</summary>
    public string SdkPluginId { get; set; } = "";
    /// <summary>SR-1000 / SR-X100 / DM262 / DM280 / 其他(仅作预设标识)。</summary>
    public string Model { get; set; } = "SR-1000";
    public bool Enabled { get; set; } = true;
    /// <summary>TcpClient = 软件主动连扫码枪;TcpServer = 软件监听,扫码枪连入。</summary>
    public string Role { get; set; } = "TcpClient";
    public string Transport { get; set; } = "Tcp";
    public string SerialPortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "None";
    public string StopBits { get; set; } = "One";
    public string Ip { get; set; } = "192.0.2.10";
    public int Port { get; set; } = 9004;
    /// <summary>Passive = 被动接收结果(PLC 硬触发);Command = 软件发读码指令。</summary>
    public string Mode { get; set; } = "Passive";
    /// <summary>Command 模式下的读码触发指令(支持 \r \n \t 转义)。</summary>
    public string TriggerCommand { get; set; } = "";
    /// <summary>结果帧结束符,如 "\r\n"(支持转义);留空按 "\r\n" 处理。
    /// 若与扫码枪实际不符:静默 300ms 后残留缓冲会按一帧发出,超 4096 字节会告警并丢弃。</summary>
    public string Terminator { get; set; } = "\r\n";
    /// <summary>结果帧前缀(如状态字节),从结果中剔除;留空不剔除。</summary>
    public string ResultPrefix { get; set; } = "";
    /// <summary>设备配置的未读码输出;空字符串表示未配置。</summary>
    public string NoReadString { get; set; } = "";
    /// <summary>ASCII / UTF8 / GB2312。</summary>
    public string EncodingName { get; set; } = "ASCII";
    public int TimeoutMs { get; set; } = 3000;
}

public sealed class StorageConfig
{
    public string DataDir { get; set; } = "data";
    public string CsvDir { get; set; } = "export";
}

/// <summary>
/// Webhook 事件推送,鉴权方式参照 GitCode 的 WebHook:
/// Signature = 用签名密钥对请求体做 HMAC-SHA256;Token = 请求头带固定令牌;None = 不带鉴权。
/// </summary>
public sealed class WebhookConfig
{
    public bool Enabled { get; set; }
    public string Url { get; set; } = "";
    public string AuthType { get; set; } = "Signature";
    public string Secret { get; set; } = "";
    /// <summary>订阅的事件:scan.recorded(每条扫码记录)/ plc.alarm(PLC 报警)。</summary>
    public List<string> Events { get; set; } = ["scan.recorded"];
}

public sealed class AppConfig
{
    /// <summary>Sim = 模拟(虚拟 PLC + 虚拟扫码枪);Real = 真实设备。</summary>
    public string RunMode { get; set; } = "Sim";

    public bool SimAutoTrigger { get; set; } = true;
    /// <summary>模拟模式下虚拟 PLC 每 N 毫秒发一次触发信号。</summary>
    public int SimTriggerIntervalMs { get; set; } = 8000;
    /// <summary>Same scanner + same barcode within this interval is flagged as a repeated transmission. Zero disables detection.</summary>
    public int DuplicateTransmissionWindowMs { get; set; } = 500;

    public PlcConfig Plc { get; set; } = new();
    public List<ScannerChannelConfig> Scanners { get; set; } = new()
    {
        new ScannerChannelConfig
        {
            Name = Tr("进料口扫码枪"),
            Brand = "Keyence",
            Model = "SR-1000",
            Role = "TcpClient",
            Ip = "192.0.2.10",
            Port = 9004,
            Mode = "Passive",
        },
    };

    public string ScanMode { get; set; } = "PlcTrigger";
    public WebhookConfig Webhook { get; set; } = new();
    /// <summary>界面语言:zh-CN(默认)/ en。切换后重启生效;不认识的值按中文处理。</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>心跳的默认地址。放在 D900,不和默认工位的 D100/D101 冲突。</summary>
    public const string DefaultHeartbeatDevice = "D900";

    /// <summary>
    /// 默认配置自带一个「上料」工位,并绑定默认扫码枪。位触发模式移除后,触发与结果只走字寄存器
    /// 工位规则,没有工位就无法启动自动扫码;这样开箱即可在模拟模式下运行。
    /// 从文件加载时,配置文件里的 Plc 节会整体替换这里的默认值。
    /// </summary>
    public AppConfig()
    {
        Plc = new PlcConfig
        {
            WordRules = [new PlcWordRule { Name = Tr("上料"), ScannerIds = [Scanners[0].DeviceId] }],
        };
    }

    [JsonIgnore]
    public bool IsListener => ScanMode == "Listener";

    public StorageConfig Storage { get; set; } = new();
    public bool AutoStart { get; set; } = false;
    /// <summary>Last scanner chosen for manual scanning in the main workbench.</summary>
    public string LastManualScannerId { get; set; } = "";

    [JsonIgnore]
    public bool IsSim => string.Equals(RunMode, "Sim", StringComparison.OrdinalIgnoreCase);

    /// <summary>深拷贝:引擎启动时取快照,运行期参数修改不影响在跑会话。</summary>
    public AppConfig Clone() =>
        JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, JsonOpts), JsonOpts)!;

    /// <summary>Keep existing installations runnable after the word-register workflow became mandatory.</summary>
    public void EnsureDefaultWordRule()
    {
        Scanners ??= [];
        Plc ??= new PlcConfig();
        if (Scanners.Count == 0)
            Scanners.Add(new ScannerChannelConfig { Name = Tr("进料口扫码枪") });
        var addedDefaultRule = Plc.WordRules == null || Plc.WordRules.Count == 0;
        if (addedDefaultRule)
        {
            Plc.WordRules = [new PlcWordRule { Name = Tr("上料"), ScannerIds = [Scanners[0].DeviceId] }];
            // Older installations used D100 as the heartbeat address. Once the
            // default word-register rule was introduced, D100 became its request
            // address; move only that legacy default to the reserved heartbeat slot.
            if (Plc.HeartbeatDevice.Equals("D100", StringComparison.OrdinalIgnoreCase))
                Plc.HeartbeatDevice = DefaultHeartbeatDevice;
        }
    }

    public void CopyFrom(AppConfig source)
    {
        var copy = source.Clone();
        RunMode = copy.RunMode;
        ScanMode = copy.ScanMode;
        Webhook = copy.Webhook;
        Language = copy.Language;
        SimAutoTrigger = copy.SimAutoTrigger;
        SimTriggerIntervalMs = copy.SimTriggerIntervalMs;
        Plc = copy.Plc;
        Scanners = copy.Scanners;
        Storage = copy.Storage;
        AutoStart = copy.AutoStart;
        LastManualScannerId = copy.LastManualScannerId;
    }

    public static string NormalizeStoragePath(string? path)
    {
        var value = path?.Trim() ?? "";
        if (value.Length == 0) value = ".";
        return Path.GetFullPath(Path.IsPathRooted(value)
            ? value
            : Path.Combine(AppContext.BaseDirectory, value));
    }

    private static string ConfigPath =>
        Path.Combine(AppContext.BaseDirectory, "config.json");

    /// <summary>
    /// 只读配置文件里的语言字段,不做完整反序列化。加载完整配置前先用它设定界面语言,
    /// 这样反序列化时生成的默认设备名、工位名就跟着界面语言走。文件缺失、字段缺失或损坏时返回 null。
    /// </summary>
    public static string? PeekLanguage()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
            return doc.RootElement.TryGetProperty("Language", out var language) && language.ValueKind == JsonValueKind.String
                ? language.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>从指定目录读取配置(测试用);目录为空时读程序目录。</summary>
    public static AppConfig LoadFrom(string directory)
    {
        var path = string.IsNullOrWhiteSpace(directory) ? ConfigPath : Path.Combine(directory, "config.json");
        if (!File.Exists(path)) return new AppConfig();
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOpts);
            if (cfg != null)
            {
                cfg.UnescapeStrings();
                cfg.EnsureDefaultWordRule();
                return cfg;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("读取配置失败,本次改用默认配置: " + ex.Message);
        }
        return new AppConfig();
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOpts);
                if (cfg != null)
                {
                    var migrated = cfg.UnescapeStrings();
                    if (migrated)
                    {
                        try { cfg.Save(); }
                        catch (Exception ex) { Logger.Warn("配置迁移已在内存生效，但持久化失败: " + ex.Message); }
                    }
                    cfg.EnsureDefaultWordRule();
                    return cfg;
                }
            }
        }
        catch (Exception ex)
        {
            // C10:损坏的配置改名留存,避免之后一次保存把默认值固化、覆盖现场参数
            try
            {
                if (File.Exists(ConfigPath))
                    File.Move(ConfigPath, ConfigPath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}");
            }
            catch { }
            Logger.Warn("读取配置失败,已把损坏文件改名留存,本次改用默认配置: " + ex.Message);
        }
        var def = new AppConfig();
        def.UnescapeStrings();
        return def;
    }

    public void Save()
    {
        var toWrite = CloneForSave();
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        // C10:原子写(临时文件 + 替换,旧文件留 .bak),断电不留半截 JSON
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(toWrite, JsonOpts));
        if (File.Exists(ConfigPath))
            File.Replace(tmp, ConfigPath, ConfigPath + ".bak");
        else
            File.Move(tmp, ConfigPath);
    }

    /// <summary>把内存中的真实控制字符转回 JSON 里的 \r \n 转义串,便于人手编辑配置文件。</summary>
    private AppConfig CloneForSave()
    {
        var copy = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, JsonOpts), JsonOpts)!;
        copy.EscapeStrings();
        return copy;
    }

    private bool UnescapeStrings()
    {
        var changed = false;
        foreach (var s in Scanners)
        {
            if (string.IsNullOrWhiteSpace(s.DeviceId))
            {
                s.DeviceId = Guid.NewGuid().ToString("N");
                changed = true;
            }
            s.TriggerCommand = Unescape(s.TriggerCommand);
            s.Terminator = Unescape(s.Terminator);
            s.ResultPrefix = Unescape(s.ResultPrefix);
        }
        var dataDir = NormalizeStoragePath(Storage.DataDir);
        var csvDir = NormalizeStoragePath(Storage.CsvDir);
        changed |= !string.Equals(Storage.DataDir, dataDir, StringComparison.Ordinal);
        changed |= !string.Equals(Storage.CsvDir, csvDir, StringComparison.Ordinal);
        Storage.DataDir = dataDir;
        Storage.CsvDir = csvDir;
        return changed;
    }

    private void EscapeStrings()
    {
        foreach (var s in Scanners)
        {
            s.TriggerCommand = Escape(s.TriggerCommand);
            s.Terminator = Escape(s.Terminator);
            s.ResultPrefix = Escape(s.ResultPrefix);
        }
    }

    public static string Unescape(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        return s.Replace("\\r\\n", "\r\n").Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\t", "\t");
    }

    public static string Escape(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        return s.Replace("\r\n", "\\r\\n").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }
}
