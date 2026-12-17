using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenIndu.Scan.Core;

namespace OpenIndu.Scan.Drivers;

public sealed class ScanResultEventArgs : EventArgs
{
    public string Channel { get; init; } = "";
    public string Barcode { get; init; } = "";
    public string RawFrame { get; init; } = "";
    public DateTime Time { get; init; } = DateTime.Now;
}

/// <summary>单个扫码枪通道抽象。</summary>
public interface IScannerChannel : IDisposable
{
    string DeviceId { get; }
    string Name { get; }
    bool IsConnected { get; }
    /// <summary>读到一帧条码结果(已去前缀/结束符)。</summary>
    event EventHandler<ScanResultEventArgs>? ResultReceived;
    /// <summary>连接状态变化,true=已连接 false=断开。</summary>
    event EventHandler<bool>? ConnectionChanged;
    void Start();        // 开始连接/监听(内部自动重连)
    void Stop();
    /// <summary>Command 模式下发读码指令;Passive 模式为空操作。</summary>
    void TriggerRead();
}

/// <summary>
/// 通用 TCP 扫码枪通道。
/// 协议细节(端口/触发指令/结束符/前缀)全部来自配置,品牌预设只填默认值,
/// 现场调试以扫码枪说明书为准,改配置不改代码。
/// </summary>
public sealed class TcpScannerChannel : IScannerChannel
{
    public string DeviceId { get; }
    public string Name { get; }
    public bool IsConnected => Volatile.Read(ref _connectedFlag) == 1;

    private readonly ScannerChannelConfig _cfg;
    private readonly Encoding _encoding;
    private int _connectedFlag;
    private volatile bool _running;
    private TcpClient? _client;
    private TcpListener? _listener;
    private Task? _loopTask;
    private CancellationTokenSource? _lifeCts;   // 通道生命周期令牌:Stop 时解除 Accept 等待
    private readonly List<byte> _rx = new();
    private readonly byte[] _terminator;

    public event EventHandler<ScanResultEventArgs>? ResultReceived;
    public event EventHandler<bool>? ConnectionChanged;

    public TcpScannerChannel(ScannerChannelConfig cfg)
    {
        _cfg = cfg;
        DeviceId = cfg.DeviceId;
        Name = cfg.Name;
        _encoding = GetEncoding(cfg.EncodingName);
        _terminator = Encoding.ASCII.GetBytes(
            cfg.Terminator.Length > 0 ? cfg.Terminator : "\r\n");
    }

    private static Encoding GetEncoding(string name)
    {
        try
        {
            return name.Equals("UTF8", StringComparison.OrdinalIgnoreCase)
                ? Encoding.UTF8 : Encoding.ASCII;
        }
        catch { return Encoding.ASCII; }
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _lifeCts = new CancellationTokenSource();
        _loopTask = Task.Run(ConnectionLoop);
    }

    public void Stop()
    {
        _running = false;
        try { _lifeCts?.Cancel(); } catch { }
        try { _client?.Close(); } catch { }
        try { _listener?.Stop(); } catch { }
        // M3:不在调用线程上 Wait 等循环退出(关 Close/Cancel 已能解除阻塞)
        _loopTask = null;
        SetConnected(false);
    }

    private async Task ConnectionLoop()
    {
        while (_running)
        {
            try
            {
                if (_cfg.Role.Equals("TcpServer", StringComparison.OrdinalIgnoreCase))
                {
                    await ServerLoop();
                }
                else
                {
                    await ClientLoop();
                }
            }
            catch (Exception ex)
            {
                if (_running)
                    Logger.Error($"扫码枪[{Name}] 连接异常", ex);
            }
            SetConnected(false);
            if (!_running) break;
            try { await Task.Delay(1000, _lifeCts?.Token ?? CancellationToken.None); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ClientLoop()
    {
        Logger.Info($"扫码枪[{Name}] 正在连接 {_cfg.Ip}:{_cfg.Port} ...");
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifeCts?.Token ?? CancellationToken.None);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        await client.ConnectAsync(_cfg.Ip, _cfg.Port, cts.Token);
        client.ReceiveTimeout = 5000;
        client.SendTimeout = 3000; // M3:扫码枪半死(零窗口)时写操作不能无限期挂起
        _client = client;
        SetConnected(true);
        Logger.Ok($"扫码枪[{Name}] 已连接 {_cfg.Ip}:{_cfg.Port}");
        await ReadLoop(client);
    }

    private async Task ServerLoop()
    {
        var listener = new TcpListener(IPAddress.Any, _cfg.Port);
        _listener = listener;
        listener.Start();
        // C9:赋值后复查 _running,堵住「Stop 恰落在检查后、赋值前」的竞态窗口
        if (!_running)
        {
            try { listener.Stop(); } catch { }
            if (_listener == listener) _listener = null;
            return;
        }
        Logger.Info($"扫码枪[{Name}] 监听端口 {_cfg.Port},等待扫码枪接入...");
        try
        {
            using var client = await listener.AcceptTcpClientAsync(_lifeCts?.Token ?? CancellationToken.None);
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 3000;
            _client = client;
            SetConnected(true);
            Logger.Ok($"扫码枪[{Name}] 已接入 {((IPEndPoint)client.Client.RemoteEndPoint!).Address}");
            await ReadLoop(client);
        }
        catch (OperationCanceledException)
        {
            // Stop 打断 Accept,正常退出
        }
        finally
        {
            try { listener.Stop(); } catch { }
            if (_listener == listener) _listener = null;
        }
    }

    private async Task ReadLoop(TcpClient client)
    {
        var stream = client.GetStream();
        var buf = new byte[4096];
        var lifetime = _lifeCts?.Token ?? CancellationToken.None;
        Task<int>? pendingRead = null;
        while (_running && client.Connected)
        {
            int n;
            try
            {
                // Keep one socket read pending. Cancelling NetworkStream.ReadAsync as an
                // idle timer can reset the TCP connection on Windows.
                pendingRead ??= stream.ReadAsync(buf.AsMemory(), lifetime).AsTask();
                var idle = Task.Delay(300, lifetime);
                var completed = await Task.WhenAny(pendingRead, idle);
                if (completed != pendingRead)
                {
                    await idle; // throws only when Stop cancels the channel lifetime
                    FlushIdleFrame();
                    continue;
                }
                n = await pendingRead;
                pendingRead = null;
            }
            catch (OperationCanceledException)
            {
                if (!_running) break;
                continue;
            }
            catch (IOException)
            {
                break; // peer disconnected, reconnect in the outer loop
            }
            if (n <= 0) break;
            List<string> frames;
            lock (_rx)
            {
                for (var i = 0; i < n; i++) _rx.Add(buf[i]);
                if (_rx.Count > 4096)
                {
                    // C12:不再静默清空——先留痕再丢,现场能据此定位结束符错配
                    Logger.Warn($"扫码枪[{Name}] 缓冲超过 4096 字节仍未找到结束符,丢弃 {_rx.Count} 字节——请检查结束符/前缀配置");
                    _rx.Clear();
                }
                frames = ExtractFramesLocked();
            }
            foreach (var f in frames) Dispatch(f);
        }
        SetConnected(false);
        lock (_rx) _rx.Clear();
        Logger.Warn($"扫码枪[{Name}] 连接断开");

        void FlushIdleFrame()
        {
            List<string>? flushed = null;
            lock (_rx)
            {
                if (_rx.Count > 0)
                {
                    flushed = new List<string> { _encoding.GetString(_rx.ToArray()) };
                    _rx.Clear();
                }
            }
            if (flushed == null) return;
            if (_cfg.Brand.Equals("Cognex", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Warn($"扫码枪[{Name}] 未收到完整结束符，丢弃不完整帧；请检查结果结束符");
                return;
            }
            Logger.Warn($"扫码枪[{Name}] 300ms 无新数据且未找到结束符,残留缓冲按一帧发出——若条码异常,请检查结束符/前缀配置");
            foreach (var frame in flushed) Dispatch(frame);
        }
    }

    /// <summary>按结束符切帧,取走完整帧;不完整部分留在缓冲。</summary>
    private List<string> ExtractFramesLocked()
    {
        var frames = new List<string>();
        while (true)
        {
            var idx = IndexOfTerminator();
            if (idx < 0) break;
            var bytes = _rx.GetRange(0, idx).ToArray();
            _rx.RemoveRange(0, idx + _terminator.Length);
            frames.Add(_encoding.GetString(bytes));
        }
        return frames;
    }

    private int IndexOfTerminator()
    {
        for (var i = 0; i + _terminator.Length <= _rx.Count; i++)
        {
            var ok = true;
            for (var j = 0; j < _terminator.Length; j++)
            {
                if (_rx[i + j] != _terminator[j]) { ok = false; break; }
            }
            if (ok) return i;
        }
        return -1;
    }

    private void Dispatch(string raw)
    {
        if (ScannerResultDecoder.Decode(_cfg, _encoding, raw) is { } result)
            ResultReceived?.Invoke(this, result);
    }

    public void TriggerRead()
    {
        if (!_cfg.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase)) return;
        if (!IsConnected)
        {
            Logger.Warn($"扫码枪[{Name}] 指令触发失败:未连接");
            return;
        }
        try
        {
            lock (_rx) _rx.Clear(); // 丢弃触发前残留半帧
            var cmd = _cfg.TriggerCommand.Length > 0 ? _cfg.TriggerCommand : "\r\n";
            var bytes = Encoding.ASCII.GetBytes(cmd);
            _client!.GetStream().Write(bytes, 0, bytes.Length);
            Logger.Info($"扫码枪[{Name}] 已发读码指令");
        }
        catch (Exception ex)
        {
            Logger.Error($"扫码枪[{Name}] 发送读码指令失败", ex);
        }
    }

    private void SetConnected(bool up)
    {
        var old = Interlocked.Exchange(ref _connectedFlag, up ? 1 : 0);
        if (old != (up ? 1 : 0))
            ConnectionChanged?.Invoke(this, up);
    }

    public void Dispose() => Stop();
}

/// <summary>模拟扫码枪:收到触发后延时回一个条码,用于无硬件联调。</summary>
public sealed class SimScannerChannel : IScannerChannel
{
    public string DeviceId { get; }
    public string Name { get; }
    public bool IsConnected => _running;
    private bool _running;
    private int _seq;

    public event EventHandler<ScanResultEventArgs>? ResultReceived;
    public event EventHandler<bool>? ConnectionChanged;

    public SimScannerChannel(string name = "模拟扫码枪", string? deviceId = null)
    {
        Name = name;
        DeviceId = deviceId ?? name;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        ConnectionChanged?.Invoke(this, true);
        Logger.Ok($"扫码枪[{Name}] 模拟通道已启动");
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        ConnectionChanged?.Invoke(this, false);
    }

    public void TriggerRead()
    {
        if (!_running) return;
        var seq = Interlocked.Increment(ref _seq);
        Task.Run(async () =>
        {
            await Task.Delay(300);
            var barcode = $"SIM{seq:D6}";
            ResultReceived?.Invoke(this, new ScanResultEventArgs { Channel = Name, Barcode = barcode });
        });
    }

    public void Dispose() => Stop();
}

/// <summary>品牌预设:只提供常见默认值,现场以说明书为准调整。</summary>
public static class ScannerPresets
{
    /// <summary>按品牌/型号填默认端口、触发指令、结束符。</summary>
    public static void Apply(ScannerChannelConfig cfg, string brand, string model)
    {
        cfg.Brand = brand;
        cfg.Model = model;
        var m = model.ToUpperInvariant();
        if (brand.Equals("Keyence", StringComparison.OrdinalIgnoreCase))
        {
            // 基恩士 SR 系列:以太网自动模式下硬触发后推送结果;端口/格式以说明书为准
            cfg.Port = 9004;
            cfg.Mode = "Passive";
            cfg.Terminator = AppConfig.Unescape("\\r\\n");
            cfg.TriggerCommand = "";
            cfg.EncodingName = "ASCII";
        }
        else if (brand.Equals("Cognex", StringComparison.OrdinalIgnoreCase))
        {
            // 康耐视 DataMan:DMCC 指令走 TCP 23;TRIGGER ON 启动读码,结果自动回传
            cfg.Port = 23;
            cfg.Mode = "Command";
            cfg.TriggerCommand = AppConfig.Unescape("||>TRIGGER ON\\r\\n");
            cfg.Terminator = AppConfig.Unescape("\\r\\n");
            cfg.EncodingName = "ASCII";
        }
        else
        {
            cfg.Port = 9004;
            cfg.Mode = "Passive";
        }
    }
}
