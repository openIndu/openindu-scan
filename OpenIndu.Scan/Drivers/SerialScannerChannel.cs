using System.IO.Ports;
using System.Text;
using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

internal sealed class SerialScannerChannel(ScannerChannelConfig config) : IScannerChannel
{
    private readonly object _gate = new();
    private CancellationTokenSource? _lifetime;
    private Task? _loop;
    private SerialPort? _port;
    private volatile bool _connected;
    public string DeviceId => config.DeviceId;
    public string Name => config.Name;
    public bool IsConnected => _connected;
    public event EventHandler<ScanResultEventArgs>? ResultReceived;
    public event EventHandler<bool>? ConnectionChanged;

    internal static void Validate(ScannerChannelConfig config)
    {
        if (!config.SerialPortName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(config.SerialPortName.AsSpan(3), out var number) || number <= 0 ||
            config.BaudRate is < 300 or > 921600 || config.DataBits is < 5 or > 8 ||
            !Enum.TryParse<Parity>(config.Parity, true, out var parity) || !Enum.IsDefined(parity) ||
            !Enum.TryParse<StopBits>(config.StopBits, true, out var stop) || !Enum.IsDefined(stop) || stop == StopBits.None)
            throw new ArgumentException(TrF("扫码器「{0}」的串口参数无效", config.Name));
    }

    public void Start()
    {
        Validate(config);
        lock (_gate)
        {
            if (_loop is { IsCompleted: false }) return;
            _lifetime = new CancellationTokenSource();
            var token = _lifetime.Token;
            _loop = Task.Run(() => RunAsync(token));
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        var encoding = config.EncodingName.Equals("UTF8", StringComparison.OrdinalIgnoreCase) ? Encoding.UTF8 : Encoding.ASCII;
        var terminator = encoding.GetBytes(string.IsNullOrEmpty(config.Terminator) ? "\r\n" : config.Terminator);
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var port = new SerialPort(config.SerialPortName, config.BaudRate,
                    Enum.Parse<Parity>(config.Parity, true), config.DataBits, Enum.Parse<StopBits>(config.StopBits, true))
                {
                    ReadTimeout = 200, WriteTimeout = 1000,
                };
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    _port = port;
                }
                try
                {
                    port.Open();
                    token.ThrowIfCancellationRequested();
                    SetConnected(true);
                    var frames = new SerialFrameBuffer(terminator);
                    var buffer = new byte[1024];
                    while (!token.IsCancellationRequested)
                    {
                        int count;
                        try { count = port.Read(buffer, 0, buffer.Length); }
                        catch (TimeoutException) { continue; }
                        for (var i = 0; i < count; i++)
                            if (frames.Push(buffer[i]) is { } frame &&
                                ScannerResultDecoder.Decode(config, encoding, encoding.GetString(frame)) is { } result)
                                ResultReceived?.Invoke(this, result);
                    }
                }
                finally
                {
                    lock (_gate) { if (ReferenceEquals(_port, port)) _port = null; }
                    SetConnected(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested) Logger.Warn($"扫码器[{Name}]串口断开：{ex.Message}");
            }
            try { await Task.Delay(1000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public void TriggerRead()
    {
        if (!config.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase)) return;
        SerialPort? port;
        lock (_gate) port = _port;
        if (port?.IsOpen != true) return;
        var encoding = config.EncodingName.Equals("UTF8", StringComparison.OrdinalIgnoreCase) ? Encoding.UTF8 : Encoding.ASCII;
        var bytes = encoding.GetBytes(config.TriggerCommand);
        port.Write(bytes, 0, bytes.Length);
    }

    public void Stop()
    {
        CancellationTokenSource? lifetime;
        Task? loop;
        lock (_gate) { lifetime = _lifetime; loop = _loop; _lifetime = null; }
        if (lifetime == null) return;
        lifetime.Cancel();
        _ = (loop ?? Task.CompletedTask).ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
    }

    private void SetConnected(bool connected)
    {
        if (_connected == connected) return;
        _connected = connected;
        ConnectionChanged?.Invoke(this, connected);
    }

    public void Dispose() => Stop();
}

internal sealed class SerialFrameBuffer(byte[] delimiter)
{
    private readonly List<byte> _bytes = [];
    private bool _discarding;

    internal byte[]? Push(byte value)
    {
        _bytes.Add(value);
        if (_bytes.Count >= delimiter.Length &&
            _bytes.TakeLast(delimiter.Length).SequenceEqual(delimiter))
        {
            var frame = _discarding ? null : _bytes.Take(_bytes.Count - delimiter.Length).ToArray();
            _bytes.Clear();
            _discarding = false;
            return frame;
        }
        if (_bytes.Count > 4096)
        {
            _bytes.RemoveRange(0, _bytes.Count - delimiter.Length + 1);
            _discarding = true;
        }
        return null;
    }
}
