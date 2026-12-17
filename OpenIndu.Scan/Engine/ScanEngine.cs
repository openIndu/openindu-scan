using System.Threading.Channels;
using System.Text.Json;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Engine;

/// <summary>
/// 自动扫码流程引擎:
/// 开启自动 → 轮询 PLC 触发信号(上升沿/电平)→ 触发全部启用扫码枪
/// (指令模式发读码指令,被动模式等推送)→ 结果入库 → 写回完成/OK 信号。
/// 运行期使用启动时的配置快照(_runCfg),参数修改不影响在跑会话(M1);
/// 停止时先等在途周期收尾再拆设备(H3)。
/// </summary>
public sealed class ScanEngine : IDisposable
{
    public bool IsAutoRunning { get; private set; }

    public event Action<LogLevel, string>? LogMessage;
    public event Action<ScanRecord>? RecordSaved;
    public event Action<bool>? AutoStateChanged;
    public event Action<bool>? PlcConnectedChanged;
    public event Action<string, bool>? ScannerConnectedChanged;
    public event Action? CountersChanged;
    /// <summary>当日 OK 扫码序号推进(单调不减,删除记录不影响)。</summary>
    public event Action<long>? SequenceAdvanced;
    /// <summary>PLC 侧报警(连接失败、推送未确认等)。一段报警只触发一次,供 Webhook 等外部通知使用。</summary>
    public event Action<string>? AlarmRaised;

    private readonly AppConfig _cfg;
    private readonly Database _db;
    private readonly Func<string?> _currentUser;
    private readonly Func<AppConfig, IPlcLink> _plcFactory;
    private readonly Func<ScannerChannelConfig, bool, IScannerChannel> _scannerFactory;
    private AppConfig? _runCfg;               // 启动/手动扫码时的配置快照
    private IPlcLink? _plc;
    private readonly List<IScannerChannel> _channels = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private Task? _activeCycle;               // 在途扫码周期任务
    private readonly object _pendingGate = new();
    private Dictionary<IScannerChannel, TaskCompletionSource<ScanResultEventArgs>> _pending = new();
    private readonly HashSet<IScannerChannel> _draining = new();
    private sealed record ReceivedScan(string DeviceId, ScanResultEventArgs Response, string Operator);
    private sealed record PlcDelivery(PlcWordRule Rule, ScanRecord Record);
    private Channel<ReceivedScan>? _listenerInput;
    private Channel<PlcDelivery>? _listenerOutput;
    private bool _deliveryAlarm;
    private DateTime _lastHeartbeat = DateTime.MinValue;
    private ushort _heartbeatValue;
    private bool _plcLoggedDown;
    private DateTime _lastErrLog = DateTime.MinValue;
    private int _suppressedErr;

    public ScanEngine(AppConfig cfg, Database db, Func<string?> currentUser)
        : this(cfg, db, currentUser, PlcLinks.Create, ScannerDrivers.Create) { }

    internal ScanEngine(AppConfig cfg, Database db, Func<string?> currentUser,
        Func<AppConfig, IPlcLink> plcFactory, Func<ScannerChannelConfig, bool, IScannerChannel> scannerFactory)
    {
        _cfg = cfg;
        _db = db;
        _currentUser = currentUser;
        _plcFactory = plcFactory;
        _scannerFactory = scannerFactory;
    }

    // ---------- 设备构建 ----------

    private readonly Dictionary<PlcWordRule, WordHandshake> _handshakes = new();
    private sealed class WordHandshake
    {
        public bool Armed;
        public ushort? Pending;
        public bool AwaitingClear;
    }

    private IPlcLink BuildPlc(AppConfig cfg) => _plcFactory(cfg);

    private IScannerChannel BuildScanner(ScannerChannelConfig sc, AppConfig cfg)
    {
        return _scannerFactory(sc, cfg.IsSim);
    }

    // ---------- 启停 ----------

    public void StartAuto()
    {
        if (IsAutoRunning) return;
        _runCfg = _cfg.Clone();
        PlcLinks.Validate(_runCfg);
        _handshakes.Clear();
        _deliveryAlarm = false;
        _listenerInput = _runCfg.IsListener ? Channel.CreateBounded<ReceivedScan>(2048) : null;
        _listenerOutput = _runCfg.IsListener && _runCfg.Plc.Enabled ? Channel.CreateBounded<PlcDelivery>(2048) : null;
        foreach (var rule in _runCfg.Plc.WordRules) _handshakes.Add(rule, new WordHandshake());
        _cts = new CancellationTokenSource();

        // M2:先完整收掉旧通道与旧 PLC,再建新的,避免孤儿重连循环/幽灵状态
        TeardownChannels();
        _plc?.Dispose();
        _plc = null;

        // Simulation must provide its virtual PLC trigger source even when the
        // real PLC integration is disabled; otherwise Auto starts but PollLoop
        // has no PLC to poll and never requests a scan cycle.
        if (_runCfg.Plc.Enabled || (_runCfg.IsSim && !_runCfg.IsListener && _runCfg.SimAutoTrigger))
            _plc = BuildPlc(_runCfg);
        foreach (var sc in _runCfg.Scanners.Where(s => s.Enabled))
        {
            var ch = BuildScanner(sc, _runCfg);
            ch.ResultReceived += OnChannelResult;
            ch.ConnectionChanged += (_, up) => ScannerConnectedChanged?.Invoke(ch.Name, up);
            ch.Start();
            _channels.Add(ch);
        }

        IsAutoRunning = true;
        AutoStateChanged?.Invoke(true);
        Log(LogLevel.Info, "开启自动模式,正在初始化...");
        var config = _runCfg;
        var token = _cts.Token;
        _loopTask = Task.Run(() => config.IsListener ? RunListenerAsync(config, token) : PollLoop(token));
    }

    private void TeardownChannels()
    {
        foreach (var ch in _channels)
        {
            ch.ResultReceived -= OnChannelResult;
            try { ch.Dispose(); }
            catch (Exception ex) { Logger.Error($"释放扫码枪通道[{ch.Name}]失败", ex); }
        }
        _channels.Clear();
        lock (_pendingGate) _draining.Clear();
    }

    public void StopAuto()
    {
        if (!IsAutoRunning) return;
        IsAutoRunning = false;
        _listenerInput?.Writer.TryComplete();
        if (_runCfg?.IsListener != true) _cts?.Cancel();

        // H3:先等在途扫码周期真正收尾(写回/入库),再拆设备;
        // 否则 PLC 已收到触发却拿不到完成脉冲,产线会卡等。
        try { _activeCycle?.Wait(15000); } catch { }
        try { _loopTask?.Wait(2000); } catch { }
        _cts?.Cancel();
        if (_runCfg?.IsListener == true)
        {
            try { _loopTask?.Wait(3000); } catch { }
        }
        _listenerInput = null;
        _listenerOutput = null;

        TeardownChannels();
        _plc?.Dispose();
        _plc = null;
        PlcConnectedChanged?.Invoke(false);
        AutoStateChanged?.Invoke(false);
        Log(LogLevel.Info, "已停止自动模式");
    }

    /// <summary>手动单次扫码(调试用):未连接设备时先建连。</summary>
    public async Task ManualScanOnce(string? deviceId = null)
    {
        if (IsAutoRunning)
        {
            throw new InvalidOperationException(Tr("请先停止自动扫码"));
        }
        _runCfg = _cfg.Clone();
        if (!string.IsNullOrWhiteSpace(deviceId))
            _runCfg.Scanners = _runCfg.Scanners.Where(scanner => scanner.Enabled && scanner.DeviceId == deviceId).ToList();
        if (_runCfg.Scanners.Count == 0)
            throw new InvalidOperationException(Tr("请选择一个已启用的扫码器"));
        var manualDeviceIds = _runCfg.Scanners.Select(scanner => scanner.DeviceId).ToHashSet(StringComparer.Ordinal);
        var manualRules = _runCfg.Plc.WordRules.Where(item => item.ScannerIds.Any(manualDeviceIds.Contains)).ToArray();
        var manualRule = manualRules.Length == 1 ? manualRules[0] : null;
        // Rebuild channels for the selected device so a previous manual scan
        // cannot leave a different selection active.
        TeardownChannels();
        if (_channels.Count == 0)
        {
            foreach (var sc in _runCfg.Scanners.Where(s => s.Enabled))
            {
                var ch = BuildScanner(sc, _runCfg);
                ch.ResultReceived += OnChannelResult;
                ch.ConnectionChanged += (_, up) => ScannerConnectedChanged?.Invoke(ch.Name, up);
                ch.Start();
                _channels.Add(ch);
            }
        }
        _activeCycle = DoScanCycle(_runCfg, CancellationToken.None, manualRule);
        await _activeCycle.ConfigureAwait(false);
        _activeCycle = null;
    }

    // ---------- 轮询主循环 ----------

    private async Task PollLoop(CancellationToken ct)
    {
        var cfg = _runCfg!;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Math.Max(20, cfg.Plc.PollIntervalMs), ct).ConfigureAwait(false);

                if (!EnsurePlcConnected())
                    continue;

                DoHeartbeat(cfg);
                foreach (var rule in cfg.Plc.WordRules)
                    await ProcessWordRule(cfg, rule, _handshakes[rule], ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // M4:同类错误限频,避免坏地址配置造成每秒 10 条的日志风暴
                RateLimitedError("轮询循环异常: " + ex.Message);
                foreach (var state in _handshakes.Values)
                {
                    state.Armed = false;
                    if (state.Pending.HasValue && !state.AwaitingClear)
                        Log(LogLevel.Warn, "PLC 通信中断，待回写结果需要现场核对；等待请求复位");
                    state.Pending = null;
                }
                try { _plc?.Close(); } catch { }
            }
        }
    }

    private async Task ProcessWordRule(AppConfig cfg, PlcWordRule rule, WordHandshake state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = _plc!.ReadWord(rule.RequestAddress);
        var result = _plc.ReadWord(rule.ResultAddress);
        if (request == rule.IdleValue)
        {
            if (state.Pending.HasValue && !state.AwaitingClear)
                Log(LogLevel.Warn, $"工位[{rule.Name}] 请求已撤销，放弃待回写结果");
            if (result != rule.IdleValue)
                _plc.WriteWord(rule.ResultAddress, rule.IdleValue);
            state.Pending = null;
            state.AwaitingClear = false;
            state.Armed = true;
            return;
        }
        if (request != rule.RequestValue || state.AwaitingClear) return;
        if (!state.Pending.HasValue)
        {
            if (!state.Armed || result != rule.IdleValue) return;
            state.Armed = false;
            Log(LogLevel.Info, $"工位[{rule.Name}] 接收扫码请求 {request}");
            var cycle = DoScanCycle(cfg, ct, rule);
            _activeCycle = cycle;
            try { state.Pending = await cycle.ConfigureAwait(false) ? rule.SuccessValue : rule.FailureValue; }
            finally { _activeCycle = null; }
            if (_plc.ReadWord(rule.RequestAddress) != rule.RequestValue) return;
        }

        ct.ThrowIfCancellationRequested();
        // A lost write response may mean the PLC has already received the value.
        if (result != state.Pending.Value)
            _plc.WriteWord(rule.ResultAddress, state.Pending.Value);
        state.AwaitingClear = true;
        Log(LogLevel.Info, $"工位[{rule.Name}] 已回写 {rule.ResultAddress}={state.Pending.Value}，等待请求复位");
    }

    private void RateLimitedError(string msg)
    {
        var now = DateTime.Now;
        if ((now - _lastErrLog).TotalSeconds < 5)
        {
            _suppressedErr++;
            return;
        }
        if (_suppressedErr > 0)
        {
            Log(LogLevel.Error, $"{msg}(此前 5 秒内抑制了 {_suppressedErr} 条重复错误)");
            _suppressedErr = 0;
        }
        else
        {
            Log(LogLevel.Error, msg);
        }
        _lastErrLog = now;
    }

    private bool EnsurePlcConnected()
    {
        if (_plc == null) return false;
        if (_plc.IsConnected)
        {
            if (_plcLoggedDown)
            {
                _plcLoggedDown = false;
                PlcConnectedChanged?.Invoke(true);
            }
            return true;
        }
        try
        {
            _plc.Connect();
            _plcLoggedDown = false;
            PlcConnectedChanged?.Invoke(true);
            Log(LogLevel.Ok, $"连接PLC成功({_plc.Name})");
            return true;
        }
        catch (Exception ex)
        {
            if (!_plcLoggedDown)
            {
                _plcLoggedDown = true;
                PlcConnectedChanged?.Invoke(false);
                Log(LogLevel.Error, "连接PLC失败: " + ex.Message);
                AlarmRaised?.Invoke(Tr("PLC 连接失败：") + ex.Message);
            }
            return false;
        }
    }

    private void DoHeartbeat(AppConfig cfg)
    {
        var p = cfg.Plc;
        if (!p.HeartbeatEnabled || p.HeartbeatDevice.Length == 0) return;
        if ((DateTime.Now - _lastHeartbeat).TotalMilliseconds < p.HeartbeatIntervalMs) return;
        _lastHeartbeat = DateTime.Now;
        _heartbeatValue = (ushort)(_heartbeatValue == 0 ? 1 : 0);
        try
        {
            _plc!.WriteWord(p.HeartbeatDevice, _heartbeatValue);
        }
        catch (Exception ex)
        {
            RateLimitedError("心跳写入失败: " + ex.Message);
            try { _plc?.Close(); } catch { }
        }
    }

    // ---------- 扫码周期 ----------

    private async Task<bool> DoScanCycle(AppConfig cfg, CancellationToken ct, PlcWordRule? rule = null)
    {
        Log(LogLevel.Info, "收到PLC扫码触发信号" + (cfg.IsSim ? "(模拟)" : ""));
        var cycleStart = DateTime.Now;
        var operatorName = _currentUser() ?? "unknown";
        var channels = _channels.Where(channel => rule == null || rule.ScannerIds.Contains(channel.DeviceId)).ToArray();
        var results = new Dictionary<IScannerChannel, ScanResultEventArgs?>();
        try
        {
            // Trigger one scanner at a time. Only its response is accepted while it is pending,
            // so a multi-scanner station produces an unambiguous ordered sequence of results.
            foreach (var channel in channels)
            {
                if (rule != null)
                {
                    lock (_pendingGate)
                        if (!channel.IsConnected || _draining.Contains(channel))
                        {
                            results.Add(channel, null);
                            continue;
                        }
                }

                var completion = new TaskCompletionSource<ScanResultEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingGate) _pending[channel] = completion;
                var timeout = cfg.Scanners.First(sc => sc.DeviceId == channel.DeviceId).TimeoutMs;
                try
                {
                    channel.TriggerRead();
                    var response = await completion.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(500, timeout)), ct)
                        .ConfigureAwait(false);
                    results.Add(channel, response);
                }
                catch (TimeoutException)
                {
                    if (rule != null)
                    {
                        lock (_pendingGate)
                        {
                            if (!completion.Task.IsCompleted) _draining.Add(channel);
                            _pending.Remove(channel);
                        }
                        Log(LogLevel.Warn, $"工位[{rule.Name}] 扫码器[{channel.Name}] 超时，等待迟到响应或重启自动扫码");
                    }
                    results.Add(channel, null);
                }
                finally
                {
                    lock (_pendingGate) _pending.Remove(channel);
                }
            }
        }
        finally
        {
            lock (_pendingGate) _pending.Clear();
        }
        ct.ThrowIfCancellationRequested();

        long seq = 0;
        var records = new List<ScanRecord>();
        foreach (var ch in channels)
        {
            // C11:OK 记录的时间取扫码枪实际回码时刻,NG 取周期起点
            var res = results.TryGetValue(ch, out var r) ? r : null;
            var barcode = res != null && res.Barcode.Length > 0 ? res.Barcode : null;
            var rec = new ScanRecord
            {
                ScanTime = res?.Time ?? cycleStart,
                Barcode = barcode ?? "",
                DeviceId = ch.DeviceId,
                Channel = ch.Name,
                Result = barcode == null ? "NG" : "OK",
                Operator = operatorName,
            };
            records.Add(rec);
        }

        foreach (var record in records) MarkDuplicates(cfg, rule, record);
        var anyOk = records.Any(item => item.Result == "OK");
        if (rule?.DuplicatePolicy == "Reject" && records.Any(item => item.DuplicateProduct)) anyOk = false;
        if (rule?.RequireAll == true) anyOk = records.Count > 0 && records.All(item => item.Result == "OK");

        var cycleSaved = false;
        try
        {
            var cycleFinished = DateTime.Now;
            _db.InsertCycle(new ScanCycle
            {
                StartedAt = cycleStart,
                FinishedAt = cycleFinished,
                DurationMs = Math.Max(0, (long)(cycleFinished - cycleStart).TotalMilliseconds),
                Result = anyOk ? "OK" : "NG",
                Mode = IsAutoRunning ? "Auto" : "Manual",
                Station = rule?.Name ?? "",
                RequestValue = rule?.RequestValue,
                Operator = operatorName,
            }, records);
            cycleSaved = true;
            foreach (var rec in records) RecordSaved?.Invoke(rec);
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, "保存扫码周期失败，本周期未计入统计: " + ex.Message);
        }

        if (anyOk && cycleSaved)
        {
            // 序号口径(已拍板):当日 OK 递增且删除不回退
            try
            {
                seq = _db.NextSequence();
                SequenceAdvanced?.Invoke(seq);
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, "推进当日序号失败: " + ex.Message);
            }
        }

        Log(anyOk ? LogLevel.Ok : LogLevel.Error,
            anyOk
                ? $"扫码完毕: {string.Join(", ", channels.Select(c => $"{c.Name}={(results.GetValueOrDefault(c)?.Barcode is { Length: > 0 } ? "成功" : "无结果")}"))}" + (seq > 0 ? $"(序号 {seq})" : "")
                : "扫码失败/超时,全部扫码枪未返回条码");
        CountersChanged?.Invoke();

        return anyOk && cycleSaved;
    }

    private async Task RunListenerAsync(AppConfig config, CancellationToken ct)
    {
        var input = _listenerInput!;
        var output = _listenerOutput;
        var forwarding = output == null ? Task.CompletedTask : ForwardListenerResultsAsync(output, ct);
        using var simulator = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var feeder = config.IsSim && config.SimAutoTrigger
            ? FeedSimulatedListenerAsync(config, simulator.Token)
            : Task.CompletedTask;
        try
        {
            await foreach (var incoming in input.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var rule = config.Plc.WordRules.FirstOrDefault(x => x.ScannerIds.Contains(incoming.DeviceId));
                var ok = !string.IsNullOrEmpty(incoming.Response.Barcode);
                var record = new ScanRecord
                {
                    ScanTime = incoming.Response.Time,
                    DeviceId = incoming.DeviceId,
                    Channel = incoming.Response.Channel,
                    Barcode = incoming.Response.Barcode,
                    Result = ok ? "OK" : "NG",
                    Operator = incoming.Operator,
                };
                MarkDuplicates(config, rule, record);
                try
                {
                    var cycleFinished = DateTime.Now;
                    _db.InsertCycle(new ScanCycle
                    {
                        StartedAt = record.ScanTime, FinishedAt = cycleFinished,
                        DurationMs = Math.Max(0, (long)(cycleFinished - record.ScanTime).TotalMilliseconds), Result = record.Result,
                        Mode = "Listener", Station = rule?.Name ?? "", Operator = record.Operator,
                    }, [record]);
                    RecordSaved?.Invoke(record);
                    CountersChanged?.Invoke();
                }
                catch (Exception ex)
                {
                    Log(LogLevel.Error, $"监听数据入库失败，未推送 PLC：{ex.Message}");
                    continue;
                }
                if (ok)
                {
                    try { SequenceAdvanced?.Invoke(_db.NextSequence()); }
                    catch (Exception ex) { Log(LogLevel.Error, $"监听记录已保存，序号推进失败：{ex.Message}"); }
                }
                if (output != null && (rule == null || !output.Writer.TryWrite(new PlcDelivery(rule, record))))
                    Log(LogLevel.Error, $"PLC 推送报警：记录 {record.Id} 已保存，但无可用映射或推送队列已满");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            simulator.Cancel();
            output?.Writer.TryComplete();
            try { await Task.WhenAll(forwarding, feeder).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || simulator.IsCancellationRequested) { }
        }
    }

    private async Task FeedSimulatedListenerAsync(AppConfig config, CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(Math.Max(500, config.SimTriggerIntervalMs), ct).ConfigureAwait(false);
            foreach (var channel in _channels.ToArray()) channel.TriggerRead();
        }
    }

    private async Task ForwardListenerResultsAsync(Channel<PlcDelivery> output, CancellationToken ct)
    {
        await foreach (var delivery in output.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                if (!EnsurePlcConnected()) throw new IOException(Tr("PLC 未连接"));
                var rule = delivery.Rule;
                await WaitForListenerIdleAsync(rule, ct).ConfigureAwait(false);
                var value = delivery.Record.Result == "OK" ? rule.SuccessValue : rule.FailureValue;
                if (!string.IsNullOrWhiteSpace(rule.BarcodeAddress))
                    _plc!.WriteWords(rule.BarcodeAddress, PackBarcode(delivery.Record.Barcode, rule.BarcodeWords));
                _plc!.WriteWord(rule.ResultAddress, value);
                await WaitForListenerIdleAsync(rule, ct).ConfigureAwait(false);
                if (_deliveryAlarm)
                {
                    _deliveryAlarm = false;
                    Log(LogLevel.Ok, "PLC 推送恢复");
                }
                Log(LogLevel.Info, $"记录 {delivery.Record.Id} 已推送 {rule.ResultAddress}={value}，PLC 已清除结果作确认");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var firstAlarm = !_deliveryAlarm;
                _deliveryAlarm = true;
                Log(LogLevel.Error, $"PLC 推送报警：记录 {delivery.Record.Id} 已保存，远端未确认：{ex.Message}");
                if (firstAlarm) AlarmRaised?.Invoke(TrF("PLC 推送报警：记录 {0} 已保存，远端未确认", delivery.Record.Id));
                // 推送失败后链路状态不可信(有的驱动在断线后仍自报已连接):先关闭,
                // 下一条记录到来时重新连接,避免后续记录全部卡在一条死链路上
                try { _plc?.Close(); } catch { }
            }
        }
    }

    internal static ushort[] PackBarcode(string barcode, int wordCount)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(barcode);
        if (bytes.Length > wordCount * 2) throw new IOException(Tr("条码超过 PLC 寄存器容量"));
        var words = new ushort[wordCount];
        for (var i = 0; i < bytes.Length; i++)
            words[i / 2] |= (ushort)(bytes[i] << (i % 2 == 0 ? 8 : 0));
        return words;
    }

    private async Task WaitForListenerIdleAsync(PlcWordRule rule, CancellationToken ct)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(3))
        {
            ct.ThrowIfCancellationRequested();
            if (_plc!.ReadWord(rule.ResultAddress) == rule.IdleValue) return;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        throw new TimeoutException(TrF("{0} 在 3 秒内未回到空闲值", rule.ResultAddress));
    }

    private void OnChannelResult(object? sender, ScanResultEventArgs e)
    {
        if (IsAutoRunning && _listenerInput is { } input && sender is IScannerChannel source)
        {
            if (!input.Writer.TryWrite(new ReceivedScan(source.DeviceId, e, _currentUser() ?? "unknown")))
                Log(LogLevel.Error, $"监听入库报警：扫码器[{source.Name}]的接收队列已满");
            return;
        }
        TaskCompletionSource<ScanResultEventArgs>? tcs;
        lock (_pendingGate)
        {
            var channel = (IScannerChannel)sender!;
            if (_draining.Remove(channel))
            {
                Log(LogLevel.Warn, $"已丢弃扫码枪[{channel.Name}]的迟到响应");
                return;
            }
            _pending.TryGetValue(channel, out tcs);
            tcs?.TrySetResult(e);
        }
        if (tcs != null)
        {
            Log(LogLevel.Info, $"接收扫码枪[{e.Channel}]消息");
        }
        else
        {
            Log(LogLevel.Warn, $"扫码枪[{e.Channel}]在无扫码任务时上报数据");
        }
    }

    private void MarkDuplicates(AppConfig config, PlcWordRule? rule, ScanRecord record)
    {
        if (record.Barcode.Length == 0) return;
        var days = rule == null ? 1 : Math.Clamp(rule.DuplicateLookbackDays, 1, 3650);
        var matches = _db.FindDuplicates(config.DuplicateTransmissionWindowMs > 0 ? record.DeviceId : "", record.Barcode,
            record.ScanTime.AddMilliseconds(-Math.Clamp(config.DuplicateTransmissionWindowMs, 0, 10000)), record.ScanTime,
            rule?.Name ?? "", rule != null, rule?.DuplicateScope == "AllStations", record.ScanTime.AddDays(-days));
        if (config.DuplicateTransmissionWindowMs > 0 && matches.DeviceDuplicate.HasValue)
        {
            record.DuplicateTransmission = true;
            record.DuplicateOfId = matches.DeviceDuplicate;
            Log(LogLevel.Warn, $"扫码器[{record.Channel}]短时间内重复上报同一产品码，记录标记为设备重复上报");
        }
        if (rule == null || !matches.ProductDuplicate.HasValue) return;
        var priorProduct = matches.ProductDuplicate;
        if (!priorProduct.HasValue) return;
        record.DuplicateProduct = true;
        record.DuplicateOfId ??= priorProduct;
        var policy = rule.DuplicatePolicy is "Allow" or "Reject" ? rule.DuplicatePolicy : "Alert";
        var rejected = policy == "Reject";
        if (rejected) record.Result = "NG";
        var level = rejected ? LogLevel.Error : policy == "Alert" ? LogLevel.Warn : LogLevel.Info;
        Log(level,
            $"工位[{rule.Name}]发现产品 ID 在{days}天范围内重复{(rejected ? "，本次结果按失败处理" : "，已标记并允许继续")}");
    }

    private void Log(LogLevel level, string msg)
    {
        Logger.WritePublic(level, msg);
        LogMessage?.Invoke(level, msg);
    }

    public void Dispose() => StopAuto();
}
