using System.Net.Sockets;
using System.Text.RegularExpressions;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

/// <summary>PLC 链路抽象:各协议字寄存器读写共用;触发与结果都走字寄存器工位规则,没有位操作。</summary>
public interface IPlcLink : IDisposable
{
    string Name { get; }
    bool IsConnected { get; }
    void Connect();
    void Close();
    ushort ReadWord(string device);
    void WriteWord(string device, ushort value);
    void WriteWords(string device, ushort[] values) => throw new NotSupportedException(Tr("当前设备不支持连续字写入"));
}

/// <summary>
/// 三菱 MC 协议(QnA 兼容 3E 帧,二进制)以太网通信。
/// 支持 Q/C 系列(QJ71E71)与 FX5U 内置以太网,端口按 PLC 参数配置
/// (Q 系列常见 2000,FX5U 常见 4993,以 PLC 侧参数为准)。
/// </summary>
public sealed partial class McPlcLink : IPlcLink
{
    public string Name => $"PLC({_ip}:{_port})";
    public bool IsConnected => _tcp?.Connected == true;

    private readonly string _ip;
    private readonly int _port;
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private readonly object _ioGate = new();

    public McPlcLink(string ip, int port)
    {
        _ip = ip;
        _port = port;
    }

    public void Connect()
    {
        lock (_ioGate)
        {
            Close();
            var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var connectTask = tcp.ConnectAsync(_ip, _port, cts.Token).AsTask();
            try
            {
                connectTask.Wait(cts.Token);
            }
            catch
            {
                tcp.Dispose();
                throw new TimeoutException(TrF("连接 PLC 超时({0}:{1})", _ip, _port));
            }
            tcp.ReceiveTimeout = 3000;
            tcp.SendTimeout = 3000;
            _tcp = tcp;
            _stream = tcp.GetStream();
        }
    }

    public void Close()
    {
        lock (_ioGate)
        {
            _stream?.Dispose();
            _stream = null;
            _tcp?.Dispose();
            _tcp = null;
        }
    }

    public void Dispose() => Close();

    public ushort ReadWord(string device)
    {
        var (code, head) = ParseDevice(device);
        var data = Exchange(BuildFrame(0x0401, code, head, 1, null));
        if (data.Length < 2) throw new IOException(Tr("MC 帧字读取返回数据不足"));
        return BitConverter.ToUInt16(data, 0);
    }

    public void WriteWord(string device, ushort value)
    {
        var (code, head) = ParseDevice(device);
        Exchange(BuildFrame(0x1401, code, head, 1, BitConverter.GetBytes(value)));
    }

    public void WriteWords(string device, ushort[] values)
    {
        if (values.Length is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(values));
        var (code, head) = ParseDevice(device);
        var data = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++) WriteU16(data, i * 2, values[i]);
        Exchange(BuildFrame(0x1401, code, head, values.Length, data));
    }

    // ---------- 3E 帧编解码 ----------

    /// <summary>构造 3E 二进制帧。data=null 表示读;否则为写数据。</summary>
    internal static byte[] BuildFrame(ushort command, byte deviceCode, int head, int points, byte[]? data,
        bool bitAccess = false)
    {
        if (head is < 0 or > 0xFFFFFF) throw new ArgumentOutOfRangeException(nameof(head));
        if (points is < 1 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(points));
        var dataLength = 12 + (data?.Length ?? 0);
        if (dataLength > ushort.MaxValue) throw new ArgumentException(Tr("MC 请求过长"));
        var frame = new byte[9 + dataLength];
        frame[0] = 0x50;
        frame[3] = 0xFF;                  // 本地站
        WriteU16(frame, 4, 0x03FF);       // 目标模块 I/O
        WriteU16(frame, 7, dataLength);
        WriteU16(frame, 9, 8);            // PLC 监视定时器，单位 250 ms
        WriteU16(frame, 11, command);
        WriteU16(frame, 13, bitAccess ? 1 : 0);
        WriteU24(frame, 15, head);
        frame[18] = deviceCode;
        WriteU16(frame, 19, points);
        data?.CopyTo(frame, 21);
        return frame;
    }

    /// <summary>发送帧并解析响应,返回数据段(不含结束码)。</summary>
    private byte[] Exchange(byte[] request)
    {
        lock (_ioGate)
        {
            if (_stream == null) throw new InvalidOperationException(Tr("PLC 未连接"));
            _stream.Write(request, 0, request.Length);

            var header = ReadExactly(9);
            if (header[0] != 0xD0 || header[1] != 0x00)
                throw new IOException(TrF("MC 响应副头部异常: {0:X2} {1:X2}", header[0], header[1]));
            var len = header[7] | (header[8] << 8);
            if (len < 2) throw new IOException(Tr("MC 响应长度异常"));
            var rest = ReadExactly(len);
            var endCode = rest[0] | (rest[1] << 8);
            if (endCode != 0)
                throw new McException(endCode);
            var data = new byte[len - 2];
            Array.Copy(rest, 2, data, 0, data.Length);
            return data;
        }
    }

    private byte[] ReadExactly(int count)
    {
        if (_stream == null) throw new InvalidOperationException(Tr("PLC 未连接"));
        var buf = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = _stream.Read(buf, read, count - read);
            if (n <= 0) throw new IOException(Tr("PLC 连接被关闭"));
            read += n;
        }
        return buf;
    }

    private static void WriteU16(byte[] buf, int off, int value)
    {
        buf[off] = (byte)(value & 0xFF);
        buf[off + 1] = (byte)((value >> 8) & 0xFF);
    }

    private static void WriteU24(byte[] buf, int off, int value)
    {
        buf[off] = (byte)(value & 0xFF);
        buf[off + 1] = (byte)((value >> 8) & 0xFF);
        buf[off + 2] = (byte)((value >> 16) & 0xFF);
    }

    /// <summary>
    /// 解析软元件地址。X/Y 为八进制编号,B/W 为十六进制编号,其余十进制。
    /// 例如 X20 → 0x9C, 16(八进制 20 = 十进制 16)。
    /// </summary>
    internal static (byte code, int head) ParseDevice(string address)
    {
        var m = DeviceRegex().Match(address.Trim());
        if (!m.Success) throw new ArgumentException(TrF("无法解析软元件地址: {0}", address));
        var name = m.Groups[1].Value.ToUpperInvariant();
        var digits = m.Groups[2].Value;
        byte code = name switch
        {
            "D" => 0xA8,
            "M" => 0x90,
            "L" => 0x92,
            "SM" => 0x91,
            "SD" => 0xA9,
            "X" => 0x9C,
            "Y" => 0x9D,
            "B" => 0xA0,
            "W" => 0xB4,
            "R" => 0xAF,
            "ZR" => 0xB0,
            _ => throw new ArgumentException(TrF("暂不支持的软元件类型: {0}(可扩展)", name)),
        };
        var radix = name is "X" or "Y" ? 8 : name is "B" or "W" ? 16 : 10;
        var head = Convert.ToInt32(digits, radix);
        return (code, head);
    }

    /// <summary>地址格式校验(保存参数前用,坏地址会引发运行期重试风暴)。</summary>
    public static bool IsValidAddress(string address)
    {
        try { ParseDevice(address); return true; }
        catch { return false; }
    }

    [GeneratedRegex(@"^([A-Za-z]{1,2})([0-9A-Fa-f]+)$")]
    private static partial Regex DeviceRegex();
}

/// <summary>MC 协议结束码异常(非 0)。</summary>
public sealed class McException : IOException
{
    public int EndCode { get; }
    public McException(int endCode)
        : base(TrF("MC 协议结束码错误: 0x{0:X4}", endCode))
        => EndCode = endCode;
}
