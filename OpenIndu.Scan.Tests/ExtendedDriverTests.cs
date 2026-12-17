using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using Xunit;
using Xunit.Sdk;

namespace OpenIndu.Scan.Tests;

public sealed class ExtendedDriverTests
{
    [Fact]
    public async Task FinsUdp_ReadWriteRejectStaleSidAndReconnect()
    {
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                var request = await peer.ReceiveAsync(timeout.Token);
                var frame = request.Buffer;
                Assert.Equal(0x82, frame[12]);
                Assert.Equal(2, frame[4]);
                Assert.Equal(1, frame[7]);
                Assert.Equal((byte)(i == 1 ? 101 : 100), frame[14]);
                Assert.Equal((byte)(i == 1 ? 2 : 1), frame[11]);
                if (i == 1) Assert.Equal(new byte[] { 0, 222 }, frame[18..]);
                byte[] header = [0xC0, 0, 2, 0, 1, 0, 0, 2, 0, (byte)(frame[9] + (i == 2 ? 1 : 0)), 1, frame[11], 0, 0];
                byte[] response = i == 1 ? header : [.. header, 0, 111];
                await peer.SendAsync(response, request.RemoteEndPoint, timeout.Token);
            }
        });
        using var link = new FinsUdpLink(new PlcConfig { Ip = "127.0.0.1", Port = ((IPEndPoint)peer.Client.LocalEndPoint!).Port });
        link.Connect();
        Assert.Equal(111, link.ReadWord("D100"));
        link.WriteWord("D101", 222);
        Assert.Throws<IOException>(() => link.ReadWord("D100"));
        Assert.False(link.IsConnected);
        link.Connect();
        Assert.Equal(111, link.ReadWord("D100"));
        await server.WaitAsync(timeout.Token);
    }

    [Fact]
    public async Task S7TcpLoopback_ConnectReadAndWriteDbWord()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var peer = Task.Run(async () =>
            {
                using var socket = await listener.AcceptTcpClientAsync(deadline.Token);
                var stream = socket.GetStream();
                async Task<byte[]> Receive()
                {
                    var header = new byte[4];
                    await stream.ReadExactlyAsync(header, deadline.Token);
                    var length = (header[2] << 8) | header[3];
                    var body = new byte[length - 4];
                    await stream.ReadExactlyAsync(body, deadline.Token);
                    return [.. header, .. body];
                }
                async Task Send(string hex)
                {
                    await stream.WriteAsync(Convert.FromHexString(hex), deadline.Token);
                }
                var cotp = await Receive();
                Assert.Equal(0xE0, cotp[5]);
                await Send("0300001611D00001000100C0010AC1020100C2020102");
                var setup = await Receive();
                Assert.Equal(0xF0, setup[17]);
                await Send("0300001B02F080320300000000000800000000F0000001000101E0");
                var read = await Receive();
                Assert.Equal(4, read[17]);
                Assert.Equal(0x84, read[27]);
                await Send("0300001B02F0803203000000000002000600000401FF040010006F");
                var write = await Receive();
                Assert.Equal(5, write[17]);
                Assert.Equal(new byte[] { 0, 222 }, write[^2..]);
                await Send("0300001602F0803203000000000002000100000501FF");
            });
            using var link = new S7PlcLink(new PlcConfig { Ip = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port });
            link.Connect();
            Assert.Equal(111, link.ReadWord("DB1.DBW0"));
            link.WriteWord("DB1.DBW2", 222);
            await peer.WaitAsync(deadline.Token);
        }
        finally { listener.Stop(); }
    }

    [Theory]
    [InlineData("Newland")]
    [InlineData("Seuic")]
    [InlineData("HIKROBOT")]
    [InlineData("SmartMore")]
    [InlineData("Cognex")]
    [InlineData("Keyence")]
    public void SerialTransport_FragmentsAndRetainsBrandSpecificParsing(string brand)
    {
        var config = new ScannerChannelConfig { Brand = brand, Transport = "Serial", SerialPortName = "COM3", NoReadString = "NO READ" };
        using var driver = ScannerDrivers.Create(config, simulation: false);
        Assert.IsType<SerialScannerChannel>(driver);
        var reader = new SerialFrameBuffer([13, 10]);
        var result = new List<ScanResultEventArgs>();
        var barcode = brand == "Cognex" ? "||[1]QUJD" : "ABC";
        foreach (var fragment in new[]{barcode+"\r", "\nNO", " READ\r\n"})
            foreach (var b in Encoding.ASCII.GetBytes(fragment))
                if (reader.Push(b) is { } frame &&
                    ScannerResultDecoder.Decode(config, Encoding.ASCII, Encoding.ASCII.GetString(frame)) is { } item)
                    result.Add(item);
        Assert.Equal(new[] { "ABC", "" }, result.Select(x => x.Barcode));
    }

    /// <summary>
    /// 连接带着半帧断开后,通道应丢弃半帧、重新连接,并把新连接上的完整帧发出来。
    /// 通道固定在断线 1 秒后重连。总预算不作为时延指标(CI 机器冷启动可能很慢),
    /// 重连时延从"通道观察到断线"起单独计算并断言。失败时附上通道日志和每一步的耗时。
    /// </summary>
    [Fact]
    public async Task ScannerReconnect_DropsPreviousConnectionPartialFrame()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var channel = new TcpScannerChannel(new ScannerChannelConfig
        {
            Ip = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port,
        });
        var trace = new StringBuilder();
        var clock = Stopwatch.StartNew();
        void Note(string text) => trace.Append($"{clock.ElapsedMilliseconds,6} ms  {text}\n");
        var record = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ResultReceived += (_, item) =>
        {
            Note($"收到结果事件: '{item.Barcode}'");
            record.TrySetResult(item.Barcode);
        };
        channel.ConnectionChanged += (_, connected) =>
        {
            if (!connected) disconnected.TrySetResult(clock.Elapsed);
        };
        void OnLogged(LogLevel level, string message, DateTime time)
        {
            if (message.Contains($"[{channel.Name}]", StringComparison.Ordinal)) Note($"[{level}] {message}");
        }
        Logger.Logged += OnLogged;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            channel.Start();
            Task<TcpClient> reconnectPending;
            using (var first = await listener.AcceptTcpClientAsync(deadline.Token))
            {
                Note("通道已连上;对端写入半帧 OLD 后断开连接");
                await first.GetStream().WriteAsync("OLD"u8.ToArray(), deadline.Token);
                // Arm the next accept before closing the first socket. This keeps the
                // reconnect handshake independent of how quickly CI schedules this test.
                reconnectPending = listener.AcceptTcpClientAsync(deadline.Token).AsTask();
            }
            var disconnectedAt = await disconnected.Task.WaitAsync(deadline.Token);
            using var second = await reconnectPending.WaitAsync(deadline.Token);
            var reconnect = clock.Elapsed - disconnectedAt;
            Note($"通道重新连上,用时 {reconnect.TotalMilliseconds} ms");
            await second.GetStream().WriteAsync("NEW\r\n"u8.ToArray(), deadline.Token);
            var result = await record.Task.WaitAsync(deadline.Token);
            Assert.True(reconnect < TimeSpan.FromSeconds(5),
                $"通道断线后应在 1 秒左右重连,实际用了 {reconnect.TotalMilliseconds} ms\n{trace}");
            Assert.True(result == "NEW",
                $"断线前的半帧不应发出,只应收到新连接上的完整帧;实际收到 '{result}'\n{trace}");
        }
        catch (Exception ex) when (ex is not XunitException)
        {
            throw new XunitException($"重连测试在 {clock.Elapsed} 处失败: {ex.GetType().Name}: {ex.Message}\n{trace}", ex);
        }
        finally
        {
            Logger.Logged -= OnLogged;
            listener.Stop();
        }
    }

}
