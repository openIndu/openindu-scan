using System.Text;
using Keyence.AutoID.SDK;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;

namespace OpenIndu.Scan.Plugins.Keyence;

public sealed class KeyenceScannerSdkPlugin : IScannerSdkPlugin
{
    public string PluginId => "keyence.sr.sdk-8.71";
    public string DisplayName => "KEYENCE SR SDK 8.71";
    public string Brand => "Keyence";
    public int ApiMajorVersion => ScannerSdkPlugins.ApiMajorVersion;
    public IReadOnlyList<string> Models { get; } = ["SR-X100", "SR-1000"];

    public void ApplyDefaults(ScannerChannelConfig config)
    {
        ScannerPresets.Apply(config, Brand, config.Model);
        config.Transport = "Sdk";
        config.Mode = "Command";
        config.TriggerCommand = "LON";
        config.Port = 9004;
        config.EncodingName = "ASCII";
    }

    public IScannerChannel CreateChannel(ScannerChannelConfig config) => new KeyenceScannerSdkChannel(config);
}

internal sealed class KeyenceScannerSdkChannel : IScannerChannel
{
    private readonly ScannerChannelConfig _config;
    private readonly Encoding _encoding;
    private readonly object _gate = new();
    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private ReaderAccessor? _reader;
    private volatile bool _connected;

    public KeyenceScannerSdkChannel(ScannerChannelConfig config)
    {
        if (!System.Net.IPAddress.TryParse(config.Ip, out _) || config.Port is < 1 or > 65535)
            throw new ArgumentException($"扫码器「{config.Name}」的 KEYENCE IP/端口无效");
        _config = config;
        _encoding = config.EncodingName.Equals("UTF8", StringComparison.OrdinalIgnoreCase)
            ? Encoding.UTF8 : Encoding.ASCII;
    }

    public string DeviceId => _config.DeviceId;
    public string Name => _config.Name;
    public bool IsConnected => _connected;
    public event EventHandler<ScanResultEventArgs>? ResultReceived;
    public event EventHandler<bool>? ConnectionChanged;

    public void Start()
    {
        lock (_gate)
        {
            if (_worker is { IsCompleted: false }) return;
            _lifetime?.Dispose();
            _lifetime = new CancellationTokenSource();
            var token = _lifetime.Token;
            _worker = Task.Run(() => ConnectLoopAsync(token));
        }
    }

    private async Task ConnectLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ReaderAccessor? reader = null;
            try
            {
                reader = new ReaderAccessor
                {
                    IpAddress = _config.Ip,
                    DataPort = _config.Port,
                    CommandPort = _config.Port,
                };
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    _reader = reader;
                }

                var connected = reader.Connect(data => Receive(data, token));
                if (!connected)
                {
                    var error = reader.LastErrorInfo.ToString();
                    Logger.Warn($"扫码器[{Name}] KEYENCE SDK 连接失败：{error}");
                    throw new IOException($"KEYENCE SDK connect returned false: {error}");
                }

                SetConnected(true);
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Logger.Error($"扫码器[{Name}] KEYENCE SDK 通道异常", ex);
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_reader, reader)) _reader = null;
                }
                try { reader?.Disconnect(); } catch { }
                reader?.Dispose();
                SetConnected(false);
            }

            if (!token.IsCancellationRequested)
            {
                try { await Task.Delay(1000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private void Receive(byte[] data, CancellationToken token)
    {
        if (token.IsCancellationRequested || data.Length == 0) return;
        try
        {
            var raw = _encoding.GetString(data);
            var result = DecodeResult(_config, raw);
            if (result != null) ResultReceived?.Invoke(this, result);
        }
        catch (Exception ex)
        {
            Logger.Error($"扫码器[{Name}] KEYENCE SDK 结果解析失败", ex);
        }
    }

    public void TriggerRead()
    {
        if (!_config.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase)) return;
        ReaderAccessor? reader;
        lock (_gate) reader = _reader;
        if (!_connected || reader == null)
        {
            Logger.Warn($"扫码器[{Name}] KEYENCE SDK 指令触发失败：未连接");
            return;
        }

        var command = string.IsNullOrWhiteSpace(_config.TriggerCommand) ||
                      _config.TriggerCommand.Trim() is "\\r\\n" or "\r\n"
            ? "LON"
            : _config.TriggerCommand.Trim().TrimEnd('\r', '\n');
        _ = Task.Run(() =>
        {
            try
            {
                var response = reader.ExecCommand(command);
                if (string.IsNullOrWhiteSpace(response))
                    Logger.Warn($"扫码器[{Name}] KEYENCE SDK 触发命令未返回响应");
                else
                    Logger.Info($"扫码器[{Name}] KEYENCE SDK 已发送触发命令");
            }
            catch (Exception ex)
            {
                Logger.Error($"扫码器[{Name}] KEYENCE SDK 触发失败", ex);
            }
        });
    }

    public void Stop()
    {
        CancellationTokenSource? lifetime;
        ReaderAccessor? reader;
        lock (_gate)
        {
            lifetime = _lifetime;
            _lifetime = null;
            reader = _reader;
        }
        if (lifetime == null) return;
        lifetime.Cancel();
        try { reader?.Disconnect(); } catch (Exception ex) { Logger.Warn($"扫码器[{Name}] KEYENCE SDK 断开时返回：{ex.Message}"); }
        _ = (_worker ?? Task.CompletedTask).ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        SetConnected(false);
    }

    private void SetConnected(bool connected)
    {
        if (_connected == connected) return;
        _connected = connected;
        ConnectionChanged?.Invoke(this, connected);
    }

    private static ScanResultEventArgs? DecodeResult(ScannerChannelConfig config, string raw)
    {
        var code = raw.Trim('\r', '\n', '\0', ' ');
        if (config.ResultPrefix.Length > 0 && code.StartsWith(config.ResultPrefix, StringComparison.Ordinal))
            code = code[config.ResultPrefix.Length..].Trim('\r', '\n', '\0', ' ');
        if (code.Length == 0) return null;
        if (config.NoReadString.Length > 0 && code.Equals(config.NoReadString, StringComparison.Ordinal))
            code = "";
        return new ScanResultEventArgs { Channel = config.Name, Barcode = code, RawFrame = raw };
    }

    public void Dispose() => Stop();
}
