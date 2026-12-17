using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using Xunit;

namespace OpenIndu.Scan.Tests;

/// <summary>TCP 扫码枪通道收发回环测试(软件连枪/枪连软件两种角色)。</summary>
public class TcpScannerChannelTests
{
    [Theory]
    [InlineData("Keyence", "SR-1000")]
    [InlineData("Cognex", "DM262X")]
    [InlineData("Generic", "其他")]
    public void RegisteredDrivers_ExposeModelsAndCreateChannels(string brand, string model)
    {
        var config = new ScannerChannelConfig { Name = "scanner", Brand = brand, Model = model };
        var driver = ScannerDrivers.Resolve(brand);
        Assert.Contains(model, driver.Models);
        driver.ApplyDefaults(config);
        using var actual = ScannerDrivers.Create(config, false);
        using var simulated = ScannerDrivers.Create(config, true);
        Assert.IsType<TcpScannerChannel>(actual);
        Assert.IsType<SimScannerChannel>(simulated);
        Assert.Equal("scanner", actual.Name);
    }

    [Fact]
    public void UnknownDriver_IsRejectedRatherThanSilentlyUsingTcp()
    {
        Assert.Throws<ArgumentException>(() => ScannerDrivers.Create(new ScannerChannelConfig { Brand = "Unknown" }, false));
    }

    [Theory]
    [InlineData("||[0]\r\n||[1]QUJDMTIz\r\n", "ABC123")]
    [InlineData("||[101]\r\n||[1]Tk9SRUFE\r\n", "")]
    [InlineData("NOREAD\r\n", "")]
    public async Task Cognex_ResponseAndNoRead_AreSeparated(string response, string expected)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var cfg = Cfg("TcpClient", ((IPEndPoint)listener.LocalEndpoint).Port, "Command");
            ScannerPresets.Apply(cfg, "Cognex", "DM262X");
            cfg.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            cfg.NoReadString = "NOREAD";
            using var channel = new TcpScannerChannel(cfg);
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.ResultReceived += (_, e) => received.TrySetResult(e.Barcode);
            channel.Start();
            using var peer = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 50 && !channel.IsConnected; i++) await Task.Delay(20);
            channel.TriggerRead();
            var buffer = new byte[64];
            var count = await peer.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("||>TRIGGER ON\r\n", Encoding.ASCII.GetString(buffer, 0, count));
            await peer.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response));
            Assert.Equal(expected, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { listener.Stop(); }
    }

    private static ScannerChannelConfig Cfg(string role, int port, string mode) => new()
    {
        Name = "测试枪",
        Brand = "Keyence",
        Model = "SR-1000",
        Enabled = true,
        Role = role,
        Ip = "127.0.0.1",
        Port = port,
        Mode = mode,
        TriggerCommand = "R\r",
        Terminator = "\r\n",
        ResultPrefix = "",
        EncodingName = "ASCII",
        TimeoutMs = 2000,
    };

    /// <summary>软件作为 TcpClient 连"扫码枪"(本地假枪),指令触发后收结果。</summary>
    [Fact]
    public async Task ClientRole_CommandTrigger_ReceivesResult()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cfg = Cfg("TcpClient", port, "Command");
        using var channel = new TcpScannerChannel(cfg);
        channel.ResultReceived += (_, e) => done.TrySetResult(e.Barcode);

        var fakeGun = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buf = new byte[64];
            var n = await stream.ReadAsync(buf, 0, buf.Length); // 等触发指令
            Assert.Equal("R\r", Encoding.ASCII.GetString(buf, 0, n));
            await Task.Delay(100);
            var data = Encoding.ASCII.GetBytes("F0GRG008\r\n");
            await stream.WriteAsync(data, 0, data.Length);
        });

        channel.Start();
        for (var i = 0; i < 50 && !channel.IsConnected; i++)
            await Task.Delay(100);
        Assert.True(channel.IsConnected, "通道应已连接到假扫码枪");
        channel.TriggerRead();

        var winner = await Task.WhenAny(done.Task, Task.Delay(8000));
        Assert.Same(done.Task, winner);
        Assert.Equal("F0GRG008", done.Task.Result);
        await fakeGun;
        listener.Stop();
    }

    /// <summary>软件作为 TcpServer 监听,扫码枪连入并推送结果(被动模式)。</summary>
    [Fact]
    public async Task ServerRole_Passive_ReceivesResult()
    {
        // 先占一个端口再释放,拿到空闲端口
        int port;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cfg = Cfg("TcpServer", port, "Passive");
        using var channel = new TcpScannerChannel(cfg);
        channel.ResultReceived += (_, e) => done.TrySetResult(e.Barcode);
        channel.Start();

        // 等监听就绪
        await Task.Delay(300);
        using var gun = new TcpClient();
        await gun.ConnectAsync(IPAddress.Loopback, port);
        var data = Encoding.ASCII.GetBytes("ABC123\r\n");
        await gun.GetStream().WriteAsync(data, 0, data.Length);

        var winner = await Task.WhenAny(done.Task, Task.Delay(8000));
        Assert.Same(done.Task, winner);
        Assert.Equal("ABC123", done.Task.Result);
    }

    /// <summary>结果前缀剔除:状态帧前缀被剥掉,只剩条码。</summary>
    [Fact]
    public async Task ResultPrefix_IsStripped()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cfg = Cfg("TcpClient", port, "Passive");
        cfg.ResultPrefix = "S01,";
        using var channel = new TcpScannerChannel(cfg);
        channel.ResultReceived += (_, e) => done.TrySetResult(e.Barcode);

        var fakeGun = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await Task.Delay(100);
            var data = Encoding.ASCII.GetBytes("S01,XYZ789\r\n");
            await client.GetStream().WriteAsync(data, 0, data.Length);
        });

        channel.Start();
        var winner = await Task.WhenAny(done.Task, Task.Delay(8000));
        Assert.Same(done.Task, winner);
        Assert.Equal("XYZ789", done.Task.Result);
        await fakeGun;
        listener.Stop();
    }

    /// <summary>模拟扫码枪:触发后返回 SIM 条码。</summary>
    [Fact]
    public async Task SimScanner_ReturnsBarcodeOnTrigger()
    {
        using var scanner = new SimScannerChannel("模拟枪");
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        scanner.ResultReceived += (_, e) => done.TrySetResult(e.Barcode);
        scanner.Start();
        Assert.True(scanner.IsConnected);
        scanner.TriggerRead();
        var winner = await Task.WhenAny(done.Task, Task.Delay(5000));
        Assert.Same(done.Task, winner);
        Assert.StartsWith("SIM", done.Task.Result);
        scanner.Stop();
        Assert.False(scanner.IsConnected);
    }

    /// <summary>C12:结束符配置与实际不符时,静默 300ms 后残留缓冲按一帧发出。</summary>
    [Fact]
    public async Task IdleTimeout_FlushesFrameWithoutTerminator()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cfg = Cfg("TcpClient", port, "Passive"); // 结束符仍配置为 \r\n
        using var channel = new TcpScannerChannel(cfg);
        channel.ResultReceived += (_, e) => done.TrySetResult(e.Barcode);

        var fakeGun = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await Task.Delay(100);
            var data = Encoding.ASCII.GetBytes("NOTERM123"); // 不发结束符
            await client.GetStream().WriteAsync(data, 0, data.Length);
            await Task.Delay(3000); // 之后保持静默
        });

        channel.Start();
        var winner = await Task.WhenAny(done.Task, Task.Delay(8000));
        Assert.Same(done.Task, winner);
        Assert.Equal("NOTERM123", done.Task.Result);
        await fakeGun;
        listener.Stop();
    }

    /// <summary>C12:缓冲超限不再静默清空,先留 Warn 日志。</summary>
    [Fact]
    public async Task BufferOverflow_WithoutTerminator_LogsWarning()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var warnSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLog(OpenIndu.Scan.Core.LogLevel lv, string msg, DateTime t)
        {
            if (lv == OpenIndu.Scan.Core.LogLevel.Warn && msg.Contains("缓冲超过"))
                warnSeen.TrySetResult(true);
        }
        OpenIndu.Scan.Core.Logger.Logged += OnLog;
        try
        {
            var cfg = Cfg("TcpClient", port, "Passive");
            using var channel = new TcpScannerChannel(cfg);
            var fakeGun = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                await Task.Delay(100);
                var data = Encoding.ASCII.GetBytes(new string('A', 5000)); // 无结束符超限
                await client.GetStream().WriteAsync(data, 0, data.Length);
                await Task.Delay(3000);
            });
            channel.Start();
            var winner = await Task.WhenAny(warnSeen.Task, Task.Delay(8000));
            Assert.Same(warnSeen.Task, winner);
            await fakeGun;
        }
        finally
        {
            OpenIndu.Scan.Core.Logger.Logged -= OnLog;
            listener.Stop();
        }
    }

    [Fact]
    public void Presets_FillDefaults()
    {
        var k = new ScannerChannelConfig();
        ScannerPresets.Apply(k, "Keyence", "SR-X100");
        Assert.Equal(9004, k.Port);
        Assert.Equal("Passive", k.Mode);
        Assert.Equal("\r\n", k.Terminator);

        var c = new ScannerChannelConfig();
        ScannerPresets.Apply(c, "Cognex", "DM262X");
        Assert.Equal(23, c.Port);
        Assert.Equal("Command", c.Mode);
        Assert.Equal("||>TRIGGER ON\r\n", c.TriggerCommand);
    }
}
