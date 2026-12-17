using System.Buffers.Binary;
using System.Text.RegularExpressions;
using OpenIndu.Scan.Core;
using S7.Net;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

internal sealed partial class S7PlcLink : IPlcLink
{
    private readonly Plc _plc;
    public string Name => "Siemens S7";
    public bool IsConnected => _plc.IsConnected;

    internal S7PlcLink(PlcConfig config)
    {
        var cpu = ParseCpu(config.S7Cpu);
        _plc = new Plc(cpu, config.Ip, config.Port, config.S7Rack, config.S7Slot)
        {
            ReadTimeout = 2000, WriteTimeout = 2000,
        };
    }

    internal static CpuType ParseCpu(string value) =>
        Enum.TryParse<CpuType>(value, true, out var cpu) && Enum.IsDefined(cpu)
            ? cpu : throw new ArgumentException(Tr("未知 S7 CPU 类型"));

    [GeneratedRegex(@"^DB([0-9]+)\.DBW([0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordAddress();

    internal static (int Block, int Offset) Address(string value)
    {
        var match = WordAddress().Match(value.Trim());
        if (!match.Success || !ushort.TryParse(match.Groups[1].Value, out var block) || block == 0 ||
            !int.TryParse(match.Groups[2].Value, out var offset) || offset is < 0 or > 2097150 || offset % 2 != 0)
            throw new ArgumentException(Tr("S7 地址应为 DB1.DBW0 形式，字节偏移为偶数"));
        return (block, offset);
    }

    public void Connect()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        _plc.OpenAsync(stop.Token).GetAwaiter().GetResult();
    }

    public ushort ReadWord(string device)
    {
        var (block, offset) = Address(device);
        return BinaryPrimitives.ReadUInt16BigEndian(_plc.ReadBytes(DataType.DataBlock, block, offset, 2));
    }

    public void WriteWord(string device, ushort value) => WriteWords(device, [value]);

    public void WriteWords(string device, ushort[] values)
    {
        var (block, offset) = Address(device);
        var bytes = PlcWordEncoding.BigEndian(values, offset, 2097152, 2);
        _plc.WriteBytes(DataType.DataBlock, block, offset, bytes);
    }

    public bool[] ReadBits(string device, int count) => throw new NotSupportedException(Tr("S7 使用字寄存器工位模式"));
    public void WriteBits(string device, bool[] values) => throw new NotSupportedException(Tr("S7 使用字寄存器工位模式"));
    public void Close() => _plc.Close();
    public void Dispose() => ((IDisposable)_plc).Dispose();
}

internal static class PlcWordEncoding
{
    internal static byte[] BigEndian(ushort[] words, int offset, int limit, int stride = 1)
    {
        if (words.Length is < 1 or > 120 || offset + words.Length * stride > limit)
            throw new ArgumentOutOfRangeException(nameof(words));
        var bytes = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), words[i]);
        return bytes;
    }
}
