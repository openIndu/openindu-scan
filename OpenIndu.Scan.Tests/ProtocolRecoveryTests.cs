using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using OpenIndu.Scan.Engine;
using Xunit;
using static OpenIndu.Scan.Tests.TestLoopback;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 各 PLC 协议的软件回环验收:读写、拒绝无效响应、断线后重新接入。
/// 对端都是本机假 PLC,只证明软件协议栈的行为,不代表任何实机品牌已完成验收
/// (实机兼容性单独记录在 docs/scanner-compatibility.md)。
/// </summary>
public sealed class ProtocolRecoveryTests
{
    // ---------- 三菱 MC 3E ----------

    [Fact]
    public async Task Mc3E_ReconnectsAfterPeerCloses()
    {
        // 第一条连接应答一次后断开,第二条连接正常应答
        using var peer = new LoopbackPeer(async (connection, stream) =>
        {
            while (true)
            {
                var request = await ReadMcFrameAsync(stream);
                if (request[11] != 0x01 || request[12] != 0x04) continue; // 只应答字读取
                var value = connection == 0 ? (ushort)111 : (ushort)222;
                await stream.WriteAsync(new byte[] { 0xD0, 0, 0, 0xFF, 0xFF, 3, 0, 4, 0, 0, 0,
                    (byte)value, (byte)(value >> 8) });
                if (connection == 0) return;
            }
        });
        using var link = new McPlcLink("127.0.0.1", peer.Port);
        link.Connect();
        Assert.Equal(111, link.ReadWord("D100"));
        Assert.Throws<IOException>(() => link.ReadWord("D100")); // 对端已断开
        Assert.False(link.IsConnected);
        link.Connect();
        Assert.Equal(222, link.ReadWord("D100"));
    }

    // ---------- Modbus TCP ----------

    /// <summary>按请求的 MBAP 头构造响应:事务号与单元 ID 回显,长度按 PDU 重算。</summary>
    private static byte[] ModbusReply(byte[] request, params byte[] pdu) =>
        [request[0], request[1], 0, 0, 0, (byte)(pdu.Length + 1), request[6], .. pdu];

    private static byte[] ModbusReadResponse(byte[] request, ushort value) =>
        ModbusReply(request, 3, 2, (byte)(value >> 8), (byte)value);

    [Theory]
    [InlineData("transaction")]
    [InlineData("unit")]
    [InlineData("function")]
    [InlineData("truncated")]
    public void ModbusTcp_RejectsMismatchedResponseThenRecovers(string fault)
    {
        // 第一条连接回有问题的响应,第二条连接正常应答
        using var peer = new LoopbackPeer(async (connection, stream) =>
        {
            var request = await ReadModbusFrameAsync(stream);
            var response = ModbusReadResponse(request, 111);
            if (connection > 0)
            {
                await stream.WriteAsync(response);
                return;
            }
            switch (fault)
            {
                case "transaction": response[0] ^= 0xFF; break;
                case "unit": response[6] ^= 0xFF; break;
                case "function": response[7] = 4; break;
            }
            // truncated:声明还有 5 字节却只发 3 字节
            await stream.WriteAsync(fault == "truncated" ? response[..9] : response);
        });
        using var link = new ModbusTcpLink("127.0.0.1", peer.Port, 7);
        link.Connect();
        Assert.ThrowsAny<IOException>(() => link.ReadWord("H100")); // 截断时抛 EndOfStreamException(IOException 的子类)
        Assert.False(link.IsConnected);
        link.Connect();
        Assert.Equal(111, link.ReadWord("H100"));
    }

    [Fact]
    public async Task ModbusTcp_ReconnectsAfterPeerClosesAndServesBlockWrites()
    {
        var requests = new List<byte[]>();
        // 第一条连接应答一次后断开,第二条连接正常应答
        using var peer = new LoopbackPeer(async (connection, stream) =>
        {
            while (true)
            {
                var request = await ReadModbusFrameAsync(stream);
                lock (requests) requests.Add(request);
                if (connection == 0)
                {
                    await stream.WriteAsync(ModbusReadResponse(request, 111));
                    return;
                }
                var response = request[7] switch
                {
                    16 => ModbusReply(request, 16, request[8], request[9], request[10], request[11]), // 连续写:回显地址和数量
                    _ => ModbusReadResponse(request, 222),
                };
                await stream.WriteAsync(response);
            }
        });
        using var link = new ModbusTcpLink("127.0.0.1", peer.Port, 7);
        link.Connect();
        Assert.Equal(111, link.ReadWord("H100"));
        Assert.Throws<IOException>(() => link.ReadWord("H100")); // 对端已断开
        Assert.False(link.IsConnected);
        link.Connect();
        Assert.Equal(222, link.ReadWord("H100"));
        link.WriteWords("H200", [1, 2, 3]);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (requests.Count < 3 && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.Equal(3, requests.Count);
        Assert.Equal(new byte[] { 16, 0, 200, 0, 3, 6, 0, 1, 0, 2, 0, 3 }, requests[2][7..]);
    }

    // ---------- 欧姆龙 FINS/UDP ----------

    [Fact]
    public async Task FinsUdp_RejectsNonZeroEndCodeThenRecovers()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var request = await udp.ReceiveAsync(stop.Token);
                var frame = request.Buffer;
                byte[] header = [0xC0, 0, 2, 0, 1, 0, 0, 2, 0, frame[9], 1, frame[11]];
                // 第一帧回非零结束码,第二帧回正常数据
                byte[] response = i == 0 ? [.. header, 0, 3] : [.. header, 0, 0, 0, 111];
                await udp.SendAsync(response, request.RemoteEndPoint, stop.Token);
            }
        });
        using var link = new FinsUdpLink(new PlcConfig { Ip = "127.0.0.1", Port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port });
        link.Connect();
        var error = Assert.Throws<IOException>(() => link.ReadWord("D100"));
        Assert.Contains("结束码", error.Message);
        Assert.False(link.IsConnected);
        link.Connect();
        Assert.Equal(111, link.ReadWord("D100"));
        await server.WaitAsync(stop.Token);
    }

    // ---------- 西门子 S7 ----------

    /// <summary>每条 S7 连接先完成 COTP 与 S7 握手,再把后续请求交给脚本应答。</summary>
    private static LoopbackPeer S7Peer(Func<int, byte[], (byte[] Response, bool Close)> respond) => new(async (_, stream) =>
    {
        if ((await ReadTpktFrameAsync(stream))[5] != 0xE0) return;
        await stream.WriteAsync(Convert.FromHexString("0300001611D00001000100C0010AC1020100C2020102"));
        if ((await ReadTpktFrameAsync(stream))[17] != 0xF0) return;
        await stream.WriteAsync(Convert.FromHexString("0300001B02F080320300000000000800000000F0000001000101E0"));
        while (true)
        {
            var (response, close) = respond(0, await ReadTpktFrameAsync(stream));
            if (response.Length > 0) await stream.WriteAsync(response);
            if (close) return;
        }
    });

    private const string S7ReadAck111 = "0300001B02F0803203000000000002000600000401FF040010006F";
    private const string S7ReadAck222 = "0300001B02F0803203000000000002000600000401FF04001000DE";
    private const string S7WriteAck = "0300001602F0803203000000000002000100000501FF";

    [Theory]
    [InlineData("0300001402F08032030000000000010000810504")] // 报文头错误类别 0x81
    [InlineData("0300001602F08032030000000000020001000004010A")] // 数据项返回码 0x0A(对象不存在)
    public void S7_RejectsErrorResponseAndKeepsConnectionUsable(string errorResponse)
    {
        var reads = 0;
        using var peer = S7Peer((_, request) =>
        {
            if (request.Length < 18 || request[17] != 4) return (Convert.FromHexString(S7WriteAck), false);
            // 第一次读回错误响应,第二次回正常数据
            return (++reads == 1 ? Convert.FromHexString(errorResponse) : Convert.FromHexString(S7ReadAck111), false);
        });
        using var link = new S7PlcLink(new PlcConfig { Ip = "127.0.0.1", Port = peer.Port });
        link.Connect();
        Assert.ThrowsAny<Exception>(() => link.ReadWord("DB1.DBW0"));
        Assert.Equal(111, link.ReadWord("DB1.DBW0"));
    }

    [Fact]
    public void S7_ReconnectsAfterPeerCloses()
    {
        var connection = -1;
        // 第一条连接应答一次后断开,第二条连接正常应答
        using var peer = new LoopbackPeer(async (index, stream) =>
        {
            Interlocked.Exchange(ref connection, index);
            if ((await ReadTpktFrameAsync(stream))[5] != 0xE0) return;
            await stream.WriteAsync(Convert.FromHexString("0300001611D00001000100C0010AC1020100C2020102"));
            if ((await ReadTpktFrameAsync(stream))[17] != 0xF0) return;
            await stream.WriteAsync(Convert.FromHexString("0300001B02F080320300000000000800000000F0000001000101E0"));
            while (true)
            {
                var request = await ReadTpktFrameAsync(stream);
                if (request.Length < 18) continue;
                await stream.WriteAsync(Convert.FromHexString(request[17] == 5 ? S7WriteAck
                    : index == 0 ? S7ReadAck111 : S7ReadAck222));
                if (index == 0) return;
            }
        });
        using var link = new S7PlcLink(new PlcConfig { Ip = "127.0.0.1", Port = peer.Port });
        link.Connect();
        Assert.Equal(111, link.ReadWord("DB1.DBW0"));
        Assert.ThrowsAny<Exception>(() => link.ReadWord("DB1.DBW0")); // 对端已断开
        Assert.False(link.IsConnected);
        link.Connect();
        Assert.Equal(222, link.ReadWord("DB1.DBW0"));
        link.WriteWord("DB1.DBW2", 5);
        Assert.Equal(1, Volatile.Read(ref connection));
    }

    // ---------- 串口 ----------

    [Fact]
    public async Task SerialChannel_MissingPortRetriesSilentlyAndStopsCleanly()
    {
        using var channel = new SerialScannerChannel(new ScannerChannelConfig
        {
            DeviceId = "s", Name = "串口枪", Transport = "Serial", SerialPortName = "COM250",
        });
        var raised = 0;
        channel.ConnectionChanged += (_, up) => { if (up) raised++; };
        channel.Start();
        await Task.Delay(1500); // 覆盖至少一轮「打开失败 → 1 秒后重试」
        Assert.False(channel.IsConnected);
        Assert.Equal(0, raised);
        channel.Stop();
    }

    [Fact]
    public void SerialFrames_OversizedGarbageIsDiscardedAndNextBarcodeSurvives()
    {
        var reader = new SerialFrameBuffer([13, 10]);
        byte[]? frame = null;
        for (var i = 0; i < 5000; i++) frame ??= reader.Push((byte)'X');
        Assert.Null(frame);
        foreach (var b in Encoding.ASCII.GetBytes("\r\nABC123\r\n")) frame ??= reader.Push(b);
        Assert.Equal("ABC123", Encoding.ASCII.GetString(frame!));
    }

    // ---------- 监听模式推送失败的恢复 ----------

    /// <summary>推送后链路失联的假 PLC:第一次写入后读不到数据且仍自报已连接,重新连接才恢复。</summary>
    private sealed class WedgingPlc : IPlcLink
    {
        private bool _wedged;
        private int _writes;
        private ushort _result;
        public int Connects { get; private set; }
        public string Name => "wedging";
        public bool IsConnected { get; private set; }
        public void Connect() { _wedged = false; _result = 0; IsConnected = true; Connects++; }
        public void Close() => IsConnected = false;
        public void Dispose() => Close();
        public ushort ReadWord(string device)
        {
            if (_wedged) throw new IOException("链路无响应");
            var value = _result;
            _result = 0; // PLC 读走结果后把寄存器恢复为空闲
            return value;
        }
        public void WriteWord(string device, ushort value) { _result = value; _wedged = ++_writes == 1; }
    }

    private sealed class PushScanner(string id, string name) : IScannerChannel
    {
        public string DeviceId => id;
        public string Name => name;
        public bool IsConnected { get; private set; }
        public event EventHandler<ScanResultEventArgs>? ResultReceived;
        public event EventHandler<bool>? ConnectionChanged;
        public void Start() => IsConnected = true;
        public void Stop() => IsConnected = false;
        public void Dispose() => Stop();
        public void TriggerRead() { }
        public void Push(string barcode) => ResultReceived?.Invoke(this, new ScanResultEventArgs { Channel = name, Barcode = barcode });
    }

    [Fact]
    public async Task Listener_ReconnectsPlcAfterUnconfirmedDelivery()
    {
        var file = Path.Combine(Path.GetTempPath(), $"listener-recovery-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        var config = new AppConfig
        {
            ScanMode = "Listener",
            Plc = new PlcConfig
            {
                HeartbeatEnabled = false,
                WordRules = [new() { Name = "上料", RequestAddress = "D110", ResultAddress = "D111", ScannerIds = ["a"] }],
            },
            Scanners = [new() { DeviceId = "a", Name = "上料" }],
        };
        using var plc = new WedgingPlc();
        var scanner = new PushScanner("a", "上料");
        var alarm = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var engine = new ScanEngine(config, db, () => "test", _ => plc, (_, _) => scanner);
            engine.LogMessage += (_, message) =>
            {
                if (message.Contains("远端未确认")) alarm.TrySetResult();
                if (message.Contains("已推送")) delivered.TrySetResult();
            };
            engine.StartAuto();
            scanner.Push("PART-1");
            await alarm.Task.WaitAsync(TimeSpan.FromSeconds(8)); // 第一条推送未获确认
            scanner.Push("PART-2");
            await delivered.Task.WaitAsync(TimeSpan.FromSeconds(8)); // 重连后第二条正常推送
            Assert.Equal(2, plc.Connects);
            engine.StopAuto();
            Assert.Equal(2, db.CountAll());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }
}
