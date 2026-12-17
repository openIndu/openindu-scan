using System.Net.Sockets;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using Xunit;
using static OpenIndu.Scan.Tests.TestLoopback;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 通过 PLC4X 的 .NET 库读写西门子 S7、Modbus TCP、三菱 SLMP。对端是本机假 PLC,
/// 只验证本软件到 PLC4X 这一段的链路,不代表任何实机已验收。
/// </summary>
public sealed class Plc4xLinkTests
{
    private const string S7 = "Plc4xS7", Modbus = "Plc4xModbusTcp", Slmp = "Plc4xSlmp";

    // ---------- 地址与连接参数换算 ----------

    [Theory]
    [InlineData("Plc4xS7", "DB1.DBW10", 1, "%DB1.DBW10:UINT")]
    [InlineData("Plc4xS7", "DB2.DBW20", 3, "%DB2.DBW20[0..2]:UINT")]
    [InlineData("Plc4xModbusTcp", "H100", 1, "holding-register:101:UINT")]
    [InlineData("Plc4xModbusTcp", "H200", 4, "holding-register:201[0..3]:UINT")]
    [InlineData("Plc4xSlmp", "D100", 1, "D100:UINT")]
    [InlineData("Plc4xSlmp", "D100", 2, "D100[0..1]:UINT")]
    [InlineData("Plc4xSlmp", "W1A", 1, "W1A:UINT")]
    [InlineData("Plc4xSlmp", "R500", 1, "R500:UINT")]
    public void AppAddresses_AreTranslatedToPlc4xTags(string protocol, string device, int count, string expected) =>
        Assert.Equal(expected, Plc4xLink.Tag(protocol, device, count));

    [Theory]
    [InlineData("Plc4xS7", "D100")]
    [InlineData("Plc4xS7", "DB1.DBW3")]
    [InlineData("Plc4xModbusTcp", "D100")]
    [InlineData("Plc4xSlmp", "DB1.DBW0")]
    [InlineData("Plc4xSlmp", "M100")]
    public void AddressesThatDoNotFitTheProtocol_AreRejected(string protocol, string device) =>
        Assert.Throws<ArgumentException>(() => Plc4xLink.Tag(protocol, device));

    [Fact]
    public void ConnectionStrings_CarryEachProtocolsOwnParameters()
    {
        var plc = new PlcConfig { Ip = "10.0.0.1", S7Rack = 0, S7Slot = 1, UnitId = 5 };
        plc.Protocol = S7;
        plc.Port = 102;
        Assert.Equal("s7://10.0.0.1:102?remote-rack=0&remote-slot=1&tcp.connect-timeout=3000", Plc4xLink.ConnectionString(plc));
        plc.Protocol = Modbus;
        plc.Port = 502;
        Assert.Equal("modbus-tcp://10.0.0.1:502?default-unit-identifier=5&request-timeout-ms=3000&tcp.connect-timeout=3000", Plc4xLink.ConnectionString(plc));
        plc.Protocol = Slmp;
        plc.Port = 5007;
        Assert.Equal("slmp://10.0.0.1:5007?request-timeout-ms=3000&tcp.connect-timeout=3000", Plc4xLink.ConnectionString(plc));
    }

    [Fact]
    public void Plc4xProtocols_AreCreatedFromTheFactory()
    {
        foreach (var protocol in new[] { S7, Modbus, Slmp })
        {
            var config = new AppConfig
            {
                RunMode = "Real",
                Plc = new PlcConfig { Protocol = protocol, Ip = "10.0.0.1", HeartbeatEnabled = false },
            };
            Assert.IsType<Plc4xLink>(PlcLinks.Create(config));
            Assert.Null(PlcLinks.FindError(config, ConfigSection.Plc));
        }
    }

    // ---------- Modbus TCP ----------

    [Fact]
    public async Task Modbus_ThroughPlc4x_UsesOneBasedWireAddresses_AndReconnectsAfterThePeerCloses()
    {
        var registers = new ushort[512];
        registers[100] = 0x1234;
        var served = 0;
        using var peer = new LoopbackPeer(async (connection, stream) =>
        {
            while (true)
            {
                var request = await ReadModbusFrameAsync(stream);
                // 第一条连接:应答一次后,等客户端发来下一个请求时再断开,避免响应和断开同时到达
                if (connection == 0 && served == 1)
                {
                    CloseGracefully(stream);
                    return;
                }
                var address = (request[8] << 8) | request[9];
                switch (request[7])
                {
                    case 3:
                        var count = (request[10] << 8) | request[11];
                        var pdu = new byte[2 + count * 2];
                        pdu[0] = 3;
                        pdu[1] = (byte)(count * 2);
                        for (var i = 0; i < count; i++)
                            (pdu[2 + i * 2], pdu[3 + i * 2]) = ((byte)(registers[address + i] >> 8), (byte)registers[address + i]);
                        await stream.WriteAsync(ModbusReply(request, pdu));
                        break;
                    case 6:
                        registers[address] = (ushort)((request[10] << 8) | request[11]);
                        await stream.WriteAsync(ModbusReply(request, request[7..12]));
                        break;
                    default: // 16 连续写
                        var quantity = (request[10] << 8) | request[11];
                        for (var i = 0; i < quantity; i++)
                            registers[address + i] = (ushort)((request[13 + i * 2] << 8) | request[14 + i * 2]);
                        await stream.WriteAsync(ModbusReply(request, request[7..12]));
                        break;
                }
                served++;
            }
        });
        using var link = new Plc4xLink(new PlcConfig { Protocol = Modbus, Ip = "127.0.0.1", Port = peer.Port, UnitId = 1 });
        link.Connect();
        Assert.Equal(0x1234, link.ReadWord("H100")); // 本软件的 H100 = 线上偏移 100 = PLC4X 的 holding-register:101
        Assert.Throws<IOException>(() => link.ReadWord("H100")); // 对端已断开
        Assert.False(link.IsConnected);
        link.Connect();
        link.WriteWord("H101", 0xABCD);
        link.WriteWords("H200", [1, 2, 3]);
        Assert.Equal((0xABCD, (ushort)1, (ushort)3), (registers[101], registers[200], registers[202]));
        Assert.Equal(new ushort[] { 1, 2, 3 }, [link.ReadWord("H200"), link.ReadWord("H201"), link.ReadWord("H202")]);
    }

    // ---------- 三菱 SLMP ----------

    [Fact]
    public void Slmp_ThroughPlc4x_ReadsWritesBlocks_AndTurnsAnErrorEndCodeIntoAnException()
    {
        var lastWrite = new ushort[0];
        using var peer = new LoopbackPeer(async (_, stream) =>
        {
            while (true)
            {
                var request = await ReadMcFrameAsync(stream);
                var head = request[15] | (request[16] << 8) | (request[17] << 16);
                var points = request[19] | (request[20] << 8);
                byte[] response;
                if (request[12] == 0x04) // 批量读:每个字回它的设备号,D999 回结束码错误
                {
                    if (head == 999)
                        response = [0xD0, 0, 0, 0xFF, 0xFF, 3, 0, 2, 0, 0x59, 0xC0]; // 长度只含结束码
                    else
                    {
                        response = new byte[11 + points * 2];
                        (response[0], response[3], response[4], response[5], response[7]) = (0xD0, 0xFF, 0xFF, 3, (byte)(2 + points * 2));
                        for (var i = 0; i < points; i++)
                        {
                            var value = (ushort)(head + i);
                            (response[11 + i * 2], response[12 + i * 2]) = ((byte)value, (byte)(value >> 8));
                        }
                    }
                }
                else // 批量写
                {
                    lastWrite = new ushort[points];
                    for (var i = 0; i < points; i++)
                        lastWrite[i] = (ushort)(request[21 + i * 2] | (request[22 + i * 2] << 8));
                    response = [0xD0, 0, 0, 0xFF, 0xFF, 3, 0, 2, 0, 0, 0];
                }
                await stream.WriteAsync(response);
            }
        });
        using var link = new Plc4xLink(new PlcConfig { Protocol = Slmp, Ip = "127.0.0.1", Port = peer.Port });
        link.Connect();
        Assert.Equal(100, link.ReadWord("D100"));
        link.WriteWord("D101", 222);
        Assert.Equal(new ushort[] { 222 }, lastWrite);
        link.WriteWords("D200", [1, 2, 3]);
        Assert.Equal(new ushort[] { 1, 2, 3 }, lastWrite);
        Assert.Equal(202, link.ReadWord("D202"));
        // PLC4X 把非零结束码统一映射成 RemoteError(具体结束码只写在它自己的日志里)
        var error = Assert.Throws<IOException>(() => link.ReadWord("D999"));
        Assert.Contains("D999", error.Message);
        Assert.Contains("RemoteError", error.Message);
    }

    // ---------- 西门子 S7 ----------

    private sealed class FakeS7
    {
        private readonly Dictionary<(int Db, int Offset), ushort> _memory = [];
        /// <summary>收发的报文(十六进制),测试失败时用来定位。</summary>
        public List<string> Trace { get; } = [];

        /// <summary>假 S7 CPU:应答 COTP 连接确认和 S7 建链,读请求回数据,写请求记下数据。</summary>
        public Task Serve(int connection, NetworkStream stream)
        {
            var requests = 0;
            return ServeAsync();

            async Task ServeAsync()
            {
                var cotp = await ReadTpktFrameAsync(stream);
                Trace.Add("< " + Convert.ToHexString(cotp));
                if (cotp.Length < 6 || cotp[5] != 0xE0) return;
                await stream.WriteAsync(Convert.FromHexString("0300000B06D00001000200"));
                while (true)
                {
                    var request = await ReadTpktFrameAsync(stream);
                    Trace.Add("< " + Convert.ToHexString(request));
                    if (request.Length < 18) return;
                    // 第一条连接:应答完读、写两个请求后,等客户端发来下一个请求时再断开。
                    // 答完立刻断开会有时序竞争(对端可能先处理断开、后处理已收到的响应)。
                    if (connection == 0 && request[17] != 0xF0 && requests == 2)
                    {
                        CloseGracefully(stream);
                        return;
                    }
                    var reference = (ushort)((request[11] << 8) | request[12]);
                    byte[] message;
                    switch (request[17])
                    {
                        case 0xF0: // Setup Communication
                            message = [0x32, 0x03, 0, 0, (byte)(reference >> 8), (byte)reference, 0, 8, 0, 0, 0, 0,
                                0xF0, 0, 0, 1, 0, 1, 0, 240];
                            break;
                        case 0x04: // Read Var:每个元素回它所在的字偏移对应的数据
                            var items = request[18];
                            var data = new List<byte>();
                            for (var i = 0; i < items; i++)
                            {
                                var item = 19 + i * 12;
                                var elements = (request[item + 4] << 8) | request[item + 5];
                                var db = (request[item + 6] << 8) | request[item + 7];
                                var offset = ((request[item + 9] << 16) | (request[item + 10] << 8) | request[item + 11]) >> 3;
                                data.Add(0xFF);
                                data.Add(0x04);
                                data.AddRange([(byte)(elements * 16 >> 8), (byte)(elements * 16)]);
                                for (var element = 0; element < elements; element++)
                                {
                                    var value = _memory.GetValueOrDefault((db, offset + element * 2), (ushort)(offset + element * 2));
                                    data.AddRange([(byte)(value >> 8), (byte)value]);
                                }
                            }
                            message = [0x32, 0x03, 0, 0, (byte)(reference >> 8), (byte)reference, 0, 2, (byte)(data.Count >> 8), (byte)data.Count, 0, 0, 0x04, (byte)items, .. data];
                            break;
                        default: // Write Var:每个数据项记下它写的字
                            var writes = request[18];
                            var payload = 17 + ((request[13] << 8) | request[14]);
                            for (var i = 0; i < writes; i++)
                            {
                                var item = 19 + i * 12;
                                var elements = (request[item + 4] << 8) | request[item + 5];
                                var db = (request[item + 6] << 8) | request[item + 7];
                                var offset = ((request[item + 9] << 16) | (request[item + 10] << 8) | request[item + 11]) >> 3;
                                payload += 4; // 跳过返回码、传输长度类型和长度
                                for (var element = 0; element < elements; element++)
                                {
                                    _memory[(db, offset + element * 2)] = (ushort)((request[payload] << 8) | request[payload + 1]);
                                    payload += 2;
                                }
                            }
                            message = [0x32, 0x03, 0, 0, (byte)(reference >> 8), (byte)reference, 0, 2, 0, (byte)writes, 0, 0, 0x05, (byte)writes,
                                .. Enumerable.Repeat((byte)0xFF, writes)];
                            break;
                    }
                    var length = 7 + message.Length;
                    byte[] frame = [0x03, 0, (byte)(length >> 8), (byte)length, 0x02, 0xF0, 0x80, .. message];
                    Trace.Add("> " + Convert.ToHexString(frame));
                    await stream.WriteAsync(frame);
                    if (request[17] != 0xF0) requests++;
                }
            }
        }

        public ushort this[int db, int offset] => _memory.GetValueOrDefault((db, offset));
    }

    [Fact]
    public void S7_ThroughPlc4x_HandshakesReadsWrites_AndReconnectsAfterThePeerCloses()
    {
        var cpu = new FakeS7();
        using var peer = new LoopbackPeer(cpu.Serve);
        using var link = new Plc4xLink(new PlcConfig { Protocol = S7, Ip = "127.0.0.1", Port = peer.Port });
        try
        {
            link.Connect();
            Assert.Equal(0, link.ReadWord("DB1.DBW0"));
            link.WriteWord("DB1.DBW2", 222);
            Assert.Equal((ushort)222, cpu[1, 2]);
            Assert.Throws<IOException>(() => link.ReadWord("DB1.DBW2")); // 对端已断开
            Assert.False(link.IsConnected);
            link.Connect();
            Assert.Equal(222, link.ReadWord("DB1.DBW2"));
            link.WriteWords("DB1.DBW4", [7, 8, 9]);
            Assert.Equal((ushort)8, cpu[1, 6]);
            Assert.Equal(new ushort[] { 7, 8, 9 }, [link.ReadWord("DB1.DBW4"), link.ReadWord("DB1.DBW6"), link.ReadWord("DB1.DBW8")]);
        }
        catch (Exception ex) when (ex is IOException or Xunit.Sdk.XunitException)
        {
            throw new IOException("S7 报文轨迹（connected=" + link.IsConnected + "）:\n" + string.Join("\n", cpu.Trace), ex);
        }
    }
}
