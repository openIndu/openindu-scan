using System.Net;
using Cognex.DataMan.SDK;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;

namespace OpenIndu.Scan.Plugins.Cognex;

public sealed class CognexScannerSdkPlugin : IScannerSdkPlugin
{
    public string PluginId => "cognex.dataman.sdk-5.6";
    public string DisplayName => "Cognex DataMan SDK 5.6";
    public string Brand => "Cognex";
    public int ApiMajorVersion => ScannerSdkPlugins.ApiMajorVersion;
    public IReadOnlyList<string> Models { get; } = ["DM262", "DM262X", "DM280"];

    public void ApplyDefaults(ScannerChannelConfig config)
    {
        ScannerPresets.Apply(config, Brand, config.Model);
        config.Transport = "Sdk";
        config.Mode = "Command";
        config.TriggerCommand = "TRIGGER ON";
        config.Port = 23;
        config.EncodingName = "ASCII";
    }

    public IScannerChannel CreateChannel(ScannerChannelConfig config) => new CognexScannerSdkChannel(config);
}

internal sealed class CognexScannerSdkChannel : IScannerChannel
{
    private readonly ScannerChannelConfig _config;
    private readonly object _gate = new();
    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private DataManSystem? _system;
    private TaskCompletionSource? _disconnected;
    private volatile bool _connected;

    public CognexScannerSdkChannel(ScannerChannelConfig config)
    {
        if (!IPAddress.TryParse(config.Ip, out _) || config.Port is < 1 or > 65535)
            throw new ArgumentException($"扫码器「{config.Name}」的 Cognex IP/端口无效");
        _config = config;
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
            DataManSystem? system = null;
            try
            {
                var connector = new EthSystemConnector(IPAddress.Parse(_config.Ip), _config.Port);
                system = new DataManSystem(connector);
                system.SetResultTypes(ResultTypes.ReadString);
                var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                system.ReadStringArrived += OnReadStringArrived;
                system.SystemDisconnected += (_, _) =>
                {
                    disconnected.TrySetResult();
                    SetConnected(false);
                };

                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    _system = system;
                    _disconnected = disconnected;
                }

                system.Connect();
                SetConnected(system.State == ConnectionState.Connected);
                if (!_connected)
                    throw new IOException($"DataMan SDK connection state is {system.State}");

                var ended = await Task.WhenAny(
                    Task.Delay(Timeout.Infinite, token), disconnected.Task).ConfigureAwait(false);
                if (ended == disconnected.Task && !token.IsCancellationRequested)
                    Logger.Warn($"扫码器[{Name}] Cognex SDK 连接已断开，准备重连");
            }
            catch (System.OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Logger.Warn($"扫码器[{Name}] Cognex SDK 连接失败：{ex.GetBaseException().Message}");
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_system, system)) _system = null;
                    _disconnected = null;
                }
                if (system != null)
                {
                    system.ReadStringArrived -= OnReadStringArrived;
                    try { system.Disconnect(); } catch { }
                    system.Dispose();
                }
                SetConnected(false);
            }

            if (!token.IsCancellationRequested)
            {
                try { await Task.Delay(1000, token).ConfigureAwait(false); }
                catch (System.OperationCanceledException) { break; }
            }
        }
    }

    private void OnReadStringArrived(object? sender, ReadStringArrivedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.ReadString)) return;
        var raw = args.ReadString;
        var code = raw.Trim('\r', '\n', '\0', ' ');
        if (_config.ResultPrefix.Length > 0 && code.StartsWith(_config.ResultPrefix, StringComparison.Ordinal))
            code = code[_config.ResultPrefix.Length..].Trim('\r', '\n', '\0', ' ');
        if (code.Length == 0) return;
        if (_config.NoReadString.Length > 0 && code.Equals(_config.NoReadString, StringComparison.Ordinal))
            code = "";
        ResultReceived?.Invoke(this, new ScanResultEventArgs
        {
            Channel = _config.Name,
            Barcode = code,
            RawFrame = raw,
        });
    }

    public void TriggerRead()
    {
        if (!_config.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase)) return;
        DataManSystem? system;
        lock (_gate) system = _system;
        if (!_connected || system == null)
        {
            Logger.Warn($"扫码器[{Name}] Cognex SDK 指令触发失败：未连接");
            return;
        }

        var command = string.IsNullOrWhiteSpace(_config.TriggerCommand)
            ? "TRIGGER ON"
            : _config.TriggerCommand.Trim().TrimStart('|').TrimStart('>').Trim().TrimEnd('\r', '\n');
        _ = Task.Run(() =>
        {
            try
            {
                var response = system.SendCommand(command);
                if (!string.IsNullOrWhiteSpace(response.PayLoad) && !response.PayLoad.Contains("TRIGGER", StringComparison.OrdinalIgnoreCase))
                    Logger.Warn($"扫码器[{Name}] Cognex SDK 触发命令返回：{response.PayLoad.Trim()}");
                else
                    Logger.Info($"扫码器[{Name}] Cognex SDK 已发送触发命令");
            }
            catch (Exception ex)
            {
                Logger.Error($"扫码器[{Name}] Cognex SDK 触发失败", ex);
            }
        });
    }

    public void Stop()
    {
        CancellationTokenSource? lifetime;
        DataManSystem? system;
        TaskCompletionSource? disconnected;
        lock (_gate)
        {
            lifetime = _lifetime;
            _lifetime = null;
            system = _system;
            disconnected = _disconnected;
        }
        if (lifetime == null) return;
        lifetime.Cancel();
        disconnected?.TrySetResult();
        try { system?.Disconnect(); } catch (Exception ex) { Logger.Warn($"扫码器[{Name}] Cognex SDK 断开时返回：{ex.Message}"); }
        _ = (_worker ?? Task.CompletedTask).ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        SetConnected(false);
    }

    private void SetConnected(bool connected)
    {
        if (_connected == connected) return;
        _connected = connected;
        ConnectionChanged?.Invoke(this, connected);
    }

    public void Dispose() => Stop();
}
