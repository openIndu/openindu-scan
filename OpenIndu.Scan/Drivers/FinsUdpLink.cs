using System.Buffers.Binary;
using System.Net.Sockets;
using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

/// <summary>Omron FINS/UDP memory area access for DM words on the configured destination node.</summary>
internal sealed class FinsUdpLink(PlcConfig config) : IPlcLink
{
    private UdpClient? _client;
    private byte _sid;
    public string Name => "Omron FINS/UDP";
    public bool IsConnected => _client != null;

    internal static ushort Address(string address) => ModbusTcpLink.Address(address, 'D');

    public void Connect()
    {
        Close();
        var client = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            client.Client.SendTimeout = 2000;
            client.Client.ReceiveTimeout = 2000;
            client.Connect(config.Ip, config.Port);
            _client = client;
        }
        catch { client.Dispose(); throw; }
    }

    public ushort ReadWord(string device) => BinaryPrimitives.ReadUInt16BigEndian(Exchange(Address(device), 1, []));

    public void WriteWord(string device, ushort value) => WriteWords(device, [value]);

    public void WriteWords(string device, ushort[] values)
    {
        var address = Address(device);
        Exchange(address, (ushort)values.Length, PlcWordEncoding.BigEndian(values, address, 65536));
    }

    private byte[] Exchange(ushort address, ushort count, byte[] payload)
    {
        try
        {
            var socket = _client?.Client ?? throw new IOException(Tr("FINS 尚未连接"));
            var sid = unchecked(++_sid);
            var frame = new byte[] { 0x80, 0, 2, 0, config.FinsDestinationNode, 0, 0,
                config.FinsSourceNode, 0, sid, 1, (byte)(payload.Length == 0 ? 1 : 2),
                0x82, (byte)(address >> 8), (byte)address, 0, (byte)(count >> 8), (byte)count };
            socket.Send(payload.Length == 0 ? frame : [.. frame, .. payload]);
            var response = new byte[512];
            var length = socket.Receive(response);
            if (length < 14 || (response[0] & 0x40) == 0 || response[4] != config.FinsSourceNode ||
                response[7] != config.FinsDestinationNode || response[9] != sid ||
                response[10] != frame[10] || response[11] != frame[11])
                throw new IOException(Tr("FINS 响应与请求不匹配"));
            var endCode = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(12));
            if (endCode != 0) throw new IOException(TrF("FINS 结束码 0x{0:X4}", endCode));
            if (length != 14 + (payload.Length == 0 ? count * 2 : 0)) throw new IOException(Tr("FINS 响应长度不匹配"));
            return response[14..length];
        }
        catch { Close(); throw; }
    }

    public bool[] ReadBits(string device, int count) => throw new NotSupportedException(Tr("FINS 使用字寄存器工位模式"));
    public void WriteBits(string device, bool[] values) => throw new NotSupportedException(Tr("FINS 使用字寄存器工位模式"));
    public void Close() { _client?.Dispose(); _client = null; }
    public void Dispose() => Close();
}
