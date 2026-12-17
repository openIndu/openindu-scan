using OpenIndu.Scan.Core;
using OpenIndu.Scan.Engine;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

/// <summary>扫码工作台，提供运行控制、记录预览、设备状态和业务页面入口。</summary>
public sealed class MainForm : Form
{
    private readonly AppConfig _cfg;
    private readonly Database _db;
    private readonly ScanEngine _engine;
    private readonly WebhookDispatcher? _webhook;
    private readonly Dictionary<string, bool> _scannerState = new();

    // 工作台操作与业务页面入口
    private readonly Button _btnAuto = Theme.MakeButton(Tr("启动自动"), Theme.Success, Color.White);
    private readonly Button _btnManual = Theme.MakeButton(Tr("手动扫码"), Theme.PanelBg, Theme.Text);
    private readonly Button _btnRecords = Theme.MakeButton(Tr("生产记录"), Theme.Primary, Color.White);
    private readonly Button _btnDashboard = Theme.MakeButton(Tr("数据看板"), Theme.Primary, Color.White);
    private readonly Button _btnSettings = Theme.MakeButton(Tr("参数设置"), Theme.Primary, Color.White);
    private readonly Button _btnUsers = Theme.MakeButton(Tr("用户管理"), Theme.Primary, Color.White);
    private readonly Button _btnSwitch = Theme.MakeButton(Tr("切换用户"), Theme.Primary, Color.White);
    private static readonly Font ExtraWideToolFont = new("Microsoft YaHei UI", 20F, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font WideClockFont = new("Consolas", 22F, FontStyle.Bold, GraphicsUnit.Pixel);
    private static readonly Font WideToolFont = new("Microsoft YaHei UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font StatusFont = new("Microsoft YaHei UI", 13F, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font SidebarFont = new("Microsoft YaHei UI", 12F, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Button _btnLogs = Theme.MakeButton(Tr("日志"), Theme.PanelBg, Theme.Text);
    private readonly Button _btnDiagnostics = Theme.MakeButton(Tr("诊断"), Theme.Primary, Color.White);

    /// <summary>中文界面的自称,写在语言切换按钮上。它不是要翻译的文案:无论哪种界面语言,按钮都显示目标语言的原文。</summary>
    private const string ChineseUiName = "中文";

    /// <summary>语言切换需要重建整个主窗体:此事件通知宿主(MainUiContext)在窗体关闭后按新语言重建,而不是退出程序。</summary>
    internal event Action? UiRelaunchRequested;
    private bool _relaunchingUi;

    // 计数(内存缓存,避免每条记录 3 次同步 SQLite 查询拖慢 UI)
    private long _cacheTotal;
    private long _cacheToday;
    private DateTime _cacheDay;
    // M11:统计指标标题+数值同行显示,口径用 ToolTip 说明
    private readonly Label _lblSeq = new() { Font = Theme.FontBold, ForeColor = Theme.PrimaryDark, AutoSize = true, Text = "0" };
    private readonly Label _lblDuration = new() { Font = Theme.FontBold, ForeColor = Theme.PrimaryDark, AutoSize = true, Text = Tr("暂无记录") };
    private readonly ToolTip _tips = new();

    // R12:大状态灯(绿=自动运行且设备全通,红=设备断连,灰=待机),车间远距离一眼判读
    private readonly Label _lblLight = new() { Text = "●", Font = new Font("微软雅黑", 15F, FontStyle.Bold), AutoSize = true, Anchor = AnchorStyles.None, ForeColor = Color.Gray };
    private bool _plcUp;

    // M16:最近一次扫码卡片(操作员不开日志即可判读结果与下一步动作)
    private readonly Label _lblCardProduct = new() { Text = Tr("暂无记录"), AccessibleName = Tr("最新产品 ID") };
    private readonly Label _lblCardTime = new() { Font = Theme.FontNormal, ForeColor = Color.Gray, AutoSize = true, Text = Tr("暂无记录"), AccessibleName = Tr("时间") };
    private readonly Label _lblVerdict = new() { Text = Tr("暂无记录"), AccessibleName = Tr("扫码结果") };
    private readonly Label _lblScannerName = new() { Text = Tr("暂无记录"), AccessibleName = Tr("扫码设备") };

    private int _diagnosticUnreadErrors;

    // 主表
    private readonly DataGridView _grid = new();
    private readonly ComboBox _manualScannerSelector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly Label _manualScannerStatus = new()
    {
        Width = 240, Height = 30, AutoSize = false, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextMuted,
    };
    private Control? _manualScannerRow;
    private Control? _manualScanPage;
    private Control? _manualGridHost;
    private Button? _manualScanAction;
    private bool _loadingManualScanners;
    private readonly RichTextBox _rtbLog = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = Theme.SurfaceMuted,
        ForeColor = Theme.Text,
        Font = Theme.FontLog,
    };
    private Panel? _pageHost;
    private Panel _toolbar = new();
    private Control? _workbenchPage;
    private Control? _workbenchGridHost;
    private Form? _activePage;
    private string _activePageName = Tr("工作台");

    // 状态栏
    private readonly ToolStripStatusLabel _stUser = new() { Text = Tr("当前用户: -") };
    private readonly ToolStripStatusLabel _stStatus = new() { Text = Tr("状态: 待机") };
    private readonly ToolStripStatusLabel _stMode = new() { Text = Tr("模式: -") };
    private readonly ToolStripStatusLabel _stPlc = new() { Text = Tr("PLC: 未连接"), ForeColor = Theme.Danger };
    private readonly ToolStripStatusLabel _stScanner = new() { Text = Tr("扫码枪: -") };
    private readonly ToolStripStatusLabel _stVersion = new() { Text = Tr("版本号 ") + (typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "?"), ForeColor = Color.Gray, Alignment = ToolStripItemAlignment.Right };

    public MainForm(AppConfig cfg, Database db, bool requireLogin = true, WebhookDispatcher? webhook = null, bool restoreLanguageSettings = false)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        _cfg = cfg;
        _db = db;
        _webhook = webhook;
        _engine = new ScanEngine(cfg, db, () => Session.CurrentName);
        Logger.Logged += OnLoggerLogged;
        // Webhook 事件推送:每条扫码记录、每次 PLC 报警。只入队,不做网络操作,不占界面线程
        _engine.RecordSaved += record => webhook?.Publish(WebhookDispatcher.ScanRecorded, new
        {
            id = record.Id, scanTime = record.ScanTime.ToString("O"), barcode = record.Barcode,
            deviceId = record.DeviceId, channel = record.Channel, result = record.Result, @operator = record.Operator,
            duplicateTransmission = record.DuplicateTransmission, duplicateProduct = record.DuplicateProduct,
            duplicateOfId = record.DuplicateOfId,
        });
        _engine.AlarmRaised += message => webhook?.Publish(WebhookDispatcher.PlcAlarm, new { message });
        WireEngine();

        Text = Tr("扫码系统");
        Icon = Theme.ApplicationIcon;
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(1280, 640);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.FontNormal;
        BackColor = Theme.PageBg;

        BuildToolbar();
        BuildMainArea();
        BuildStatusBar();
        ConfigureTray();
        SimpleFormChrome.Apply(this, showMinimize: true, showMaximize: true);
        ApplyRoleVisibility();

        Load += (_, _) =>
        {
            _cacheTotal = _db.CountAll();
            _cacheToday = _db.CountToday();
            _cacheDay = DateTime.Today;
            RefreshCounters();
            LoadRecentHistory();
            UpdateUserLabel();
            _stMode.Text = _cfg.IsSim ? Tr("模式: 模拟") : Tr("模式: 真实");
        };
        FormClosing += (_, e) =>
        {
            if (_relaunchingUi) return; // 语言切换触发的关闭:护栏在 ToggleLanguage 里已经过了,不再询问
            if (_engine.IsAutoRunning)
            {
                if (ScanDialog.Show(this, Tr("自动模式运行中,确认停止并退出?"), Tr("确认"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                _engine.StopAuto();
            }
        };
        // M11:跨午夜后今日记录/序号随下一次事件自动重算;空闲时由定时器兜底刷新
        _dayTimer.Tick += (_, _) => { if (_cacheDay != DateTime.Today) RefreshCounters(); };
        _dayTimer.Start();
        // 语言切换会整窗重建:主窗体释放时停掉自己的计时器和扫码引擎,不依赖进程退出兜底
        Disposed += (_, _) =>
        {
            Logger.Logged -= OnLoggerLogged;
            _dayTimer.Dispose();
            _engine.Dispose();
        };
        Shown += (_, _) =>
        {
            if (requireLogin)
            {
                using var login = new LoginForm(_db);
                if (login.ShowDialog(this) != DialogResult.OK)
                {
                    Close();
                    return;
                }
                UpdateUserLabel();
                ApplyRoleVisibility();
            }
            if (restoreLanguageSettings && Session.IsAdmin)
            {
                _btnSettings.PerformClick();
                if (_activePage is SettingsForm settings) settings.ShowPage(ConfigSection.Runtime);
            }
            else if (_cfg.AutoStart) ToggleAuto();
        };
    }

    private void WireEngine()
    {
        void OnUi(Action a) => BeginInvoke(a);
        _engine.RecordSaved += rec => OnUi(() =>
        {
            _cacheTotal++;
            _cacheToday++;
            AddRecordRow(rec, true);
            RefreshCounters();
            UpdateScanCard(rec);
        });
        _engine.SequenceAdvanced += seq => OnUi(() => _lblSeq.Text = seq.ToString());
        _engine.AutoStateChanged += running => OnUi(() =>
        {
            _stStatus.Text = running ? Tr("状态: 自动运行中") : Tr("状态: 待机");
            _stStatus.ForeColor = running ? Theme.Success : Color.Gray;
            UpdateStatusLight();
        });
        _engine.PlcConnectedChanged += up => OnUi(() =>
        {
            _plcUp = up;
            _stPlc.Text = up ? Tr("PLC: 已连接") : Tr("PLC: 未连接");
            _stPlc.ForeColor = up ? Theme.Success : Theme.Danger;
            UpdateStatusLight();
        });
        _engine.ScannerConnectedChanged += (name, up) => OnUi(() =>
        {
            _scannerState[name] = up;
            var all = _scannerState.Count > 0 && _scannerState.Values.All(v => v);
            _stScanner.Text = Tr("扫码枪: ") + string.Join(" | ", _scannerState.Select(kv => $"{kv.Key}: {(kv.Value ? Tr("已连接") : Tr("未连接"))}"));
            _stScanner.ToolTipText = _stScanner.Text;
            _stScanner.ForeColor = all ? Theme.Success : Theme.Warning;
            UpdateManualScannerStatus();
            UpdateStatusLight();
        });
        _engine.CountersChanged += () => OnUi(() =>
        {
            RefreshCounters();
        });
    }

    // ---------- 布局 ----------

    private readonly Label _pausedNotice = new()
    {
        Text = Tr("设备已停止"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        BackColor = Color.FromArgb(212, 217, 223), ForeColor = Theme.Danger, Font = Theme.FontLarge,
    };

    private bool _softwarePaused;
    private bool _manualScanInProgress;
    private readonly Button _btnStop = new RoundedButton() { Text = Tr("停止") };
    private readonly Label _modeManual = new() { Text = Tr("手动") };
    private readonly Label _modeAuto = new() { Text = Tr("自动") };
    private readonly System.Windows.Forms.Timer _clockTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _dayTimer = new() { Interval = 30_000 };

    /// <summary>
    /// 把各按钮的期望宽度压进 <paramref name="budget"/>:放得下就原样返回,放不下就等比缩。
    /// 缩到 <paramref name="floor"/> 的按钮固定在该宽度,其余按钮分摊剩下的宽度;
    /// 全部缩到该宽度仍放不下时不再保底,整体等比缩。返回值之和不会超过预算——
    /// 工具栏因此不会比它的容器宽,最右的按钮在任何窗口宽度下都不会被裁掉。
    /// </summary>
    internal static int[] FitWidths(IReadOnlyList<int> preferred, int budget, int floor)
    {
        var widths = preferred.ToArray();
        int total = widths.Sum();
        if (total <= budget || total <= 0) return widths;
        var pinned = new bool[widths.Length];
        double scale = (double)budget / total;
        for (var i = 0; i < widths.Length; i++) pinned[i] = widths[i] * scale < floor;
        while (pinned.Any(p => p))
        {
            int freeBudget = budget - pinned.Count(p => p) * floor, freeWidth = 0;
            for (var i = 0; i < widths.Length; i++)
                if (!pinned[i]) freeWidth += widths[i];
            if (freeBudget <= 0)
            {
                // 保底的按钮自己就超出了预算:去掉保底,整体等比缩
                Array.Fill(pinned, false);
                scale = (double)budget / total;
                break;
            }
            if (freeWidth <= 0) break;
            scale = (double)freeBudget / freeWidth;
            var changed = false;
            for (var i = 0; i < widths.Length; i++)
                if (!pinned[i] && widths[i] * scale < floor) { pinned[i] = true; changed = true; }
            if (!changed) break;
        }
        for (var i = 0; i < widths.Length; i++)
            widths[i] = Math.Max(1, pinned[i] ? floor : (int)Math.Floor(widths[i] * scale));
        return widths;
    }

    private void BuildToolbar()
    {
        var toolbar = new BufferedPanel { Dock = DockStyle.Top, Height = 74, Padding = new Padding(9, 6, 9, 6) };
        toolbar.Paint += (_, e) => Theme.PaintGradient(e.Graphics, toolbar.ClientRectangle, "#F5F5F5", "#E5E6E8");
        var tools = new BufferedFlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        _btnAuto.Text = Tr("启动自动");
        foreach (var (button, symbol, width) in new[]
        {
            (_btnAuto, "▶", 92), (_btnStop, "■", 92), (_btnManual, "▥", 92),
            (_btnRecords, "▤", 92), (_btnDashboard, "▥", 92), (_btnSettings, "⚙", 92), (_btnUsers, "♙", 92),
            (_btnLogs, "▤", 76), (_btnDiagnostics, "✚", 94), (_btnSwitch, "♙", 92),
        })
        {
            Theme.StyleTool(button);
            button.Size = new Size(width, 50);
            button.Margin = new Padding(0, 0, 4, 0);
            if (button is RoundedButton rounded)
            {
                rounded.ToolSymbol = symbol;
                rounded.ToolSymbolColor = button == _btnAuto ? Theme.Success
                    : button == _btnStop ? Theme.Danger : Theme.PrimaryDark;
            }
            tools.Controls.Add(button);
        }
        _btnStop.AccessibleDescription = Tr("停止或复位软件扫码。复位后需另行启动。");
        _btnStop.Click += (_, _) =>
        {
            ReturnToWorkbench();
            if (_softwarePaused)
            {
                _softwarePaused = false;
                Logger.Info("软件扫码已复位，等待操作");
            }
            else
            {
                _softwarePaused = true;
                if (_engine.IsAutoRunning) ToggleAuto();
                Logger.Warn("软件扫码已停止");
            }
            UpdateStatusLight();
        };

        var summary = new TableLayoutPanel
        {
            Dock = DockStyle.Right, Width = 200, RowCount = 2, ColumnCount = 3, Padding = new Padding(7, 2, 7, 4),
            BackColor = Theme.SurfaceMuted, BorderStyle = BorderStyle.FixedSingle,
        };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 17));
        summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        var modeLabel = SummaryLabel(Tr("运行模式"));
        summary.Controls.Add(modeLabel, 0, 0);
        summary.SetColumnSpan(modeLabel, 2);
        summary.Controls.Add(SummaryLabel(Tr("设备状态")), 2, 0);
        foreach (var button in new[] { _modeManual, _modeAuto })
        {
            button.AutoSize = false;
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.Font = Theme.FontSmall;
            button.Dock = DockStyle.Fill;
            button.Margin = Padding.Empty;
            button.Padding = Padding.Empty;
            button.AutoEllipsis = true;
        }
        _lblLight.AutoSize = false;
        _lblLight.Dock = DockStyle.Fill;
        _lblLight.Font = Theme.FontSmall;
        _lblLight.TextAlign = ContentAlignment.MiddleCenter;
        _lblLight.Margin = Padding.Empty;
        summary.Controls.Add(_modeManual, 0, 1);
        summary.Controls.Add(_modeAuto, 1, 1);
        summary.Controls.Add(_lblLight, 2, 1);

        static Label SummaryLabel(string text) => new()
        {
            Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.FontSmall, ForeColor = Theme.TextMuted, AutoEllipsis = true,
        };

        var clock = new ClockPanel { Dock = DockStyle.Right, Width = 160, BackColor = Color.Transparent, AccessibleName = Tr("当前时间") };
        var clockTime = DateTime.Now;
        bool largeToolbar = false;
        clock.Paint += (_, e) =>
        {
            int digitWidth = largeToolbar ? 26 : 20;
            int separatorWidth = largeToolbar ? 12 : 9;
            int digitHeight = largeToolbar ? 42 : 34;
            int dateHeight = largeToolbar ? 26 : 20;
            int x = (clock.Width - (6 * digitWidth + 2 * separatorWidth + 14)) / 2;
            int y = (clock.Height - digitHeight + dateHeight) / 2;
            TextRenderer.DrawText(e.Graphics, clockTime.ToString(Tr("yyyy年MM月dd日"), FormatCulture), largeToolbar ? WideToolFont : SidebarFont,
                new Rectangle(0, y - dateHeight, clock.Width, dateHeight), Theme.Text,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            foreach (var digit in clockTime.ToString("HH:mm:ss"))
            {
                var colon = digit == ':';
                var box = new Rectangle(x, y, colon ? separatorWidth : digitWidth, digitHeight);
                if (!colon) Theme.PaintGradient(e.Graphics, box, "#4774BC", "#274F94");
                TextRenderer.DrawText(e.Graphics, digit.ToString(), largeToolbar ? WideClockFont : Theme.FontClock, box,
                    colon ? Theme.PrimaryDark : Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                x += box.Width + 2;
            }
        };
        _clockTimer.Tick += (_, _) =>
        {
            var next = DateTime.Now;
            _clockTimer.Interval = 1000 - next.Millisecond;
            if (next.Ticks / TimeSpan.TicksPerSecond == clockTime.Ticks / TimeSpan.TicksPerSecond) return;
            clockTime = next;
            clock.AccessibleDescription = next.ToString("yyyy-MM-dd HH:mm:ss");
            clock.Invalidate();
        };
        _clockTimer.Start();
        Disposed += (_, _) => _clockTimer.Dispose();
        toolbar.Controls.Add(tools);
        var summaryHost = new Panel { Dock = DockStyle.Right, Width = 208, Padding = new Padding(4, 1, 4, 0), BackColor = Color.Transparent };
        summary.Dock = DockStyle.Top;
        summary.Height = 51;
        summaryHost.Controls.Add(summary);
        toolbar.Controls.Add(summaryHost);
        toolbar.Controls.Add(clock);
        void FitToolbar()
        {
            if (tools.ClientSize.Width < 1) return;
            var buttons = tools.Controls.Cast<Button>().Where(button => button.Visible).ToArray();
            if (buttons.Length == 0) return;
            int height = Math.Max(1, tools.ClientSize.Height);
            summaryHost.Padding = new Padding(4, Math.Max(0, (height - summary.Height) / 2), 4, 0);
            int avail = tools.ClientSize.Width;
            int even = Math.Max(1, avail / buttons.Length - 4);
            Font FontFor(int width) => largeToolbar ? ExtraWideToolFont : width >= 110 ? WideToolFont : width >= 84 ? StatusFont : Theme.FontSmall;
            void ApplyButtonLayout(Font font)
            {
                tools.SuspendLayout();
                try
                {
                    foreach (Button button in buttons)
                    {
                        button.Size = new Size(even, height);
                        button.Font = font;
                        button.Margin = new Padding(0, 0, 4, 0);
                    }
                }
                finally
                {
                    tools.ResumeLayout(true);
                }
                tools.Invalidate(true);
                toolbar.Invalidate(true);
            }
            // 图标和文字一起画在按钮里,估宽时把符号宽度算进去(见 RoundedButton.OnPaint);
            // 两侧各留 8px 内边距,短文字的按钮不至于把字顶在边上
            int Preferred(Button button, Font font)
            {
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
                int label = TextRenderer.MeasureText(button.Text, font, Size.Empty, flags).Width;
                if (button is not RoundedButton rounded || rounded.ToolSymbol.Length == 0)
                    return Math.Clamp(label + 16, 52, largeToolbar ? 336 : 168);
                // 按钮达到一定宽度时图标会换大号字体(见 RoundedButton.OnPaint),先按小图标估一遍,够宽再按大图标重估
                int icon = TextRenderer.MeasureText(rounded.ToolSymbol, Theme.ToolIconFont, Size.Empty, flags).Width;
                var width = Math.Clamp(label + icon + 16, 52, largeToolbar ? 336 : 168);
                if (width < 110) return width;
                icon = TextRenderer.MeasureText(rounded.ToolSymbol, Theme.LargeToolIconFont, Size.Empty, flags).Width;
                return Math.Clamp(label + icon + 18, 52, largeToolbar ? 336 : 168);
            }
            if (buttons.All(button => Preferred(button, FontFor(even)) <= even))
            {
                // 均分宽度放得下所有文字:保持等分布局。按钮宽度已按"每钮 4px 间距"扣减(even = avail / N - 4),
                // 这里不能再加间距:加回的正是扣掉的那部分,会让整行超出工具栏,最后一个按钮被右边界裁掉
                ApplyButtonLayout(FontFor(even));
                return;
            }
            // 文字更长的语言(英文)放不下:从大到小试字号,按每个按钮文字的实测宽度分配,
            // 多余的空间均摊到按钮间距上,避免行尾留一大块空隙;放不下就压缩宽度(见 FitWidths)
            foreach (var tier in new[] { WideToolFont, StatusFont, Theme.FontSmall })
            {
                if (buttons.Any(button => Preferred(button, tier) > even)) continue;
                ApplyButtonLayout(tier);
                return;
            }
            ApplyButtonLayout(FontFor(even));
        }
        toolbar.SizeChanged += (_, _) =>
        {
            bool expand = toolbar.Width >= 2200;
            if (largeToolbar == expand) return;
            largeToolbar = expand;
            toolbar.SuspendLayout();
            toolbar.Height = expand ? 94 : 74;
            summary.Width = expand ? 262 : 200;
            summaryHost.Width = expand ? 270 : 208;
            summary.Height = expand ? 68 : 51;
            summary.RowStyles[0].Height = expand ? 24 : 17;
            summary.RowStyles[1].Height = expand ? 34 : 25;
            foreach (Control item in summary.Controls) item.Font = expand ? WideToolFont : Theme.FontSmall;
            clock.Width = expand ? 210 : 160;
            clock.Invalidate();
            toolbar.ResumeLayout();
            FitToolbar();
        };
        tools.SizeChanged += (_, _) => FitToolbar();
        tools.VisibleChanged += (_, _) => FitToolbar();
        foreach (Button button in tools.Controls)
            button.VisibleChanged += (_, _) => FitToolbar();
        _toolbar = toolbar;
        UpdateStatusLight();

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape || (_activePage == null && _activePageName != Tr("手动扫码"))) return;
            if (_activePage?.ActiveControl is ComboBox { DroppedDown: true }) return;
            e.SuppressKeyPress = true;
            ShowWorkbench();
        };
        _btnAuto.Click += (_, _) => { ReturnToWorkbench(); ToggleAuto(); };
        _btnManual.Click += (_, _) => ShowManualScanPage();
        _btnRecords.Click += (_, _) => ShowEmbeddedPage(Tr("生产记录"), () => new RecordsForm(_db, _cfg.Storage.CsvDir));
        _btnDashboard.Click += (_, _) => ShowEmbeddedPage(Tr("数据看板"), () => new DashboardForm(_db));
        _btnSettings.Click += (_, _) =>
        {
            // M8:操作层校验(界面入口按角色隐藏,此处兜底)
            if (!Session.IsEngineerOrAbove)
            {
                ScanDialog.Show(this, Tr("权限不足:参数设置需要工程师及以上角色"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // M1:自动运行中拒绝改参数(避免 PLC 侧热生效、扫码枪侧冻结的错配)
            if (_engine.IsAutoRunning)
            {
                ScanDialog.Show(this, Tr("自动运行中,请先停止后再修改参数"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ShowEmbeddedPage(Tr("参数设置"), () =>
            {
                var settings = new SettingsForm(_cfg, _db, _webhook);
                settings.LanguageChanged += RequestLanguageRelaunch;
                return settings;
            });
        };
        _btnUsers.Click += (_, _) => ShowEmbeddedPage(Tr("用户管理"), () => new UserManageForm(_db));
        _btnLogs.Click += (_, _) => ShowEmbeddedPage(Tr("日志"), () => new LogForm());
        _btnDiagnostics.Click += (_, _) =>
        {
            Logger.Info("打开诊断页面");
            _diagnosticUnreadErrors = 0;
            RefreshDiagnosticsButton();
            using var f = new DiagnosticsForm(ReadDeviceStatus);
            f.ShowDialog(this);
        };
        _btnSwitch.Click += (_, _) =>
        {
            Logger.Info("切换用户");
            using var f = new LoginForm(_db, switchingUser: true);
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                UpdateUserLabel();
                ApplyRoleVisibility();
                if (_activePageName == Tr("手动扫码") && !Session.IsEngineerOrAbove) ShowWorkbench();
                if ((_activePageName == Tr("参数设置") && !Session.IsAdmin)   // 参数页只允许管理员编辑,换成其他角色即关闭
                    || (_activePageName == Tr("用户管理") && !Session.IsAdmin))
                    ShowWorkbench();
            }
        };
    }

    private void RequestLanguageRelaunch()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            _relaunchingUi = true;
            UiRelaunchRequested?.Invoke();
            Close();
        });
    }

    /// <summary>
    /// 工具栏右侧的语言切换按钮:点击后把新语言写进配置并整窗重建,立即生效。
    /// 文案都在构造时取好,逐个控件改写既容易漏又容易错,重建主窗体最可靠;
    /// 引擎、计时器、托盘随旧窗体释放,数据与登录状态不变,页面回到工作台。
    /// </summary>
    private void ToggleLanguage()
    {
        if (_manualScanInProgress)
        {
            _tips.Show(Tr("请等待本次手动扫码结束"), this, 0, 0, 1600);
            return;
        }
        if (_engine.IsAutoRunning)
        {
            ScanDialog.Show(this, Tr("自动运行中，请先停止后再切换界面语言"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_activePage is SettingsForm { Visible: true } settings && settings.HasUnsavedChanges &&
            ScanDialog.Show(this, Tr("参数设置还有未保存的修改，确定放弃并切换语言？"), Tr("未保存的修改"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        var next = Strings.Language == "en" ? "zh-CN" : "en";
        _cfg.Language = next;
        try { _cfg.Save(); }
        catch (Exception ex) { Logger.Warn("保存语言设置失败,本次仅切换不持久: " + ex.Message); }
        Logger.WritePublic(LogLevel.Info, $"界面语言切换: {Session.CurrentName} 切换为 {(next == "en" ? "英文" : "中文")}");
        _relaunchingUi = true;
        UiRelaunchRequested?.Invoke();
        Close();
    }

    private IReadOnlyList<(string Device, string State, Color Color)> ReadDeviceStatus()
    {
        var status = new List<(string Device, string State, Color Color)>
        {
            ("PLC / Mitsubishi MC 3E", _plcUp ? Tr("已连接") : Tr("未连接"), _plcUp ? Theme.Success : Theme.Danger),
            (Tr("SQLite 生产追溯数据库"), Tr("已打开"), Theme.Success),
            (Tr("运行环境"), _cfg.IsSim ? Tr("模拟模式") : Tr("真实设备"), _cfg.IsSim ? Theme.Warning : Theme.Success),
        };
        status.AddRange(_scannerState.Select(item => (
            item.Key, item.Value ? Tr("已连接") : Tr("未连接"), item.Value ? Theme.Success : Theme.Danger)));
        return status;
    }

    private void ReturnToWorkbench()
    {
        if (_activePage != null || _activePageName == Tr("手动扫码")) ShowWorkbench();
    }

    private void BuildMainArea()
    {
        var workArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        workArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workArea.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        workArea.Resize += (_, _) =>
        {
            var width = Math.Clamp(workArea.ClientSize.Width / 4, 330, 520);
            workArea.ColumnStyles[1].Width = width;
        };
        _pageHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.PageBg, Margin = Padding.Empty };
        workArea.Controls.Add(_pageHost, 0, 0);

        var sidebar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(1, 0, 0, 0), BackColor = Theme.Border };
        var details = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = 200, Padding = new Padding(15, 6, 15, 5),
            ColumnCount = 2, RowCount = 5, BackColor = Theme.SurfaceMuted,
        };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddDetail(Tr("最新产品 ID"), _lblCardProduct, 0);
        AddDetail(Tr("扫码结果"), _lblVerdict, 1);
        AddDetail(Tr("扫码设备"), _lblScannerName, 2);
        _lblSeq.AccessibleName = Tr("今日成功序号");
        AddDetail(Tr("今日成功序号"), _lblSeq, 3);
        _lblDuration.AccessibleName = Tr("最近扫码耗时");
        AddDetail(Tr("最近扫码耗时"), _lblDuration, 4);
        details.CellPaint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
        };

        void AddDetail(string caption, Control value, int row)
        {
            details.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
            details.Controls.Add(new Label { Text = caption, BackColor = Theme.SurfaceMuted, Font = Theme.FontSmall, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 0, 1) }, 0, row);
            value.Dock = DockStyle.Fill;
            value.Margin = new Padding(0, 0, 0, 1);
            value.Font = Theme.FontSmall;
            if (value is Label label)
            {
                label.AutoSize = false;
                label.AutoEllipsis = true;
                label.TextAlign = ContentAlignment.MiddleCenter;
                label.Padding = Padding.Empty;
            }
            details.Controls.Add(value, 1, row);
        }

        var logHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceMuted, Padding = new Padding(8, 9, 8, 0) };
        _rtbLog.BackColor = Theme.SurfaceMuted;
        _rtbLog.Font = SidebarFont;
        _rtbLog.BorderStyle = BorderStyle.None;
        _rtbLog.Dock = DockStyle.Fill;
        logHost.Controls.Add(_rtbLog);
        sidebar.Controls.Add(logHost);
        sidebar.Controls.Add(details);
        workArea.Controls.Add(sidebar, 1, 0);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.BackgroundColor = Theme.PageBg;
        _grid.BorderStyle = BorderStyle.None;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.GridHead;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.FontSmall;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.GridHead;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.ColumnHeadersHeight = 32;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.DefaultCellStyle.Font = Theme.FontSmall;
        _grid.DefaultCellStyle.SelectionBackColor = ColorTranslator.FromHtml("#96C8E8");
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        _grid.DefaultCellStyle.ForeColor = Theme.Text;
        _grid.DefaultCellStyle.BackColor = Theme.PanelBg;
        _grid.DefaultCellStyle.Padding = new Padding(6, 2, 6, 2);
        _grid.RowTemplate.Height = 30;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.GridColor = Theme.Border;

        _grid.Columns.Add(Col("id", "ID", 44, 8, 44));
        _grid.Columns.Add(Col("time", Tr("时间"), 210, 24, 210));
        _grid.Columns.Add(Col("barcode", Tr("产品 ID"), 220, 22, 130));
        _grid.Columns.Add(Col("channel", Tr("扫码枪"), 120, 21, 120));
        _grid.Columns.Add(Col("duration", Tr("耗时(ms)"), 90, 10, 80));
        _grid.Columns.Add(Col("duplicate", Tr("重复类型"), 112, 12, 92));
        _grid.Columns.Add(Col("result", Tr("结果"), 60, 10, 60));
        _grid.Columns.Add(Col("operator", Tr("操作员"), 90, 15, 90));
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0)
                e.ToolTipText = Convert.ToString(_grid[e.ColumnIndex, e.RowIndex].Value);
        };
        _grid.CellFormatting += GridFormatting;
        _grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex != -1 || e.ColumnIndex < 0 || e.Graphics is null) return;
            Theme.PaintGradient(e.Graphics, e.CellBounds, "#F6F6F6", "#DEDFE1");
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Border | DataGridViewPaintParts.ContentForeground);
            e.Handled = true;
        };

        var records = new Panel { Dock = DockStyle.Fill, BackColor = Theme.PageBg };
        _workbenchGridHost = records;
        var scannerLabel = new Label
        {
            Text = Tr("当前扫码器"), AutoSize = true, ForeColor = Theme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _manualScannerSelector.AccessibleName = Tr("当前扫码器");
        _manualScannerSelector.Font = Theme.FontSmall;
        _manualScannerSelector.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingManualScanners || _manualScannerSelector.SelectedItem is not ManualScannerItem selected) return;
            Logger.Info($"手动扫码器选择：{selected.Name}");
            _cfg.LastManualScannerId = selected.DeviceId;
            try { _cfg.Save(); }
            catch (Exception ex) { Logger.Warn("淇濆瓨鎵嬪姩鎵爜鍣ㄩ€夋嫨澶辫触: " + ex.Message); }
            UpdateManualScannerStatus();
        };
        var scannerSelectionRow = new Panel
        {
            Dock = DockStyle.Top, Height = 44, Padding = new Padding(6, 4, 6, 4), BackColor = Theme.PanelBg,
        };
        scannerSelectionRow.Controls.Add(Theme.MakeControlRow(DockStyle.Fill, 36, Theme.PanelBg, false,
            scannerLabel, _manualScannerSelector, _manualScannerStatus));
        _manualScannerRow = scannerSelectionRow;
        RefreshManualScannerChoices();
        records.Controls.Add(_grid);
        _pageHost.Controls.Add(_pausedNotice);
        _pausedNotice.BringToFront();
        _pausedNotice.Visible = _softwarePaused;
        _workbenchPage = records;
        _manualScanPage = BuildManualScanPage(scannerSelectionRow);
        _pageHost.Controls.Add(records);
        var workspace = new Panel { Dock = DockStyle.Fill };
        workspace.Controls.Add(workArea);
        workspace.Controls.Add(_toolbar);
        Controls.Add(workspace);
    }

    private Control BuildManualScanPage(Control scannerSelectionRow)
    {
        var page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24), BackColor = Theme.PageBg };
        var card = new RoundedPanel
        {
            Dock = DockStyle.Top, Height = 174, Padding = new Padding(18),
            BackColor = Theme.PanelBg, BorderColor = Theme.Border,
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.PanelBg,
            Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = Tr("手动扫码"), Dock = DockStyle.Fill, Font = Theme.FontBold,
            ForeColor = Theme.PrimaryDark, TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 0);
        scannerSelectionRow.Dock = DockStyle.Fill;
        scannerSelectionRow.Margin = Padding.Empty;
        layout.Controls.Add(scannerSelectionRow, 0, 1);
        _manualScanAction = Theme.MakeButton(Tr("开始扫码"), Theme.Primary, Color.White, 140);
        _manualScanAction.Height = 38;
        _manualScanAction.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        _manualScanAction.Click += async (_, _) => await ManualScan();
        var actionRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.PanelBg };
        actionRow.Controls.Add(_manualScanAction);
        _manualScanAction.Location = new Point(Math.Max(0, actionRow.ClientSize.Width - _manualScanAction.Width), 4);
        actionRow.SizeChanged += (_, _) =>
            _manualScanAction.Location = new Point(Math.Max(0, actionRow.ClientSize.Width - _manualScanAction.Width), 4);
        layout.Controls.Add(actionRow, 0, 2);
        card.Controls.Add(layout);
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            BackColor = Theme.PageBg, Margin = Padding.Empty,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, card.Height));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _manualGridHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.PageBg, Margin = new Padding(0, 12, 0, 0) };
        content.Controls.Add(card, 0, 0);
        content.Controls.Add(_manualGridHost, 0, 1);
        page.Controls.Add(content);
        return page;
    }

    private void MoveMainGridTo(Control? host)
    {
        if (host == null || ReferenceEquals(_grid.Parent, host)) return;
        _grid.Parent?.Controls.Remove(_grid);
        _grid.Dock = DockStyle.Fill;
        host.Controls.Add(_grid);
    }

    private void ShowManualScanPage()
    {
        if (_activePageName != Tr("手动扫码")) Logger.Info("打开页面：手动扫码");
        if (_pageHost == null || _manualScanPage == null || _softwarePaused) return;
        if (_activePageName == Tr("手动扫码")) return;
        if (!Session.IsEngineerOrAbove)
        {
            ScanDialog.Show(this, Tr("权限不足:手动扫码需要工程师及以上角色"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_engine.IsAutoRunning)
        {
            ScanDialog.Show(this, Tr("自动运行中，请先停止后再手动扫码"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!ConfirmLeavingSettings()) return;
        if (_activePage != null)
        {
            _activePage.Dispose();
            _activePage = null;
        }
        foreach (var control in _pageHost.Controls.Cast<Control>().ToArray())
        {
            if (control == _pausedNotice) continue;
            if (control == _workbenchPage || control == _manualScanPage) _pageHost.Controls.Remove(control);
            else control.Dispose();
        }
        RefreshManualScannerChoices();
        MoveMainGridTo(_manualGridHost);
        _pageHost.Controls.Add(_manualScanPage);
        _activePageName = Tr("手动扫码");
        UpdatePausedContent();
        UpdatePageButtons();
    }

    /// <summary>参数设置页有未保存的修改时先确认,避免切换页面时静默丢弃。</summary>
    private bool ConfirmLeavingSettings()
    {
        if (_softwarePaused || _activePage is not SettingsForm { Visible: true } settings) return true;
        if (!settings.HasUnsavedChanges) return true;
        return ScanDialog.Show(this, Tr("参数设置还有未保存的修改，确定放弃并离开？"), Tr("未保存的修改"),
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    private void ShowWorkbench()
    {
        if (_pageHost == null || _workbenchPage == null) return;
        if (!ConfirmLeavingSettings()) return;
        if (_activePage != null)
        {
            _activePage.Dispose();
            _activePage = null;
        }
        foreach (var control in _pageHost.Controls.Cast<Control>().ToArray())
        {
            if (control == _pausedNotice) continue;
            if (control == _workbenchPage || control == _manualScanPage) _pageHost.Controls.Remove(control);
            else control.Dispose();
        }
        MoveMainGridTo(_workbenchGridHost);
        _pageHost.Controls.Add(_workbenchPage);
        RefreshManualScannerChoices();
        ScrollToLatestRecord();
        UpdatePausedContent();
        _activePageName = Tr("工作台");
        UpdatePageButtons();
        Text = Tr("扫码系统");
    }

    private void ShowEmbeddedPage(string name, Func<Form> create)
    {
        if (_activePageName != name) Logger.Info($"打开页面：{name}");
        if (_pageHost == null || _softwarePaused) return;
        if (_activePageName == name) return;
        if (!ConfirmLeavingSettings()) return;
        RefreshManualScannerChoices();
        var page = create();
        _activePage?.Dispose();
        SimpleFormChrome.Remove(page);
        page.MinimumSize = Size.Empty;
        page.TopLevel = false;
        page.FormBorderStyle = FormBorderStyle.None;
        page.Dock = DockStyle.Fill;
        page.AutoScaleMode = AutoScaleMode.Dpi;
        foreach (var control in _pageHost.Controls.Cast<Control>().ToArray())
        {
            if (control == _pausedNotice) continue;
            if (control == _workbenchPage || control == _manualScanPage) _pageHost.Controls.Remove(control);
            else control.Dispose();
        }
        _pageHost.Controls.Add(page);
        page.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_activePage, page))
                BeginInvoke(() =>
                {
                    if (ReferenceEquals(_activePage, page)) ShowWorkbench();
                });
        };
        _activePage = page;
        _activePageName = name;
        page.Show();
        UpdatePausedContent();
        UpdatePageButtons();
    }

    private sealed class ClockPanel : Panel
    {
        public ClockPanel() => DoubleBuffered = true;
    }

    private NotifyIcon? _trayIcon;

    private void ConfigureTray()
    {
        if (Icon == null) return;
        var menu = new ContextMenuStrip();
        var tray = _trayIcon = new NotifyIcon { Icon = Icon, Text = Tr("扫码系统"), ContextMenuStrip = menu };
        var previous = FormWindowState.Normal;
        void Restore()
        {
            tray.Visible = false;
            Show();
            WindowState = previous;
            Activate();
        }
        menu.Items.Add(Tr("恢复"), null, (_, _) => Restore());
        menu.Items.Add(Tr("退出"), null, (_, _) => Close());
        tray.DoubleClick += (_, _) => { Logger.Info("从系统托盘恢复主窗口"); Restore(); };
        Resize += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized)
            {
                previous = WindowState;
                return;
            }
            tray.Visible = true;
            Hide();
        };
        Disposed += (_, _) => { tray.Dispose(); menu.Dispose(); };
    }

    private void UpdatePausedContent()
    {
        if (_pageHost == null) return;
        foreach (Control content in _pageHost.Controls)
            if (content != _pausedNotice) content.Visible = !_softwarePaused;
        _pausedNotice.Visible = _softwarePaused;
        if (_softwarePaused) _pausedNotice.BringToFront();
    }

    private void UpdatePageButtons()
    {
        foreach (var button in new[] { _btnRecords, _btnSettings, _btnUsers, _btnDashboard, _btnLogs })
            button.BackColor = button.Text == _activePageName ? Theme.PrimarySoft : Theme.PanelBg;
        _btnManual.BackColor = _manualScanInProgress || _activePageName == Tr("手动扫码")
            ? Theme.PrimarySoft : Theme.PanelBg;
    }

    private static DataGridViewTextBoxColumn Col(string name, string header, int width, float fillWeight, int minWidth)
    {
        return new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            Width = width,
            MinimumWidth = minWidth,
            AutoSizeMode = fillWeight > 0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            FillWeight = fillWeight > 0 ? fillWeight : 100,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
    }

    private void BuildStatusBar()
    {
        var strip = new StatusStrip { SizingGrip = false, AutoSize = false, Height = 32, BackColor = Theme.GridHead, Font = StatusFont, ShowItemToolTips = true };
        var segments = new[]
        {
            (_stUser, 250),
            (_stStatus, 170),
            (_stMode, 130),
            (_stPlc, 140),
            (_stScanner, 420),
        };
        foreach (var (item, width) in segments)
        {
            item.AutoSize = false;
            item.Width = width;
            item.Padding = new Padding(8, 2, 8, 2);
            item.BorderSides = ToolStripStatusLabelBorderSides.Right;
            item.TextAlign = ContentAlignment.MiddleCenter;
        }
        strip.Items.AddRange([_stUser, _stStatus, _stMode, _stPlc, _stScanner, new ToolStripStatusLabel { Spring = true }, _stVersion]);
        Controls.Add(strip);
    }

    // ---------- 业务 ----------

    private void ToggleAuto()
    {
        if (_manualScanInProgress)
        {
            _tips.Show(Tr("请等待本次手动扫码结束"), _btnAuto, 0, _btnAuto.Height, 1600);
            return;
        }
        if (_softwarePaused && !_engine.IsAutoRunning) return;
        try
        {
            if (_engine.IsAutoRunning)
            {
                _engine.StopAuto();
            }
            else
            {
                _scannerState.Clear();
                ClearWorkbenchSelection();
                _engine.StartAuto();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("启动/停止自动失败", ex);
        }
    }

    private async Task ManualScan()
    {
        if (_softwarePaused || _manualScanInProgress) return;
        // M8:操作层校验(界面入口按角色隐藏,此处兜底)
        if (!Session.IsEngineerOrAbove)
        {
            ScanDialog.Show(this, Tr("权限不足:手动扫码需要工程师及以上角色"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_engine.IsAutoRunning)
        {
            Logger.Warn("手动扫码被拒绝：自动运行中，需先停止自动");
            // M10:与参数修改拦截保持一致的提示方式;MessageBox 归属主窗口且模态,
            // 弹窗期间主窗口被禁用,连续点击不会堆叠多个提示
            ScanDialog.Show(this, Tr("自动运行中，请先停止后再手动扫码"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_manualScannerSelector.SelectedItem is not ManualScannerItem selected)
        {
            ScanDialog.Show(this, Tr("请选择一个已启用的扫码器"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!_cfg.Scanners.Any(scanner => scanner.Enabled && scanner.DeviceId == selected.DeviceId))
        {
            RefreshManualScannerChoices();
            ScanDialog.Show(this, Tr("请选择一个已启用的扫码器"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _manualScanInProgress = true;
        UpdateStatusLight();
        try
        {
            await _engine.ManualScanOnce(selected.DeviceId);
        }
        catch (Exception ex)
        {
            Logger.Error("手动扫码失败", ex);
        }
        finally
        {
            _manualScanInProgress = false;
            UpdateStatusLight();
        }
    }

    private void RefreshManualScannerChoices()
    {
        var enabled = _cfg.Scanners.Where(scanner => scanner.Enabled).ToArray();
        var selectedId = _cfg.LastManualScannerId;
        if (!enabled.Any(scanner => scanner.DeviceId == selectedId))
            selectedId = enabled.FirstOrDefault()?.DeviceId ?? "";

        _loadingManualScanners = true;
        try
        {
            _manualScannerSelector.BeginUpdate();
            _manualScannerSelector.Items.Clear();
            foreach (var scanner in enabled)
                _manualScannerSelector.Items.Add(new ManualScannerItem(scanner.DeviceId, scanner.Name));
            _manualScannerSelector.SelectedItem = _manualScannerSelector.Items.Cast<ManualScannerItem>()
                .FirstOrDefault(scanner => scanner.DeviceId == selectedId);
            _manualScannerSelector.Enabled = enabled.Length > 0 && !_softwarePaused;
            if (selectedId.Length > 0) _cfg.LastManualScannerId = selectedId;
        }
        finally
        {
            _manualScannerSelector.EndUpdate();
            _loadingManualScanners = false;
        }
        if (_manualScannerRow != null) _manualScannerRow.Visible = Session.IsEngineerOrAbove;
        if (_manualScanAction != null)
            _manualScanAction.Enabled = !_softwarePaused && !_manualScanInProgress && !_engine.IsAutoRunning && enabled.Length > 0;
        UpdateManualScannerStatus();
    }

    private void UpdateManualScannerStatus()
    {
        var selected = _manualScannerSelector.SelectedItem as ManualScannerItem;
        if (selected == null)
        {
            _manualScannerStatus.Text = Tr("没有已启用的扫码器");
            _manualScannerStatus.ForeColor = Theme.Warning;
            return;
        }

        if (!_scannerState.TryGetValue(selected.Name, out var isConnected))
        {
            _manualScannerStatus.Text = Tr("连接状态待确认");
            _manualScannerStatus.ForeColor = Theme.TextMuted;
            return;
        }
        _manualScannerStatus.Text = isConnected ? Tr("已连接") : Tr("未连接");
        _manualScannerStatus.ForeColor = isConnected ? Theme.Success : Theme.Warning;
    }

    private sealed record ManualScannerItem(string DeviceId, string Name)
    {
        public override string ToString() => Name;
    }

    private void RefreshCounters()
    {
        // M11:跨天后以数据库为准重算,避免今日记录停留在昨天的缓存值
        if (_cacheDay != DateTime.Today)
        {
            _cacheDay = DateTime.Today;
            _cacheTotal = _db.CountAll();
            _cacheToday = _db.CountToday();
        }
        _tips.SetToolTip(_lblSeq, TrF("今日记录：{0}，累计记录：{1}", _cacheToday, _cacheTotal));
        _lblSeq.Text = _db.GetTodaySequence().ToString();
    }

    private void LoadRecentHistory()
    {
        _grid.Rows.Clear();
        // Load the newest records across all dates; insert oldest-to-newest so
        // the table keeps the same newest-first order as live scan updates.
        var recent = _db.QueryRecentRecords(500);
        foreach (var r in recent.OrderBy(r => r.Id))
            AddRecordRow(r, true);
        if (recent.Count > 0) UpdateScanCard(recent[0]);
        ClearWorkbenchSelection();
    }

    private void AddRecordRow(ScanRecord r, bool top)
    {
        var idx = top ? 0 : _grid.Rows.Count;
        if (top && _grid.Rows.Count > 0 && Convert.ToInt64(_grid.Rows[0].Cells["id"].Value) == r.Id) return;
        if (_grid.Rows.Cast<DataGridViewRow>().Any(row => Convert.ToInt64(row.Cells["id"].Value) == r.Id)) return;
        _grid.Rows.Insert(idx, r.Id, r.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"), r.Barcode, r.Channel, r.DurationMs,
            DuplicateStatus(r), r.Result, r.Operator);
        // M12:预览最多保留 500 条,更早的记录去「生产记录」窗口查看
        while (_grid.Rows.Count > 500) _grid.Rows.RemoveAt(_grid.Rows.Count - 1);
        if (top && _engine.IsAutoRunning)
        {
            ClearWorkbenchSelection();
            ScrollToLatestRecord(force: ReferenceEquals(_grid.Parent, _manualGridHost));
        }
        else if (top && ReferenceEquals(_grid.Parent, _manualGridHost))
        {
            ScrollToLatestRecord(force: true);
        }
    }

    private void ClearWorkbenchSelection()
    {
        if (_grid.IsDisposed || _grid.Rows.Count == 0) return;
        _grid.ClearSelection();
        _grid.CurrentCell = null;
    }

    private static string DuplicateStatus(ScanRecord record) =>
        (record.DuplicateTransmission, record.DuplicateProduct) switch
        {
            (true, true) => Tr("设备与产品重复"),
            (true, false) => Tr("设备重复上报"),
            (false, true) => Tr("产品 ID 重复"),
            _ => "",
        };

    private void ScrollToLatestRecord(bool force = false)
    {
        if ((!_engine.IsAutoRunning && !force) || !_grid.Visible || _grid.Rows.Count == 0) return;
        try { _grid.FirstDisplayedScrollingRowIndex = 0; }
        catch (InvalidOperationException) { }
    }

    private void GridFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.CellStyle == null) return;
        if (e.ColumnIndex == _grid.Columns["result"]?.Index && e.RowIndex >= 0 && e.Value != null)
        {
            e.CellStyle.ForeColor = (e.Value?.ToString() == "OK") ? Theme.Success : Theme.Danger;
            e.CellStyle.SelectionForeColor = e.CellStyle.ForeColor;
        }
    }

    private void UpdateUserLabel()
    {
        _stUser.Text = Tr("当前用户: ") + Session.CurrentName + (Session.IsAdmin ? Tr("(管理员)") : Session.IsEngineerOrAbove ? Tr("(工程师)") : "");
        _stUser.ToolTipText = _stUser.Text;
    }

    /// <summary>
    /// 卡片显示最近一条扫码记录;设备名称和扫码结果始终来自同一条记录。
    /// </summary>
    private void UpdateScanCard(ScanRecord rec)
    {
        _lblDuration.Text = TrF("{0:N0} ms", rec.DurationMs);
        _lblCardTime.Text = Tr("时间: ") + rec.ScanTime.ToString("yyyy-MM-dd HH:mm:ss");
        _lblScannerName.Text = rec.Channel;
        _lblVerdict.Text = rec.Result;
        _lblVerdict.BackColor = rec.Result == "OK" ? Theme.SuccessSoft : Theme.DangerSoft;
        _lblVerdict.ForeColor = rec.Result == "OK" ? Theme.Success : Theme.Danger;
        _lblCardProduct.Text = rec.Result == "OK" && rec.Barcode.Length > 0 ? rec.Barcode : "—";
        _tips.SetToolTip(_lblVerdict, _lblCardTime.Text);
    }

    /// <summary>M8:界面入口按角色收敛;操作层仍有兜底校验,不依赖单点隐藏。</summary>
    private void ApplyRoleVisibility()
    {
        _btnManual.Visible = Session.IsEngineerOrAbove;
        if (_manualScannerRow != null) _manualScannerRow.Visible = Session.IsEngineerOrAbove;
        _btnSettings.Visible = Session.IsEngineerOrAbove;
        _btnUsers.Visible = Session.IsAdmin;
    }

    private void UpdateStatusLight()
    {
        foreach (var button in new[] { _btnRecords, _btnDashboard, _btnSettings, _btnUsers, _btnLogs })
            button.Enabled = !_softwarePaused;
        _btnAuto.Enabled = _btnManual.Enabled = !_softwarePaused;
        _manualScannerSelector.Enabled = !_softwarePaused && _manualScannerSelector.Items.Count > 0;
        if (_manualScanAction != null)
            _manualScanAction.Enabled = !_softwarePaused && !_manualScanInProgress && !_engine.IsAutoRunning && _manualScannerSelector.Items.Count > 0;
        _grid.Visible = _grid.Enabled = !_softwarePaused;
        UpdatePausedContent();
        _btnStop.Text = _softwarePaused ? Tr("复位") : Tr("停止");
        // A paused device disables scan actions; Stop remains enabled as Reset.
        _btnManual.ForeColor = _btnAuto.ForeColor = _softwarePaused ? Theme.TextMuted : Theme.Text;
        _btnManual.Text = _manualScanInProgress ? Tr("扫码中…") : Tr("手动扫码");
        UpdatePageButtons();
        if (!_engine.IsAutoRunning)
        {
            _btnAuto.Text = Tr("启动自动");
            _lblLight.Text = _softwarePaused ? Tr("● 已停止") : Tr("● 待机");
            _lblLight.ForeColor = _softwarePaused ? Theme.Danger : Theme.TextMuted;
            _stStatus.Text = _softwarePaused ? Tr("状态: 软件扫码已停止") : Tr("状态: 待机");
            _stStatus.ForeColor = _lblLight.ForeColor;
            _btnAuto.BackColor = Theme.PanelBg;
            _btnStop.BackColor = _softwarePaused ? Theme.DangerSoft : Theme.PanelBg;
            _modeManual.BackColor = Theme.PrimarySoft;
            _modeAuto.BackColor = Theme.PanelBg;
            return;
        }
        _btnAuto.Text = Tr("自动中");
        _lblLight.Text = Tr("● 已启动");
        _btnAuto.BackColor = Theme.SuccessSoft;
        _btnStop.BackColor = Theme.PanelBg;
        _modeManual.BackColor = Theme.PanelBg;
        _modeAuto.BackColor = Theme.PrimarySoft;
        var allUp = _plcUp && _scannerState.Count > 0 && _scannerState.Values.All(v => v);
        _lblLight.ForeColor = allUp ? Theme.Success : Theme.Danger;
    }

    private void OnLoggerLogged(LogLevel level, string message, DateTime timestamp)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => AppendLog(level, message, timestamp)); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            return;
        }
        AppendLog(level, message, timestamp);
    }

    private void AppendLog(LogLevel level, string msg, DateTime? timestamp = null)
    {
        if (!IsHandleCreated || IsDisposed) return;
        if (level == LogLevel.Error)
        {
            _diagnosticUnreadErrors++;
            RefreshDiagnosticsButton();
        }
        var color = level switch
        {
            LogLevel.Ok => Theme.Success,
            LogLevel.Warn => Theme.Warning,
            LogLevel.Error => Theme.Danger,
            _ => Theme.Text,
        };
        _rtbLog.SelectionStart = _rtbLog.TextLength;
        _rtbLog.SelectionColor = Theme.TextMuted;
        _rtbLog.AppendText($"{(timestamp ?? DateTime.Now):HH:mm:ss} ");
        _rtbLog.SelectionStart = _rtbLog.TextLength;
        _rtbLog.SelectionColor = color;
        _rtbLog.AppendText(msg + Environment.NewLine);
        _rtbLog.SelectionStart = _rtbLog.TextLength;
        _rtbLog.ScrollToCaret();
        if (_rtbLog.Lines.Length > 800)
            _rtbLog.Text = string.Join(Environment.NewLine, _rtbLog.Lines[^400..]);
    }

    private void RefreshDiagnosticsButton()
    {
        _btnDiagnostics.Text = _diagnosticUnreadErrors > 0 ? TrF("诊断 ({0})", _diagnosticUnreadErrors) : Tr("诊断");
        _btnDiagnostics.ForeColor = _diagnosticUnreadErrors > 0 ? Theme.Danger : Theme.Text;
    }
}
