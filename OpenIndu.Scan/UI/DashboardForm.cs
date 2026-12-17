using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;
using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

/// <summary>扫码记录与生产周期看板。图表由随应用分发的 ECharts 离线渲染。</summary>
public sealed class DashboardForm : Form
{
    private readonly Database _db;
    private readonly bool _stopped;
    private readonly ComboBox _devices = new() { Width = 145, DropDownWidth = 240, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Theme.TextMuted, Margin = new Padding(14, 9, 0, 0) };
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.PageBg };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60_000 };
    private (string DeviceId, string Channel)[] _knownDevices = [];
    private Task? _chartInitialization;
    private readonly CancellationTokenSource _lifetime = new();
    private int _refreshVersion;
    private (DateTime From, DateTime To)? _range;

    private string _appliedDevice = "";

    private static QueryDatePicker DatePicker() => new()
    {
        Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd",
        Width = 100, Font = Theme.FontSmall, Value = DateTime.Today,
    };

    private static TextBox TimeInput(string value) => new()
    {
        Width = 76, MaxLength = 8, Text = value, PlaceholderText = "HH:mm:ss",
        Font = Theme.FontSmall, TextAlign = HorizontalAlignment.Center,
    };

    public DashboardForm(Database db, bool stopped = false)
    {
        _db = db;
        _stopped = stopped;
        Text = Tr("数据看板");
        Theme.ApplyForm(this);
        Font = Theme.FontSmall;
        Size = new Size(1100, 720);
        MinimumSize = new Size(760, 520);
        StartPosition = FormStartPosition.CenterParent;
        var deviceLabel = new Label { Text = Tr("扫码设备"), AutoSize = true, ForeColor = Theme.Text };
        var refresh = Theme.MakeButton(Tr("刷新"), Theme.Primary, Color.White, 62);
        refresh.Font = _devices.Font = Theme.FontSmall;
        refresh.Height = _devices.Height;
        _devices.SizeChanged += (_, _) => refresh.Height = _devices.Height;
        refresh.Click += async (_, _) => await ReloadAsync();
        _status.AutoSize = false;
        _status.AutoEllipsis = true;
        _status.Size = new Size(230, 25);
        _status.Text = Tr("正在加载看板…");
        _status.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(_web);
        _devices.AccessibleName = Tr("扫码设备");
        var startDate = DatePicker();
        var startTime = TimeInput("00:00:00");
        var endDate = DatePicker();
        var endTime = TimeInput("23:59:59");
        var query = Theme.MakeButton(Tr("查询"), Theme.Primary, Color.White, 66);
        startDate.AccessibleName = Tr("开始日期");
        startTime.AccessibleName = Tr("开始时间");
        endDate.AccessibleName = Tr("结束日期");
        endTime.AccessibleName = Tr("结束时间");
        var reset = Theme.MakeButton(Tr("重置"), Theme.PrimarySoft, Theme.PrimaryDark, 66);
        query.Font = reset.Font = Theme.FontSmall;
        query.Height = reset.Height = startDate.Height;
        startDate.SizeChanged += (_, _) => query.Height = reset.Height = startDate.Height;
        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(4),
            BackColor = Theme.PanelBg,
        };
        Panel Group(int width, params Control[] controls)
        {
            var group = new Panel { Width = width, Height = 34, Margin = Padding.Empty };
            group.Controls.Add(Theme.MakeControlRow(DockStyle.Fill, 34, Theme.PanelBg, false, controls));
            return group;
        }
        filters.Controls.Add(Group(219, deviceLabel, _devices));
        filters.Controls.Add(Group(234, new Label { Text = Tr("开始"), AutoSize = true }, startDate, startTime));
        filters.Controls.Add(Group(234, new Label { Text = Tr("结束"), AutoSize = true }, endDate, endTime));
        // 按钮在英文下会按文字放宽(MakeButton),组面板的宽度跟着实际控件走,中文下与原 150/310 一致
        int RowWidth(params Control[] controls) => controls.Sum(control => control.Width + 8) + 2;
        filters.Controls.Add(Group(RowWidth(query, reset), query, reset));
        filters.Controls.Add(Group(RowWidth(refresh, _status), refresh, _status));
        query.Click += async (_, _) =>
        {
            if (!QueryTimeRange.TryRead(startDate.Value, startTime.Text, endDate.Value, endTime.Text,
                out var from, out var to, out var error))
            {
                _status.Text = error;
                _status.ForeColor = Theme.Danger;
                return;
            }
            _range = (from, to);
            _appliedDevice = SelectedDeviceId();
            await ReloadAsync();
        };
        reset.Click += async (_, _) =>
        {
            Logger.Info("数据看板：重置筛选条件");
            _range = null;
            startDate.Value = endDate.Value = DateTime.Today;
            startTime.Text = "00:00:00";
            endTime.Text = "23:59:59";
            _devices.SelectedIndex = 0;
            _appliedDevice = "";
            await ReloadAsync();
        };
        AcceptButton = query;
        Controls.Add(filters);
        SimpleFormChrome.Apply(this, showMaximize: true);
        Load += async (_, _) =>
        {
            _chartInitialization = InitializeChartAsync();
            var devicesTask = Task.Run(_db.GetKnownDevices);
            await ReloadAsync();
            if (IsDisposed) return;
            try { SetDevices(await devicesTask); }
            catch (Exception ex) { Logger.Warn($"读取看板设备列表失败：{ex.Message}"); }
            if (!IsDisposed) _timer.Start();
        };
        _timer.Tick += async (_, _) => await ReloadAsync();
        Disposed += (_, _) =>
        {
            _timer.Dispose();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    private string SelectedDeviceId() => _devices.SelectedIndex > 0 && _devices.SelectedIndex - 1 < _knownDevices.Length ? _knownDevices[_devices.SelectedIndex - 1].DeviceId : "";

    private void SetDevices((string DeviceId, string Channel)[] devices)
    {
        _knownDevices = devices;
        _devices.Items.Clear();
        _devices.Items.Add(Tr("全部设备"));
        foreach (var item in _knownDevices) _devices.Items.Add($"{item.Channel} · {item.DeviceId}");
        _devices.SelectedIndex = 0;
    }

    private async Task InitializeChartAsync()
    {
        var token = _lifetime.Token;
        await _web.EnsureCoreWebView2Async();
        token.ThrowIfCancellationRequested();
        var root = Path.Combine(AppContext.BaseDirectory, "resources", "dashboard");
        _web.CoreWebView2.SetVirtualHostNameToFolderMapping("openindu.local", root, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.DenyCors);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavigationCompleted(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess) loaded.TrySetResult();
            else loaded.TrySetException(new InvalidOperationException(TrF("看板页面加载失败: {0}", e.WebErrorStatus)));
        }
        _web.NavigationCompleted += OnNavigationCompleted;
        try
        {
            // 页面里的静态文案在加载时就按界面语言显示,不用等第一份数据到达;数据里也会再带一次语言
            await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync($"window.openinduLanguage = \"{Strings.Language}\";");
            _web.Source = new Uri("https://openindu.local/index.html");
            await loaded.Task.WaitAsync(token);
        }
        finally
        {
            _web.NavigationCompleted -= OnNavigationCompleted;
        }
    }

    private async Task ReloadAsync()
    {
        if (_chartInitialization == null || IsDisposed) return;
        var version = ++_refreshVersion;
        var now = DateTime.Now;
        var deviceId = _appliedDevice;
        var range = _range;
        try
        {
            var payloadTask = Task.Run(() => BuildPayload(now, deviceId, range), _lifetime.Token);
            await Task.WhenAll(_chartInitialization, payloadTask);
            var payload = await payloadTask;
            if (!IsHandleCreated || IsDisposed || version != _refreshVersion) return;
            Task Render() => version == _refreshVersion && !IsDisposed
                ? _web.ExecuteScriptAsync($"window.renderDashboard({payload})")
                : Task.CompletedTask;
            // WebView2 must run on the window thread even without a WinForms synchronization context.
            await (InvokeRequired ? (Task)Invoke((Func<Task>)Render) : Render());
            SetStatus(Tr("数据截止 ") + now.ToString("yyyy-MM-dd HH:mm:ss"), Theme.TextMuted);
        }
        catch (Exception ex)
        {
            Logger.Error("数据看板加载失败", ex);
            SetStatus(Tr("刷新失败: ") + ex.Message, Theme.Danger);
        }

        void SetStatus(string text, Color color)
        {
            if (!IsHandleCreated || IsDisposed || version != _refreshVersion) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(() => SetStatus(text, color)); }
                catch (InvalidOperationException) when (!IsHandleCreated || IsDisposed) { }
                return;
            }
            _status.Text = text;
            _status.ForeColor = color;
        }
    }

    private string BuildPayload(DateTime now, string deviceId, (DateTime From, DateTime To)? range)
    {
        var today = now.Date;
        var until = now.AddSeconds(1);
        var from = range?.From ?? today;
        var to = range?.To ?? now;
        var title = range.HasValue ? TrF("{0:yyyy-MM-dd HH:mm:ss} 至 {1:yyyy-MM-dd HH:mm:ss}", from, to) : Tr("今日生产记录");
        var trend = !range.HasValue ? Tr("近 30 天") : (to.Date - from.Date).Days >= 366 ? Tr("所选时段按月") : Tr("所选时段按日");
        var scans = _db.GetScanWindows(now, deviceId);
        var (daily, hourly) = _db.GetScanTrends(to, deviceId, range?.From);
        var devices = _db.GetDeviceRecordSummary(from, to.AddSeconds(1))
            .Where(row => deviceId.Length == 0 || row.DeviceId == deviceId)
            .ToArray();
        var windows = new[]
        {
            Window(Tr("今天"), today, until),
            Window(Tr("昨天"), today.AddDays(-1), today),
            Window(Tr("近 24 小时"), now.AddHours(-24), until),
            Window(Tr("近 7 天"), now.AddDays(-7), until),
            Window(Tr("近 30 天"), now.AddDays(-30), until),
        };
        var cycleStart = range?.From ?? today.AddDays(1 - today.Day);
        var cycleEnd = range?.To ?? now;
        var cycleDays = (cycleEnd.Date - cycleStart.Date).Days + 1;
        var monthly = cycleDays > 366;
        var cycleCount = monthly ? (cycleEnd.Year - cycleStart.Year) * 12 + cycleEnd.Month - cycleStart.Month + 1 : cycleDays;
        var buckets = _db.GetCycleTrend(cycleStart, cycleEnd, deviceId, monthly);
        var cycles = Enumerable.Range(0, cycleCount).Select(index =>
        {
            var day = monthly ? new DateTime(cycleStart.Year, cycleStart.Month, 1).AddMonths(index) : cycleStart.Date.AddDays(index);
            var key = day.ToString(monthly ? "yyyy-MM" : "yyyy-MM-dd");
            var counts = buckets.GetValueOrDefault(key) ?? new CycleSummary(0, 0, 0);
            return new { Label = day.ToString(monthly ? "yyyy-MM" : "MM-dd"), counts.Total, counts.Ok, counts.Ng };
        }).ToArray();
        var yearStart = new DateTime(now.Year, now.Month, 1).AddMonths(-11);
        var yearBuckets = _db.GetCycleTrend(yearStart, now, deviceId, monthly: true);
        var yearly = Enumerable.Range(0, 12).Select(index =>
        {
            var month = yearStart.AddMonths(index);
            var counts = yearBuckets.GetValueOrDefault(month.ToString("yyyy-MM")) ?? new CycleSummary(0, 0, 0);
            return new { Label = month.ToString("yyyy-MM"), counts.Total, counts.Ok, counts.Ng };
        }).ToArray();
        var cycleTrend = range.HasValue ? trend : Tr("本月");
        return JsonSerializer.Serialize(new { language = Strings.Language, stopped = _stopped, title, trend, cycleTrend, custom = range.HasValue, scans, daily, hourly, devices, windows, cycles, yearly });

        object Window(string name, DateTime from, DateTime to)
        {
            var value = _db.GetCycleSummary(from, to, deviceId);
            return new { name, value.Total, value.Ok, value.Ng, rate = value.SuccessRate };
        }
    }
}
