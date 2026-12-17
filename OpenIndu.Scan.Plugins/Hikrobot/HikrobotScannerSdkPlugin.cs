using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using MvCodeReaderSDKNet;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;

namespace OpenIndu.Scan.Plugins.Hikrobot;

public sealed class HikrobotScannerSdkPlugin : IScannerSdkPlugin
{
    public string PluginId => "hikrobot.idmvs.reader-sdk-1.5";
    public string DisplayName => "HIKROBOT MvCodeReader SDK 1.5";
    public string Brand => "HIKROBOT";
    public int ApiMajorVersion => ScannerSdkPlugins.ApiMajorVersion;
    public IReadOnlyList<string> Models { get; } = ["ID2000"];

    public void ApplyDefaults(ScannerChannelConfig config)
    {
        ScannerPresets.Apply(config, Brand, config.Model);
        config.Transport = "Sdk";
        config.Mode = "Command";
        config.TriggerCommand = "TriggerSoftware";
        config.EncodingName = "UTF8";
    }

    public IScannerChannel CreateChannel(ScannerChannelConfig config) => new HikrobotScannerSdkChannel(config);
}

internal sealed class HikrobotScannerSdkChannel : IScannerChannel
{
    private readonly ScannerChannelConfig _config;
    private readonly object _gate = new();
    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private MvCodeReader? _device;
    private MvCodeReader.cbOutputEx2delegate? _callback;
    private MvCodeReader.cbExceptiondelegate? _exceptionCallback;
    private volatile bool _connected;

    public HikrobotScannerSdkChannel(ScannerChannelConfig config)
    {
        if (!IPAddress.TryParse(config.Ip, out _))
            throw new ArgumentException($"Scanner '{config.Name}' has an invalid HIKROBOT IP address.");
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("HIKROBOT MvCodeReader SDK requires a 64-bit process.");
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
            _worker = Task.Run(() => ConnectLoopAsync(_lifetime.Token));
        }
    }

    private async Task ConnectLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            MvCodeReader? device = null;
            var handleCreated = false;
            var opened = false;
            var grabbing = false;
            try
            {
                device = OpenConfiguredDevice();
                handleCreated = true;
                Check(device.MV_CODEREADER_OpenDevice_NET(), "open device");
                opened = true;
                Check(device.MV_CODEREADER_SetEnumValue_NET("TriggerMode", 1), "enable trigger mode");
                Check(device.MV_CODEREADER_SetEnumValue_NET("TriggerSource",
                    (uint)MvCodeReader.MV_CODEREADER_TRIGGER_SOURCE.MV_CODEREADER_TRIGGER_SOURCE_SOFTWARE), "select software trigger");
                _callback = OnFrame;
                var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _exceptionCallback = (messageType, _) =>
                {
                    if (messageType == MvCodeReader.MV_CODEREADER_EXCEPTION_DEV_DISCONNECT)
                        disconnected.TrySetResult();
                };
                Check(device.MV_CODEREADER_RegisterExceptionCallBack_NET(_exceptionCallback, IntPtr.Zero), "register disconnect callback");
                Check(device.MV_CODEREADER_RegisterImageCallBackEx2_NET(_callback, IntPtr.Zero), "register result callback");
                Check(device.MV_CODEREADER_StartGrabbing_NET(), "start grabbing");
                grabbing = true;
                lock (_gate) _device = device;
                SetConnected(true);
                var ended = await Task.WhenAny(Task.Delay(Timeout.Infinite, token), disconnected.Task).ConfigureAwait(false);
                if (ended == disconnected.Task && !token.IsCancellationRequested)
                    throw new IOException("HIKROBOT reader disconnected; reconnecting.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Logger.Warn($"Scanner [{Name}] HIKROBOT SDK connection failed: {ex.GetBaseException().Message}");
            }
            finally
            {
                lock (_gate) if (ReferenceEquals(_device, device)) _device = null;
                if (device != null)
                {
                    if (grabbing) TrySdk(() => device.MV_CODEREADER_StopGrabbing_NET());
                    if (opened) TrySdk(() => device.MV_CODEREADER_CloseDevice_NET());
                    if (handleCreated) TrySdk(() => device.MV_CODEREADER_DestroyHandle_NET());
                }
                _callback = null;
                _exceptionCallback = null;
                SetConnected(false);
            }
            if (!token.IsCancellationRequested)
            {
                try { await Task.Delay(1000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private MvCodeReader OpenConfiguredDevice()
    {
        var devices = new MvCodeReader.MV_CODEREADER_DEVICE_INFO_LIST();
        Check(MvCodeReader.MV_CODEREADER_EnumDevices_NET(ref devices, MvCodeReader.MV_CODEREADER_GIGE_DEVICE), "enumerate GigE readers");
        var expectedIp = BitConverter.ToUInt32(IPAddress.Parse(_config.Ip).GetAddressBytes().Reverse().ToArray());
        for (var i = 0; i < devices.nDeviceNum; i++)
        {
            var info = Marshal.PtrToStructure<MvCodeReader.MV_CODEREADER_DEVICE_INFO>(devices.pDeviceInfo[i]);
            if (info.nTLayerType != MvCodeReader.MV_CODEREADER_GIGE_DEVICE) continue;
            var gige = (MvCodeReader.MV_CODEREADER_GIGE_DEVICE_INFO)MvCodeReader.ByteToStruct(
                info.SpecialInfo.stGigEInfo, typeof(MvCodeReader.MV_CODEREADER_GIGE_DEVICE_INFO));
            if (gige.nCurrentIp != expectedIp) continue;
            var reader = new MvCodeReader();
            try
            {
                Check(reader.MV_CODEREADER_CreateHandle_NET(ref info), "create reader handle");
                return reader;
            }
            catch { reader.MV_CODEREADER_DestroyHandle_NET(); throw; }
        }
        throw new IOException($"No HIKROBOT GigE code reader found at {_config.Ip}.");
    }

    private void OnFrame(IntPtr data, IntPtr frameInfoPointer, IntPtr user)
    {
        try
        {
            if (frameInfoPointer == IntPtr.Zero) return;
            var frame = Marshal.PtrToStructure<MvCodeReader.MV_CODEREADER_IMAGE_OUT_INFO_EX2>(frameInfoPointer);
            if (frame.UnparsedBcrList.pstCodeListEx2 == IntPtr.Zero) return;
            var codes = Marshal.PtrToStructure<MvCodeReader.MV_CODEREADER_RESULT_BCR_EX2>(frame.UnparsedBcrList.pstCodeListEx2);
            for (var i = 0; i < codes.nCodeNum; i++)
            {
                var bytes = codes.stBcrInfoEx2[i].chCode;
                var raw = Decode(bytes);
                var code = raw.Trim('\0', '\r', '\n', ' ');
                if (_config.ResultPrefix.Length > 0 && code.StartsWith(_config.ResultPrefix, StringComparison.Ordinal))
                    code = code[_config.ResultPrefix.Length..].Trim('\0', '\r', '\n', ' ');
                if (_config.NoReadString.Length > 0 && code.Equals(_config.NoReadString, StringComparison.Ordinal)) code = "";
                if (code.Length == 0 && raw.Length == 0) continue;
                ResultReceived?.Invoke(this, new ScanResultEventArgs { Channel = _config.Name, Barcode = code, RawFrame = raw });
            }
        }
        catch (Exception ex) { Logger.Warn($"Scanner [{Name}] HIKROBOT result callback failed: {ex.Message}"); }
    }

    private string Decode(byte[] bytes)
    {
        var length = Array.IndexOf(bytes, (byte)0);
        if (length >= 0) bytes = bytes[..length];
        return _config.EncodingName.Equals("GB2312", StringComparison.OrdinalIgnoreCase)
            ? Encoding.GetEncoding("GB2312").GetString(bytes)
            : Encoding.UTF8.GetString(bytes);
    }

    public void TriggerRead()
    {
        if (!_config.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase)) return;
        MvCodeReader? device;
        lock (_gate) device = _device;
        if (!_connected || device == null)
        {
            Logger.Warn($"Scanner [{Name}] HIKROBOT trigger requested while disconnected.");
            return;
        }
        var command = string.IsNullOrWhiteSpace(_config.TriggerCommand) ? "TriggerSoftware" : _config.TriggerCommand.Trim();
        var result = device.MV_CODEREADER_SetCommandValue_NET(command);
        if (result != MvCodeReader.MV_CODEREADER_OK)
            Logger.Warn($"Scanner [{Name}] HIKROBOT trigger command failed: 0x{result:X8}");
    }

    public void Stop()
    {
        CancellationTokenSource? lifetime;
        lock (_gate) { lifetime = _lifetime; _lifetime = null; }
        if (lifetime == null) return;
        lifetime.Cancel();
        _ = (_worker ?? Task.CompletedTask).ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
    }

    private static void Check(int result, string action)
    {
        if (result != MvCodeReader.MV_CODEREADER_OK)
            throw new IOException($"HIKROBOT SDK failed to {action}: 0x{result:X8}");
    }

    private static void TrySdk(Func<int> action) { try { action(); } catch { } }
    private void SetConnected(bool connected)
    {
        if (_connected == connected) return;
        _connected = connected;
        ConnectionChanged?.Invoke(this, connected);
    }
    public void Dispose() => Stop();
}
