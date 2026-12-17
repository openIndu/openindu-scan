using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using OpenIndu.Scan.Engine;
using Xunit;

namespace OpenIndu.Scan.Tests;

public sealed class PlcWordRuleTests
{
    [Fact]
    public async Task TwoStations_RouteOnlyBoundScannerAndHoldResultUntilReset()
    {
        var file = Path.Combine(Path.GetTempPath(), $"openindu-word-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        using var plc = new MemoryPlc();
        var a = new TestScanner("a", "上料", "PART-1");
        var b = new TestScanner("b", "下料", "");
        var config = Config();
        try
        {
            using var engine = new ScanEngine(config, db, () => "test", _ => plc, (scanner, _) => scanner.DeviceId == "a" ? a : b);
            engine.StartAuto();
            // Wait for the engine to observe the initial idle request and result.
            await Until(() => plc.Reads.GetValueOrDefault("D111") >= 2);
            plc.Set("D110", 111);
            await Until(() => plc.Value("D111") == 222);
            Assert.Equal(1, a.Triggers);
            Assert.Equal(0, b.Triggers);
            await Task.Delay(110);
            Assert.Equal(1, a.Triggers);
            Assert.Equal(222, plc.Value("D111"));

            plc.Set("D112", 111);
            await Until(() => plc.Value("D113") == 333);
            Assert.Equal(1, b.Triggers);
            Assert.Equal(2, db.CountAll());

            plc.Set("D110", 0);
            await Until(() => plc.Value("D111") == 0);
            plc.Set("D110", 111);
            await Until(() => plc.Value("D111") == 222);
            Assert.Equal(2, a.Triggers);
            Assert.Equal(3, db.CountAll());
            engine.StopAuto();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public async Task SimulatedWordRules_AlternateStationsWithoutIo()
    {
        var file = Path.Combine(Path.GetTempPath(), $"openindu-word-sim-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        var config = Config();
        config.SimAutoTrigger = true;
        config.SimTriggerIntervalMs = 500;
        try
        {
            using var engine = new ScanEngine(config, db, () => "test");
            var responses = new ConcurrentQueue<string>();
            engine.LogMessage += (_, message) =>
            {
                if (message.Contains("已回写")) responses.Enqueue(message);
            };
            engine.StartAuto();
            await Until(() => responses.Any(x => x.Contains("D111=222")) && responses.Any(x => x.Contains("D113=222")));
            engine.StopAuto();
            var rows = db.QueryAllRecords(DateTime.Today, DateTime.Today, "", "");
            Assert.Contains(rows, row => row.DeviceId == "a" && row.Result == "OK");
            Assert.Contains(rows, row => row.DeviceId == "b" && row.Result == "OK");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Listener_PersistsWhilePlcIsWaitingAndAlarmsWhenUnconfirmed()
    {
        var file = Path.Combine(Path.GetTempPath(), $"listener-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        var cfg = Config();
        cfg.ScanMode = "Listener";
        cfg.Plc.WordRules[0].BarcodeAddress = "D200";
        cfg.Plc.WordRules[0].BarcodeWords = 4;
        using var plc = new MemoryPlc();
        var a = new TestScanner("a", "上料", "PART-1");
        var b = new TestScanner("b", "下料", "PART-2");
        var alarm = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var engine = new ScanEngine(cfg, db, () => "test", _ => plc, (scanner, _) => scanner.DeviceId == "a" ? a : b);
            engine.LogMessage += (level, message) =>
            {
                if (level == LogLevel.Error && message.Contains("远端未确认")) alarm.TrySetResult();
            };
            engine.StartAuto();
            a.Emit();
            await Until(() => plc.Value("D111") == 222);
            Assert.Equal(new ushort[] { 0x5041, 0x5254, 0x2D31, 0 }, plc.BarcodeWords);
            b.Emit();
            await Until(() => db.CountAll() == 2);
            Assert.Equal(0, a.Triggers);
            Assert.Equal(0, b.Triggers);
            await alarm.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await Until(() => plc.Value("D113") == 222);
            plc.Set("D113", 0);
            engine.StopAuto();
            Assert.Equal(2, db.CountAll());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void Validation_RejectsAddressAliasesAndHeartbeatConflict()
    {
        var config = Config();
        config.Plc.HeartbeatEnabled = true;
        config.Plc.HeartbeatDevice = "d0110";
        Assert.Throws<ArgumentException>(() => PlcLinks.Validate(config));
        config.Plc.HeartbeatEnabled = false;
        config.Plc.WordRules[1].ResultAddress = "x20";
        Assert.Throws<ArgumentException>(() => PlcLinks.Validate(config));
    }

    [Fact]
    public void ConfigurationClone_PreservesRulesAndLegacyDefaults()
    {
        var config = Config();
        config.Plc.Protocol = "ModbusTcp";
        config.Plc.UnitId = 9;
        config.Plc.WordRules[0].RequestAddress = "H110";
        var copy = config.Clone();
        Assert.Equal("ModbusTcp", copy.Plc.Protocol);
        Assert.Equal(9, copy.Plc.UnitId);
        Assert.Equal("H110", copy.Plc.WordRules[0].RequestAddress);
        Assert.Equal("a", Assert.Single(copy.Plc.WordRules[0].ScannerIds));
        Assert.Equal("Mc3E", new AppConfig().Plc.Protocol);
        Assert.Equal("zh-CN", new AppConfig().Language);
    }

    [Fact]
    public async Task ModbusLoopback_ValidatedReadAndWrite()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(deadline.Token);
                var stream = client.GetStream();
                var request = new byte[12];
                await stream.ReadExactlyAsync(request, deadline.Token);
                Assert.Equal(new byte[] {0, 0, 0, 6, 7, 3, 0, 100, 0, 1}, request[2..]);
                var response = new byte[] { request[0], request[1], 0, 0, 0, 5, 7, 3, 2, 0, 111 };
                await stream.WriteAsync(response.AsMemory(0, 4), deadline.Token);
                await stream.WriteAsync(response.AsMemory(4), deadline.Token);
                await stream.ReadExactlyAsync(request, deadline.Token);
                Assert.Equal(new byte[] {0, 0, 0, 6, 7, 6, 0, 101, 0, 222}, request[2..]);
                await stream.WriteAsync(request, deadline.Token);
                await stream.ReadExactlyAsync(request, deadline.Token);
                await stream.WriteAsync(new byte[] { request[0], request[1], 0, 0, 0, 3, 7, 0x83, 2 }, deadline.Token);
            });
            using var link = new ModbusTcpLink("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, 7);
            link.Connect();
            Assert.Equal(111, link.ReadWord("H100"));
            link.WriteWord("H101", 222);
            Assert.Throws<IOException>(() => link.ReadWord("H100"));
            await server.WaitAsync(deadline.Token);
        }
        finally { listener.Stop(); }
    }

    private static AppConfig Config() => new()
    {
        SimAutoTrigger = false,
        Plc = new PlcConfig
        {
            PollIntervalMs = 20, HeartbeatEnabled = false,
            WordRules = [
                new() { Name = "上料", RequestAddress = "D110", ResultAddress = "D111", ScannerIds = ["a"] },
                new() { Name = "下料", RequestAddress = "D112", ResultAddress = "D113", ScannerIds = ["b"] },
            ],
        },
        Scanners = [new() { DeviceId = "a", Name = "上料" }, new() { DeviceId = "b", Name = "下料" }],
    };

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private sealed class MemoryPlc : IPlcLink
    {
        private readonly ConcurrentDictionary<string, ushort> _values = new();
        public ConcurrentDictionary<string, int> Reads { get; } = new();
        public string Name => "fixture";
        public bool IsConnected { get; private set; }
        public void Connect() => IsConnected = true;
        public void Close() => IsConnected = false;
        public void Dispose() => Close();
        public ushort Value(string address) => _values.GetValueOrDefault(address);
        public void Set(string address, ushort value) => _values[address] = value;
        public ushort ReadWord(string device)
        {
            Reads.AddOrUpdate(device, 1, (_, count) => count + 1);
            return Value(device);
        }
        public void WriteWord(string device, ushort value) => Set(device, value);
        public ushort[]? BarcodeWords { get; private set; }
        public void WriteWords(string device, ushort[] values) => BarcodeWords = values;
    }

    private sealed class TestScanner(string id, string name, string barcode) : IScannerChannel
    {
        private int _triggers;
        public int Triggers => Volatile.Read(ref _triggers);
        public string DeviceId => id;
        public string Name => name;
        public bool IsConnected { get; private set; }
        public event EventHandler<ScanResultEventArgs>? ResultReceived;
        public event EventHandler<bool>? ConnectionChanged;

        public void Start() { IsConnected = true; ConnectionChanged?.Invoke(this, true); }
        public void Stop() { IsConnected = false; ConnectionChanged?.Invoke(this, false); }
        public void Dispose() => Stop();
        public void TriggerRead()
        {
            Interlocked.Increment(ref _triggers);
            Emit();
        }
        public void Emit() => ResultReceived?.Invoke(this, new ScanResultEventArgs { Channel = name, Barcode = barcode });
    }
}
