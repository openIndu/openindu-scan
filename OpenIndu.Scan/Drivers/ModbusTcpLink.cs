using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

/// <summary>Modbus TCP client for coils and holding registers. Addresses are zero based.</summary>
internal sealed class ModbusTcpLink(string host, int port, byte unit) : IPlcLink
{
    private TcpClient? _client;
    private ushort _transaction;
    public string Name => "Modbus TCP";
    public bool IsConnected => _client?.Connected == true;

    public void Connect()
    {
        Close();
        var client = new TcpClient { ReceiveTimeout = 2000, SendTimeout = 2000 };
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            client.ConnectAsync(host, port, timeout.Token).AsTask().GetAwaiter().GetResult();
            _client = client;
        }
        catch { client.Dispose(); throw; }
    }

    internal static ushort Address(string address, char prefix)
    {
        var value = address.Trim();
        if (value.Length < 2 || char.ToUpperInvariant(value[0]) != prefix ||
            !ushort.TryParse(value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            throw new ArgumentException(TrF("Modbus 地址应为 {0} 加 0–65535 的偏移量", prefix));
        return offset;
    }

    public ushort ReadWord(string device)
    {
        var bytes = Request(3, Address(device, 'H'), 1);
        if (bytes.Length != 4 || bytes[1] != 2) throw new IOException(Tr("无效的 Modbus 寄存器响应"));
        return BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2));
    }

    public void WriteWord(string device, ushort value) => Write(6, Address(device, 'H'), value);

    public bool[] ReadBits(string device, int count)
    {
        var address = Address(device, 'C');
        if (count is < 1 or > 2000 || address + count > 65536) throw new ArgumentOutOfRangeException(nameof(count));
        var bytes = Request(1, address, (ushort)count);
        var size = (count + 7) / 8;
        if (bytes.Length != size + 2 || bytes[1] != size) throw new IOException(Tr("无效的 Modbus 线圈响应"));
        return Enumerable.Range(0, count).Select(i => (bytes[2 + i / 8] & (1 << (i % 8))) != 0).ToArray();
    }

    public void WriteBits(string device, bool[] values)
    {
        var address = Address(device, 'C');
        if (address + values.Length > 65536) throw new ArgumentOutOfRangeException(nameof(values));
        for (var i = 0; i < values.Length; i++)
            Write(5, (ushort)(address + i), values[i] ? (ushort)0xFF00 : (ushort)0);
    }

    private void Write(byte function, ushort address, ushort value)
    {
        var response = Request(function, address, value);
        if (response.Length != 5 || BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(1)) != address
            || BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(3)) != value)
            throw new IOException(Tr("Modbus 写入响应与请求不一致"));
    }

    public void WriteWords(string device, ushort[] values)
    {
        var address = Address(device, 'H');
        if (values.Length is < 1 or > 120 || address + values.Length > 65536)
            throw new ArgumentOutOfRangeException(nameof(values));
        var body = new byte[values.Length * 2 + 1];
        body[0] = (byte)(values.Length * 2);
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(1 + i * 2), values[i]);
        var response = Request(16, address, (ushort)values.Length, body);
        if (response.Length != 5 || BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(1)) != address ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(3)) != values.Length)
            throw new IOException(Tr("Modbus 连续字写入响应与请求不一致"));
    }

    private byte[] Request(byte function, ushort address, ushort value, ReadOnlySpan<byte> body = default)
    {
        try
        {
            var stream = _client?.GetStream() ?? throw new IOException(Tr("Modbus 尚未连接"));
            Span<byte> request = stackalloc byte[12 + body.Length];
            request.Clear();
            var transaction = unchecked(++_transaction);
            BinaryPrimitives.WriteUInt16BigEndian(request, transaction);
            BinaryPrimitives.WriteUInt16BigEndian(request[4..], (ushort)(6 + body.Length));
            request[6] = unit;
            request[7] = function;
            BinaryPrimitives.WriteUInt16BigEndian(request[8..], address);
            BinaryPrimitives.WriteUInt16BigEndian(request[10..], value);
            body.CopyTo(request[12..]);
            stream.Write(request);

            Span<byte> header = stackalloc byte[7];
            stream.ReadExactly(header);
            var length = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
            if (BinaryPrimitives.ReadUInt16BigEndian(header) != transaction || header[2] != 0 ||
                header[3] != 0 || header[6] != unit || length is < 3 or > 254)
                throw new IOException(Tr("无效的 Modbus TCP 报文头"));
            var response = new byte[length - 1];
            stream.ReadExactly(response);
            if (response[0] == (function | 0x80)) throw new IOException(TrF("Modbus 异常码 {0}", response[1]));
            if (response[0] != function) throw new IOException(Tr("Modbus 响应功能码不匹配"));
            return response;
        }
        catch { Close(); throw; }
    }

    public void Close()
    {
        _client?.Dispose();
        _client = null;
    }

    public void Dispose() => Close();
}
