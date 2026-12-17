using System.Net;
using System.Net.Sockets;
using OpenIndu.Scan.Drivers;
using Xunit;

namespace OpenIndu.Scan.Tests;

/// <summary>MC 协议 3E 帧编解码金标测试 + 本地 TCP 假 PLC 回环测试。</summary>
public class McFrameTests
{
    [Fact]
    public void ReadWordRequest_D100x2_GoldenBytes()
    {
        // 读 D100 起两个软元件:50 00 00 FF FF 03 00 | 长度 0C 00 | 定时器 08 00 | 0401 | 0000 | 64 00 00 | A8 | 02 00
        var frame = McPlcLink.BuildFrame(0x0401, 0xA8, 100, 2, null);
        var expected = new byte[]
        {
            0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0C, 0x00,
            0x08, 0x00, 0x01, 0x04, 0x00, 0x00, 0x64, 0x00, 0x00, 0xA8, 0x02, 0x00,
        };
        Assert.Equal(expected, frame);
    }

    [Fact]
    public void WriteWordRequest_M100_1Point_GoldenBytes()
    {
        // 位触发模式已移除,写路径以「写一个字」为基准帧(数据段小端)
        var frame = McPlcLink.BuildFrame(0x1401, 0x90, 100, 1, [0x10, 0x00]);
        var expected = new byte[]
        {
            0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0E, 0x00,
            0x08, 0x00, 0x01, 0x14, 0x00, 0x00, 0x64, 0x00, 0x00, 0x90, 0x01, 0x00, 0x10, 0x00,
        };
        Assert.Equal(expected, frame);
    }

    [Theory]
    [InlineData("D100", 0xA8, 100)]
    [InlineData("M50", 0x90, 50)]
    [InlineData("X20", 0x9C, 16)]   // X 八进制:20(oct) = 16
    [InlineData("Y7", 0x9D, 7)]
    [InlineData("B1A", 0xA0, 26)]   // B 十六进制
    [InlineData("W10", 0xB4, 16)]   // W 十六进制
    [InlineData("ZR1000", 0xB0, 1000)]
    public void ParseDevice_MapsCodesAndRadixes(string addr, byte code, int head)
    {
        var (c, h) = McPlcLink.ParseDevice(addr);
        Assert.Equal(code, c);
        Assert.Equal(head, h);
    }

    [Fact]
    public void ParseDevice_Invalid_Throws()
    {
        Assert.Throws<ArgumentException>(() => McPlcLink.ParseDevice("XX99"));
        Assert.Throws<ArgumentException>(() => McPlcLink.ParseDevice("D"));
    }

    [Theory]
    [InlineData("D100", true)]
    [InlineData("X20", true)]
    [InlineData("B1A", true)]
    [InlineData("SM15", true)]
    [InlineData("XX99", false)]
    [InlineData("D", false)]
    [InlineData("", false)]
    [InlineData("D12x", false)]
    public void IsValidAddress_Checks(string addr, bool expected)
        => Assert.Equal(expected, McPlcLink.IsValidAddress(addr));

    /// <summary>假 PLC:按 3E 帧回数据,验证真实 TCP 收发路径。</summary>
    private static async Task<(TcpListener listener, int port)> StartFakePlcAsync(
        Func<byte[], byte[]> responder)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buf = new byte[512];
            while (true)
            {
                var header = await ReadExactlyAsync(stream, 9);
                var len = header[7] | (header[8] << 8);
                _ = await ReadExactlyAsync(stream, len);
                var resp = responder(header);
                await stream.WriteAsync(resp, 0, resp.Length);
            }
        });
        await Task.Delay(100);
        return (listener, port);
    }

    private static async Task<byte[]> ReadExactlyAsync(NetworkStream s, int count)
    {
        var buf = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = await s.ReadAsync(buf, read, count - read);
            if (n <= 0) throw new IOException("closed");
            read += n;
        }
        return buf;
    }

    private static byte[] WordResponse(params ushort[] words)
    {
        var data = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            data[i * 2] = (byte)(words[i] & 0xFF);
            data[i * 2 + 1] = (byte)(words[i] >> 8);
        }
        var frame = new byte[11 + data.Length];
        frame[0] = 0xD0; frame[1] = 0x00;
        frame[2] = 0x00; frame[3] = 0xFF;
        frame[4] = 0xFF; frame[5] = 0x03; frame[6] = 0x00;
        var len = 2 + data.Length;
        frame[7] = (byte)(len & 0xFF); frame[8] = (byte)(len >> 8);
        frame[9] = 0x00; frame[10] = 0x00; // 结束码 0
        Array.Copy(data, 0, frame, 11, data.Length);
        return frame;
    }

    [Fact]
    public async Task McPlcLink_ReadWord_OverTcpLoopback()
    {
        var (listener, port) = await StartFakePlcAsync(_ => WordResponse(0x1234));
        try
        {
            using var plc = new McPlcLink("127.0.0.1", port);
            plc.Connect();
            Assert.True(plc.IsConnected);
            Assert.Equal((ushort)0x1234, plc.ReadWord("D100"));
            plc.Close();
            Assert.False(plc.IsConnected);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task McPlcLink_Read111AndWrite222_OverTcpLoopback()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var peer = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                var stream = client.GetStream();
                var request = new byte[21];
                await stream.ReadExactlyAsync(request, timeout.Token);
                Assert.Equal(Convert.FromHexString("500000FFFF03000C00080001040000640000A80100"), request);
                await stream.WriteAsync(WordResponse(111), timeout.Token);
                var write = new byte[23];
                await stream.ReadExactlyAsync(write, timeout.Token);
                Assert.Equal(Convert.FromHexString("500000FFFF03000E00080001140000650000A80100DE00"), write);
                await stream.WriteAsync(WordResponse(), timeout.Token);
            });
            using var link = new McPlcLink("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
            link.Connect();
            Assert.Equal(111, link.ReadWord("D100"));
            link.WriteWord("D101", 222);
            await peer.WaitAsync(timeout.Token);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task McPlcLink_EndCodeError_Throws()
    {
        var frame = new byte[11];
        frame[0] = 0xD0; frame[1] = 0x00;
        frame[7] = 0x02; frame[8] = 0x00;
        frame[9] = 0x59; frame[10] = 0xC0; // 结束码 0xC059(小端)
        var (listener, port) = await StartFakePlcAsync(_ => frame);
        try
        {
            using var plc = new McPlcLink("127.0.0.1", port);
            plc.Connect();
            var ex = Assert.Throws<McException>(() => plc.ReadWord("D100"));
            Assert.Equal(0xC059, ex.EndCode);
        }
        finally
        {
            listener.Stop();
        }
    }
}
