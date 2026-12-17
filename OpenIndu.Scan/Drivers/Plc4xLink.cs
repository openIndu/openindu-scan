using org.apache.plc4net;
using org.apache.plc4net.api;
using org.apache.plc4net.drivers.modbus;
using org.apache.plc4net.drivers.s7;
using org.apache.plc4net.drivers.slmp;
using org.apache.plc4net.spi.drivers.functions;
using org.apache.plc4net.spi.drivers.messages;
using org.apache.plc4net.spi.transports;
using org.apache.plc4net.types;
using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

/// <summary>
/// 通过 Apache PLC4X 的 .NET 库读写 PLC,支持西门子 S7、Modbus TCP 和三菱 SLMP。
/// 点位地址沿用本软件的写法(S7:DB1.DBW0;Modbus:H100;SLMP:D100),在这里换算成 PLC4X 的标签。
/// 三种协议都只做字寄存器读写。PLC4X 自己不重连:连接失效后 IsConnected 变成 false,由引擎重新调用 Connect。
/// </summary>
internal sealed class Plc4xLink : IPlcLink
{
    public const string S7 = "Plc4xS7";
    public const string ModbusTcp = "Plc4xModbusTcp";
    public const string Slmp = "Plc4xSlmp";

    private static readonly object RegistrationGate = new();
    private static bool _registered;

    private readonly PlcConfig _config;
    private IPlcConnection? _connection;

    internal static bool IsPlc4x(string protocol) => protocol is S7 or ModbusTcp or Slmp;

    internal Plc4xLink(PlcConfig config) => _config = config;

    public string Name => _config.Protocol switch
    {
        S7 => Tr("PLC4X 西门子 S7"),
        ModbusTcp => "PLC4X Modbus TCP",
        _ => Tr("PLC4X 三菱 SLMP"),
    };

    public bool IsConnected => _connection?.IsConnected == true;

    internal static string ConnectionString(PlcConfig plc) => plc.Protocol switch
    {
        S7 => $"s7://{plc.Ip}:{plc.Port}?remote-rack={plc.S7Rack}&remote-slot={plc.S7Slot}&tcp.connect-timeout=3000",
        ModbusTcp => $"modbus-tcp://{plc.Ip}:{plc.Port}?default-unit-identifier={plc.UnitId}&request-timeout-ms=3000&tcp.connect-timeout=3000",
        _ => $"slmp://{plc.Ip}:{plc.Port}?request-timeout-ms=3000&tcp.connect-timeout=3000",
    };

    /// <summary>
    /// 把本软件的点位地址换成 PLC4X 标签。count 大于 1 表示从这一点开始的连续 count 个字。
    /// 地址与协议不符时抛 ArgumentException。
    /// </summary>
    internal static string Tag(string protocol, string device, int count = 1)
    {
        if (count < 1) throw new ArgumentException(Tr("连续字的个数必须大于 0"), nameof(count));
        var range = count > 1 ? $"[0..{count - 1}]" : "";
        switch (protocol)
        {
            case S7:
                var (block, offset) = S7PlcLink.Address(device);
                return $"%DB{block}.DBW{offset}{range}:UINT";
            case ModbusTcp:
                // 本软件按零基偏移写(H100 = 偏移 100);PLC4X 的 holding-register 从 1 起,线上地址是它减 1
                return $"holding-register:{ModbusTcpLink.Address(device, 'H') + 1}{range}:UINT";
            case Slmp:
                var (code, number) = McPlcLink.ParseDevice(device);
                // W 在 PLC4X 里按十六进制编号,与本软件 MC 地址的写法一致
                return code switch
                {
                    0xA8 => $"D{number}{range}:UINT",
                    0xAF => $"R{number}{range}:UINT",
                    0xB4 => $"W{number:X}{range}:UINT",
                    _ => throw new ArgumentException(TrF("SLMP 字点位只支持 D、W、R 软元件：{0}", device)),
                };
            default:
                throw new ArgumentException(TrF("未知的 PLC4X 协议：{0}", protocol), nameof(protocol));
        }
    }

    public void Connect()
    {
        Close();
        EnsureDriversRegistered();
        _connection = PlcDriverManager.Instance.GetConnection(ConnectionString(_config));
    }

    private static void EnsureDriversRegistered()
    {
        lock (RegistrationGate)
        {
            if (_registered) return;
            var transports = new DefaultTransportManager();
            var manager = PlcDriverManager.Instance;
            manager.RegisterDriver(new S7Driver(transports));
            manager.RegisterDriver(new ModbusTcpDriver(transports));
            manager.RegisterDriver(new SlmpDriver(transports));
            _registered = true;
        }
    }

    public ushort ReadWord(string device)
    {
        var connection = RequireConnection();
        var tag = Tag(_config.Protocol, device);
        var response = (DefaultPlcReadResponse)Exchange(() =>
        {
            // 三个驱动的请求构造器和请求对象类型不完全一样,这里只按公共接口用,再转成公共的请求类型
            var builder = connection.ReadRequestBuilder!;
            builder.AddTagAddress("v", tag);
            return ((PlcReader)connection).Read((DefaultPlcReadRequest)builder.Build()).GetAwaiter().GetResult();
        });
        if (response.GetResponseCode("v") != PlcResponseCode.Ok)
            throw new IOException(TrF("PLC4X 读取 {0} 失败：{1}", device, response.GetResponseCode("v")));
        return response.GetValue("v")!.GetUshort();
    }

    public void WriteWord(string device, ushort value) => WriteWords(device, [value]);

    public void WriteWords(string device, ushort[] values)
    {
        if (values.Length is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(values));
        var connection = RequireConnection();
        var tag = Tag(_config.Protocol, device, values.Length);
        var response = (DefaultPlcWriteResponse)Exchange(() =>
        {
            var builder = connection.WriteRequestBuilder!;
            builder.AddTag("v", tag, values);
            return ((PlcWriter)connection).Write((DefaultPlcWriteRequest)builder.Build()).GetAwaiter().GetResult();
        });
        if (response.GetResponseCode("v") != PlcResponseCode.Ok)
            throw new IOException(TrF("PLC4X 写入 {0} 失败：{1}", device, response.GetResponseCode("v")));
    }

    public bool[] ReadBits(string device, int count) => throw new NotSupportedException(Tr("PLC4X 驱动只支持字寄存器工位模式"));
    public void WriteBits(string device, bool[] values) => throw new NotSupportedException(Tr("PLC4X 驱动只支持字寄存器工位模式"));

    public void Close()
    {
        var connection = _connection;
        _connection = null;
        if (connection == null) return;
        try { connection.Close(); } catch { }
        try { connection.Dispose(); } catch { }
    }

    public void Dispose() => Close();

    private IPlcConnection RequireConnection() =>
        _connection is { IsConnected: true } connection ? connection : throw new IOException(Tr("PLC4X 连接已断开"));

    /// <summary>把 PLC4X 抛出的各种异常统一成 IOException,和其他 PLC 驱动的约定一致(引擎据此重连)。</summary>
    private static object Exchange(Func<object> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is not IOException and not OperationCanceledException)
        {
            throw new IOException(TrF("PLC4X 通信失败：{0}", ex.Message), ex);
        }
    }
}
