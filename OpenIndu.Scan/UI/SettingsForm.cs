using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

/// <summary>
/// 参数设置(M9 重组):左侧扫码器设备列表,右侧按选中设备分组编辑通信与协议参数,
/// 切换设备互不串改;PLC 信号按用途标注;存储路径集中管理,提供目录选择、
/// 规范化绝对路径展示与可写性校验。配置文件结构与历史 config.json 完全兼容。
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly AppConfig _target;
    private AppConfig? _editorBaseline;
    private readonly AppConfig _cfg;

    // 运行模式
    private readonly ComboBox _scanMode = new() { Width = 155, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _cboMode = new() { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _language = new() { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _chkSimAuto = new() { Text = Tr("模拟 PLC 自动发触发信号"), AutoSize = true };
    private readonly NumericUpDown _numSimInterval = new() { Width = 100, Minimum = 500, Maximum = 600000, Increment = 500 };
    private readonly NumericUpDown _numDuplicateTransmissionWindow = new() { Width = 100, Minimum = 0, Maximum = 10000, Increment = 100 };

    // Webhook 事件推送(鉴权方式参照 GitCode 的 WebHook)
    private static readonly string[] WebhookAuthTypes = ["Signature", "Token", "None"];
    private readonly CheckBox _enableWebhook = new() { Text = Tr("开启事件推送"), AutoSize = true };
    private readonly TextBox _webhookUrl = new() { Width = 315 };
    private readonly ComboBox _webhookAuth = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _webhookSecret = new() { Width = 200, UseSystemPasswordChar = true };
    private readonly CheckBox _webhookScan = new() { Text = Tr("扫码记录"), AutoSize = true };
    private readonly CheckBox _webhookAlarm = new() { Text = Tr("PLC 报警"), AutoSize = true };
    private readonly Label _webhookState = new() { AutoSize = true, ForeColor = Theme.TextMuted, Margin = new Padding(6, 8, 0, 0) };
    private Button? _webhookHistory;
    private int _ticks;

    // 设备列表 + 详情
    private readonly ListBox _lstScanners = new() { Width = 180, IntegralHeight = false };
    private readonly CheckBox _chkEnabled = new() { Text = Tr("启用该设备"), AutoSize = true };
    private readonly TextBox _txtName = new() { Width = 160 };
    private readonly TextBox _txtDeviceId = new() { Width = 240, ReadOnly = true, BackColor = Color.Gainsboro };
    private readonly ComboBox _cboBrand = new() { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _cboModel = new() { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _cboRole = new() { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _txtIp = new() { Width = 130 };
    private readonly NumericUpDown _numPort = new() { Width = 90, Minimum = 1, Maximum = 65535 };
    private readonly ComboBox _cboTriggerModeCh = new() { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _txtTriggerCommand = new() { Width = 200 };
    private readonly TextBox _txtTerminator = new() { Width = 90 };
    private readonly TextBox _txtPrefix = new() { Width = 90 };
    private readonly TextBox _txtNoRead = new() { Width = 120 };
    private readonly ComboBox _cboEncoding = new() { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _numTimeout = new() { Width = 90, Minimum = 500, Maximum = 600000, Increment = 100 };

    private readonly ComboBox _transport = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _serialPort = new() { Text = "COM1" };
    private readonly NumericUpDown _serialBaud = new() { Minimum = 300, Maximum = 921600, Value = 9600 };
    private readonly NumericUpDown _serialData = new() { Minimum = 5, Maximum = 8, Value = 8 };
    private readonly ComboBox _serialParity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _serialStop = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _sdkPlugin = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _sdkPluginState = new()
    {
        AutoSize = false, Height = 34, AutoEllipsis = true, ForeColor = Theme.TextMuted,
        Text = Tr("厂商 SDK 插件按需安装"),
    };

    // PLC(独立分组,信号按用途标注)。后三项通过 PLC4X 的 .NET 库通信,点位的写法与对应的原生协议相同。
    private static readonly string[] PlcProtocols =
        ["Mc3E", "ModbusTcp", "S7", "FinsUdp", "Plc4xS7", "Plc4xModbusTcp", "Plc4xSlmp"];
    /// <summary>各协议常用端口;用户换协议时,还是上一个协议默认值的端口跟着换。</summary>
    private static readonly int[] DefaultPorts = [2000, 502, 102, 9600, 102, 502, 5007];
    private static readonly string[] DefaultHeartbeats = ["D900", "H900", "DB1.DBW200", "D900", "DB1.DBW200", "H900", "D900"];
    /// <summary>
    /// 各协议的地址写法提示,顺序与 <see cref="PlcProtocols"/> 一致。写成属性而不是 static readonly 字段:
    /// 字段在类型第一次被用到时就求值,万一那一步早于启动时设定界面语言,文案就永远停在当时的语言。
    /// </summary>
    private static string[] ProtocolHints =>
    [
        Tr("三菱 MC 协议 3E 二进制帧，读写 D 等字寄存器（示例 D100）。Q 系列端口常用 2000，FX5U 常用 4993，以 PLC 设置为准。"),
        Tr("Modbus TCP：H100 表示保持寄存器零基偏移 100，C100 表示线圈零基偏移 100；现场手册里的 4xxxx 编号要先换算成零基偏移。"),
        Tr("西门子 S7：地址写成 DB1.DBW0（字节偏移为偶数）；端口通常 102，机架和槽号以 CPU 型号为准。"),
        Tr("欧姆龙 FINS/UDP：地址 D100 表示 DM 区字 100；端口通常 9600，源节点是本机、目标节点是 PLC。"),
        Tr("PLC4X 驱动（西门子 S7）：地址写法与「西门子 S7」相同（DB1.DBW0）；端口通常 102。只支持字寄存器工位模式。"),
        Tr("PLC4X 驱动（Modbus TCP）：地址写法与「Modbus TCP」相同（H100）；端口通常 502。只支持字寄存器工位模式。"),
        Tr("PLC4X 驱动（三菱 SLMP）：地址写 D100、R100（十进制）或 W1A（十六进制）；端口通常 5007，以 PLC 设置为准。只支持字寄存器工位模式。"),
    ];
    private readonly ComboBox _s7Cpu = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _s7Rack = new() { Maximum = 7 };
    private readonly NumericUpDown _s7Slot = new() { Maximum = 31 };
    private readonly NumericUpDown _finsSource = new() { Minimum = 1, Maximum = 254, Value = 1 };
    private readonly NumericUpDown _finsDestination = new() { Minimum = 1, Maximum = 254, Value = 2 };
    private readonly ComboBox _plcProtocol = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _plcUnit = new() { Minimum = 0, Maximum = 255, Value = 1 };
    private readonly ListBox _rules = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly CheckBox _chkPlc = new() { Text = Tr("启用 PLC 通信"), AutoSize = true };
    private readonly TextBox _txtPlcIp = new() { Width = 130 };
    private readonly NumericUpDown _numPlcPort = new() { Width = 80, Minimum = 1, Maximum = 65535 };
    private readonly NumericUpDown _numPoll = new() { Width = 80, Minimum = 20, Maximum = 5000, Increment = 10 };
    private readonly CheckBox _chkHeartbeat = new() { Text = Tr("心跳"), AutoSize = true };
    private readonly TextBox _txtHeartbeat = new() { Width = 90 };

    // 存储
    private readonly TextBox _txtDataDir = new() { Width = 230 };
    private readonly TextBox _txtCsvDir = new() { Width = 230 };

    private ScannerChannelConfig? _current;
    private bool _loading;
    private TabControl? _tabs;
    private Button? _btnPlcTest, _btnScannerConnect, _btnScannerScan, _btnClose;
    private bool _readOnly;
    private readonly Database? _db;
    private readonly Label _saveState = new() { AutoSize = true, ForeColor = Theme.TextMuted, Margin = new Padding(0) };
    private readonly System.Windows.Forms.Timer _dirtyTimer = new() { Interval = 500 };
    private int _lastProtocol;
    internal event Action? LanguageChanged;

    /// <summary>
    /// 四个页面及其在标签页里的顺序,与 ConfigSection 一一对应。中文名同时是翻译用的键;
    /// 文件日志和审计记录固定用中文页名(<see cref="PageTitlesZh"/>),不随界面语言变化。
    /// </summary>
    private static readonly string[] PageTitlesZh = ["扫码设备", "PLC 与数据协议", "工位联动", "运行与存储"];
    private static string[] PageTitles => PageTitlesZh.Select(Tr).ToArray();
    private static readonly ConfigSection[] AllSections = Enum.GetValues<ConfigSection>();

    /// <summary>还有没保存的修改。主窗口切换页面前用它决定是否需要确认。</summary>
    public bool HasUnsavedChanges => DirtyPages().Count > 0;

    public SettingsForm(AppConfig cfg, Database? db = null, WebhookDispatcher? webhook = null)
    {
        _target = cfg;
        _db = db;
        _cfg = cfg.Clone();
        Text = Tr("参数设置");
        Theme.ApplyForm(this);
        Font = Theme.FontSmall;
        FormBorderStyle = FormBorderStyle.Sizable;
        Size = new Size(1096, 820);
        MinimumSize = new Size(1000, 700);

        // 左:设备列表;右:详情
        var scannerSplit = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 220, FixedPanel = FixedPanel.Panel1 };
        var listPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
        var btnAdd = Theme.MakeButton(Tr("添加扫码器"), Theme.Primary, Color.White, 84);
        btnAdd.Click += (_, _) => { Logger.Info("参数设置：添加扫码器"); AddScanner(); };
        var btnDel = Theme.MakeButton(Tr("删除"), Theme.Danger, Color.White, 60);
        btnDel.Click += (_, _) => { Logger.Info("参数设置：删除扫码器"); DeleteScanner(); };
        // Narrow windows cannot fit both English buttons on one line. Let the action
        // buttons wrap instead of allowing the second button to be clipped.
        var listFlow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 72, WrapContents = true };
        btnAdd.Width = 78;
        btnAdd.Height = btnDel.Height = 28;
        btnAdd.Font = btnDel.Font = Theme.FontSmall;
        listFlow.Controls.AddRange([btnAdd, btnDel]);
        _lstScanners.Dock = DockStyle.Fill;
        _lstScanners.SelectedIndexChanged += (_, _) => OnSelectScanner();
        // 品牌改动后型号列表联动;切换设备时的程序赋值(_loading)不走这里
        _cboBrand.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            RefreshSdkPlugins();
            RefreshModels();
            _cboModel.SelectedIndex = _cboModel.Items.Count > 0 ? 0 : -1;
        };
        listPanel.Controls.Add(_lstScanners);
        listPanel.Controls.Add(listFlow);
        scannerSplit.Panel1.Controls.Add(listPanel);

        var detail = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(4) };
        detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));   // 启用/名称/设备 ID
        detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));  // 通信设置
        detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));   // 串口与 SDK 设置
        detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 128));  // 协议设置
        detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));   // 测试操作
        detail.RowStyles[0].Height = 54;
        detail.RowStyles[1].Height = 146;
        detail.RowStyles[2].Height = 106;
        detail.RowStyles[3].Height = 124;
        detail.RowStyles[4].Height = 82;
        detail.Controls.Add(BuildIdentityGroup());
        detail.Controls.Add(BuildConnectionGroup());
        detail.Controls.Add(BuildBrandSdkGroup());
        detail.Controls.Add(BuildProtocolGroup());
        detail.Controls.Add(BuildScannerTestRow());
        scannerSplit.Panel2.Controls.Add(detail);

        // 页签宽度按最长的页名自适应:中文四字在原来的 147px 内,英文页名更长,放不下会截断
        int tabWidth = Math.Max(147, PageTitlesZh.Select(Tr).Max(title =>
            TextRenderer.MeasureText(title, Theme.FontNormal, Size.Empty, TextFormatFlags.SingleLine).Width) + 40);
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill, Font = Theme.FontBold, DrawMode = TabDrawMode.OwnerDrawFixed,
            SizeMode = TabSizeMode.Fixed, ItemSize = new Size(tabWidth, 38),
        };
        tabs.DrawItem += (_, e) =>
        {
            var current = e.Index == tabs.SelectedIndex;
            using var brush = new SolidBrush(current ? Theme.PrimarySoft : Theme.PanelBg);
            e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, Theme.FontNormal,
                e.Bounds, current ? Theme.PrimaryDark : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (current)
            {
                using var underline = new Pen(Theme.Primary, 2);
                e.Graphics.DrawLine(underline, e.Bounds.Left + 5, e.Bounds.Bottom - 2, e.Bounds.Right - 5, e.Bounds.Bottom - 2);
            }
        };
        var plc = new TabPage(Tr("PLC 与数据协议")) { BackColor = Theme.PageBg, Padding = new Padding(8), AutoScroll = true };
        plc.Controls.Add(BuildPlcCards());
        var scanners = new TabPage(Tr("扫码设备")) { BackColor = Theme.PageBg, Padding = new Padding(8) };
        scanners.Controls.Add(scannerSplit);
        // Keep the full-height webhook card inside the viewport at the tested
        // compact window sizes while retaining the standard top/side gutters.
        var system = new TabPage(Tr("运行与存储")) { BackColor = Theme.PageBg, Padding = new Padding(8, 8, 8, 0), AutoScroll = true };
        system.AutoScrollMinSize = new Size(0, 654); // include the last card and its bottom padding in the scroll extent
        var mode = BuildModeGroup();
        mode.Dock = DockStyle.Top;
        mode.Height = 140;
        var storage = BuildStorageGroup();
        storage.Dock = DockStyle.Top;
        storage.Height = 126;
        var webhookCard = BuildWebhookGroup(webhook);
        webhookCard.Dock = DockStyle.Top;
        webhookCard.Height = 380;
        system.Controls.Add(webhookCard);
        system.Controls.Add(storage);
        system.Controls.Add(mode);
        var stations = new TabPage(Tr("工位联动")) { BackColor = Theme.PageBg, Padding = new Padding(8) };
        stations.Controls.Add(BuildRules());
        tabs.TabPages.AddRange([scanners, plc, stations, system]);
        foreach (TabPage page in tabs.TabPages) page.Font = Theme.FontSmall;
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab != null) Logger.Info($"参数设置：打开分组 {tabs.SelectedTab.Text}");
            if (tabs.SelectedTab != stations) return;
            CommitCurrentToConfig();
            RefreshRules();
        };

        var actions = BuildButtonRow();
        actions.Dock = DockStyle.Bottom;
        actions.Height = 60;
        Controls.Add(tabs);
        Controls.Add(actions);
        _tabs = tabs;
        // 只有管理员可以修改参数;其他角色只读查看(排障时仍可用"测试连接"等按钮)
        if (!Session.IsAdmin)
        {
            _readOnly = true;
            Controls.Add(new Label
            {
                Text = Tr("  只读查看：只有管理员可以修改参数"), Dock = DockStyle.Top, Height = 30,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = ColorTranslator.FromHtml("#FBE8CF"),
                ForeColor = ColorTranslator.FromHtml("#7C4A03"),
            });
            ApplyReadOnly();
        }
        SimpleFormChrome.Apply(this, showMaximize: true);
        _dirtyTimer.Tick += (_, _) =>
        {
            if (!_readOnly) UpdateDirtyMarkers();
            if (++_ticks % 4 == 0) RefreshWebhookState(); // 每 2 秒看一次最近一次投递结果
        };
        FormClosing += (_, e) =>
        {
            var dirty = DirtyPages();
            if (dirty.Count == 0) return;
            if (ScanDialog.Show(this, TrF("还有未保存的修改：{0}。\n确定不保存并关闭？", string.Join(Tr("、"), dirty.Select(item => PageTitles[(int)item]))),
                    Tr("未保存的修改"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                e.Cancel = true;
        };
        FormClosed += (_, _) => _dirtyTimer.Stop();
        Load += (_, _) =>
        {
            // TLP 首次布局会把 SplitterDistance 重新钳制,句柄创建后再固定一次
            try { scannerSplit.Panel1MinSize = 210; scannerSplit.SplitterDistance = 220; } catch { }
            LoadValues();
            PullEditorState();
            _editorBaseline = _cfg.Clone();
            if (_readOnly) ApplyReadOnly(); // loading values can re-enable protocol-dependent inputs
            _dirtyTimer.Start(); // 只读模式下也要刷新 Webhook 的投递情况
        };
    }

    private static void CenterRow(FlowLayoutPanel row)
    {
        foreach (Control item in row.Controls)
        {
            item.Anchor = AnchorStyles.Left;
            item.Margin = new Padding(item.Margin.Left, 3, item.Margin.Right, 3);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    /// <summary>只读模式:禁用所有会改动参数的输入和按钮,保留"测试连接 / 试扫 / 测试 PLC 连接"用于排障。</summary>
    private void ApplyReadOnly()
    {
        // 此时窗口标题栏还没创建,表单下只有各页内容和底部的按钮行
        foreach (var control in Descendants(this))
        {
            if (control is Button button)
                button.Enabled = button == _btnPlcTest || button == _btnScannerConnect || button == _btnScannerScan
                    || button == _btnClose;
            else if (control is TextBox or ComboBox or NumericUpDown or CheckBox or CheckedListBox)
                control.Enabled = false;
        }
    }

    /// <summary>只读模式下拒绝修改。按钮已置灰,这里兜底其他入口(双击工位列表、直接调用保存等)。</summary>
    private bool EnsureEditable()
    {
        if (!_readOnly && Session.IsAdmin) return true;
        Logger.Warn($"参数修改被拒绝：操作人 {Session.CurrentName} 不是管理员");
        ScanDialog.Show(this, Tr("只有管理员可以修改参数。"), Tr("权限不足"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private GroupBox BuildModeGroup()
    {
        var g = new GroupBox { Text = Tr("运行模式"), Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 2) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        _cboMode.Items.AddRange([Tr("模拟(无硬件联调)"), Tr("真实设备")]);
        _scanMode.Items.AddRange([Tr("PLC 触发模式"), Tr("扫码器监听模式")]);
        _scanMode.SelectedIndexChanged += (_, _) => _chkSimAuto.Text = _scanMode.SelectedIndex == 1
            ? Tr("模拟扫码器自动上报") : Tr("模拟 PLC 自动发触发信号");
        flow.Controls.Add(new Label { Text = Tr("业务模式"), AutoSize = true });
        flow.Controls.Add(_scanMode);
        flow.SetFlowBreak(_scanMode, true);
        flow.Controls.Add(new Label { Text = Tr("运行环境"), AutoSize = true, Margin = new Padding(0, 8, 2, 0) });
        flow.Controls.Add(_cboMode);
        flow.Controls.Add(_chkSimAuto);
        flow.Controls.Add(new Label { Text = Tr("模拟触发间隔(ms):"), AutoSize = true, Margin = new Padding(10, 8, 2, 0) });
        flow.Controls.Add(_numSimInterval);
        flow.SetFlowBreak(_numSimInterval, true);
        flow.Controls.Add(new Label { Text = Tr("设备重复上报窗口(ms，0关闭):"), AutoSize = true, Margin = new Padding(0, 8, 2, 0) });
        flow.Controls.Add(_numDuplicateTransmissionWindow);
        flow.SetFlowBreak(_numDuplicateTransmissionWindow, true);
        CenterRow(flow);
        g.Controls.Add(flow);
        return g;
    }

    /// <summary>Webhook 事件推送:事件发生时立即 POST 到接收地址,失败自动重试,每次投递留记录。</summary>
    private Control BuildWebhookGroup(WebhookDispatcher? webhook)
    {
        _webhookAuth.Items.AddRange([Tr("签名密钥"), Tr("固定令牌"), Tr("不带")]);
        var events = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        events.Controls.AddRange([_webhookScan, _webhookAlarm]);
        var test = Theme.MakeButton(Tr("发送测试事件"), Theme.PrimarySoft, Theme.PrimaryDark, 120);
        test.Height = 28;
        test.Font = Theme.FontSmall;
        var status = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _webhookHistory = Theme.MakeButton(Tr("查看投递记录"), Theme.PanelBg, Theme.PrimaryDark, 110);
        _webhookHistory.Height = 28;
        _webhookHistory.Font = Theme.FontSmall;
        _webhookHistory.Click += (_, _) => { Logger.Info("参数设置：打开 Webhook 投递记录"); ShowWebhookHistory(); };
        status.Controls.AddRange([test, _webhookHistory, _webhookState]);
        test.Click += async (_, _) =>
        {
            PullEditorState();
            if (!_cfg.Webhook.Enabled || webhook == null)
            {
                ScanDialog.Show(this, Tr("请先开启事件推送并保存本页，再发送测试事件。"), Tr("测试事件"));
                return;
            }
            // 投递用的是已保存的配置
            Logger.Info("参数设置：发送 Webhook 测试事件");
            if (!webhook.PublishTest())
            {
                ScanDialog.Show(this, Tr("事件推送尚未开启（或还没保存），测试事件没有发出。"), Tr("测试事件"));
                return;
            }
            _webhookState.Text = Tr("测试事件已入队，等待投递…");
            await Task.Delay(2500);
            if (IsDisposed) return;
            RefreshWebhookState();
            var last = _db?.QueryWebhookDeliveries(1).FirstOrDefault();
            ScanDialog.Show(this, last is { Event: WebhookDispatcher.Test, Status: WebhookDelivery.Delivered }
                ? Tr("测试事件已送达，接收端返回了 2xx。")
                : last is { Event: WebhookDispatcher.Test }
                    ? TrF("测试事件还没有送达：{0}。后台会自动重试，请检查地址、密钥和网络。", last.LastError)
                    : Tr("测试事件已入队，后台稍后投递。"), Tr("测试事件"),
                MessageBoxButtons.OK, last is { Status: WebhookDelivery.Delivered } ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        };
        var card = Theme.MakeCard();
        card.Height = 380;
        card.Padding = new Padding(10, 6, 10, 6);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 5 };
        for (var i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        foreach (var height in new[] { 52, 64, 64, 54, 102 })
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

        void AddField(string caption, Control input, int row, int column, int columnSpan)
        {
            var field = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 2) };
            var label = new Label { Text = caption, Dock = DockStyle.Top, Height = 21, ForeColor = Theme.TextMuted };
            input.Dock = DockStyle.Top;
            field.Controls.Add(input);
            field.Controls.Add(label);
            grid.Controls.Add(field, column, row);
            if (columnSpan > 1) grid.SetColumnSpan(field, columnSpan);
        }

        AddField(Tr("事件推送"), _enableWebhook, 0, 0, 4);
        AddField(Tr("接收地址（HTTP/HTTPS，POST JSON）"), _webhookUrl, 1, 0, 4);
        AddField(Tr("鉴权方式"), _webhookAuth, 2, 0, 2);
        AddField(Tr("签名密钥 / 令牌"), _webhookSecret, 2, 2, 2);
        AddField(Tr("推送事件"), events, 3, 0, 4);

        var delivery = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0) };
        var deliveryRows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        deliveryRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        deliveryRows.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        deliveryRows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        status.Dock = DockStyle.Fill;
        status.AutoSize = false;
        status.WrapContents = false;
        _webhookState.AutoSize = false;
        _webhookState.Dock = DockStyle.Fill;
        _webhookState.AutoEllipsis = true;
        deliveryRows.Controls.Add(status, 0, 0);
        deliveryRows.Controls.Add(_webhookState, 0, 1);
        delivery.Controls.Add(deliveryRows);
        delivery.Controls.Add(new Label { Text = Tr("投递情况"), Dock = DockStyle.Top, Height = 21, ForeColor = Theme.TextMuted });
        grid.Controls.Add(delivery, 0, 4);
        grid.SetColumnSpan(delivery, 4);

        card.Controls.Add(grid);
        card.Controls.Add(new Label { Text = Tr("Webhook 事件推送"), Dock = DockStyle.Top, Height = 25, Font = Theme.FontBold, ForeColor = Theme.PrimaryDark });
        return card;
    }

    private void RefreshWebhookState()
    {
        if (_db == null) return;
        try
        {
            var last = _db.QueryWebhookDeliveries(1).FirstOrDefault();
            _webhookState.Text = last == null ? Tr("还没有投递记录")
                : last.Status == WebhookDelivery.Delivered ? TrF("最近一次 {0} 已送达 {1:HH:mm:ss}", last.Event, last.DeliveredAt)
                : TrF("{0}：{1} {2}（{3:HH:mm:ss}）", (last.Status == WebhookDelivery.Failed ? Tr("失败") : Tr("等待重试")), last.Event, last.LastError, last.NextAttemptAt);
        }
        catch (Exception ex) { _webhookState.Text = Tr("投递情况读取失败：") + ex.Message; }
    }

    private void ShowWebhookHistory()
    {
        if (_db == null) return;
        using var dialog = new Form { Text = Tr("Webhook 投递记录"), ClientSize = new Size(900, 520), ShowInTaskbar = false };
        Theme.ApplyForm(dialog);
        var keyword = new TextBox { Width = 240, Height = 32, AutoSize = false, Margin = Padding.Empty, PlaceholderText = Tr("按投递码、事件或状态查询") };
        var query = Theme.MakeButton(Tr("查询"), Theme.Primary, Color.White, 72);
        var reset = Theme.MakeButton(Tr("重置"), Theme.PrimarySoft, Theme.PrimaryDark, 72);
        var previous = Theme.MakeButton(Tr("上一页"), Theme.PrimarySoft, Theme.PrimaryDark, 78);
        var next = Theme.MakeButton(Tr("下一页"), Theme.PrimarySoft, Theme.PrimaryDark, 78);
        foreach (var button in new[] { query, reset, previous, next })
        {
            button.Height = 32;
            button.Font = Theme.FontSmall;
            button.Margin = Padding.Empty;
        }
        var status = new Label
        {
            AutoSize = false, Width = 210, Height = 32, ForeColor = Theme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 0, 0, 0),
        };
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 48, WrapContents = false,
            Padding = new Padding(10, 8, 10, 8),
        };
        var keywordLabel = new Label
        {
            Text = Tr("关键词"), AutoSize = false, Width = 48, Height = 32,
            TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty,
        };
        bar.Controls.AddRange([keywordLabel, keyword, query, reset, previous, next, status]);
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AutoGenerateColumns = false, AllowUserToAddRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        foreach (var (name, title) in new[] { ("id", "ID"), ("code", Tr("投递码")), ("event", Tr("事件")), ("state", Tr("状态")), ("attempts", Tr("次数")), ("created", Tr("创建时间")), ("error", Tr("错误")) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = title });
        dialog.Controls.Add(grid);
        dialog.Controls.Add(bar);
        var page = 1;
        const int pageSize = 20;
        void LoadPage()
        {
            var result = _db.QueryWebhookDeliveries(keyword.Text, page, pageSize);
            grid.Rows.Clear();
            foreach (var item in result.Items)
                grid.Rows.Add(item.Id, item.DeliveryId, item.Event, item.Status, item.Attempts, item.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"), item.LastError);
            var pages = Math.Max(1, (int)Math.Ceiling(result.Total / (double)pageSize));
            status.Text = TrF("第 {0}/{1} 页，共 {2} 条", page, pages, result.Total);
            previous.Enabled = page > 1;
            next.Enabled = page < pages;
        }
        query.Click += (_, _) => { page = 1; LoadPage(); };
        reset.Click += (_, _) => { keyword.Clear(); page = 1; LoadPage(); };
        previous.Click += (_, _) => { page--; LoadPage(); };
        next.Click += (_, _) => { page++; LoadPage(); };
        LoadPage();
        SimpleFormChrome.Apply(dialog);
        dialog.ShowDialog(this);
    }

    private GroupBox BuildStorageGroup()
    {
        // M9:存储路径集中管理——目录选择、规范化绝对路径展示、保存前可写性校验。
        // 数据库目录和 CSV 导出目录各占一行,输入框随窗口宽度拉伸,长路径也能看全。
        var g = new GroupBox
        {
            Text = Tr("系统存储(数据库与导出目录;相对路径按程序目录解析)"), Dock = DockStyle.Fill,
            Padding = new Padding(10, 8, 10, 4),
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void AddRow(string caption, TextBox path, int row)
        {
            var browse = Theme.MakeButton(Tr("浏览..."), Theme.Primary, Color.White, 64);
            browse.Font = Theme.FontSmall;
            browse.Height = path.Height;
            browse.Margin = new Padding(8, 5, 0, 0);
            browse.Click += (_, _) => PickDir(path);
            grid.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 9, 6, 0) }, 0, row);
            path.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            path.Margin = new Padding(0, 6, 0, 0);
            grid.Controls.Add(path, 1, row);
            grid.Controls.Add(browse, 2, row);
        }
        AddRow(Tr("数据库目录:"), _txtDataDir, 0);
        AddRow(Tr("CSV 导出目录:"), _txtCsvDir, 1);
        if (Session.IsAdmin)
        {
            _language.Items.AddRange(["zh-CN", "en"]);
            grid.Controls.Add(new Label
            {
                Text = Tr("界面语言"), AutoSize = false, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty,
            }, 0, 2);
            _language.Anchor = AnchorStyles.Left;
            _language.Margin = Padding.Empty;
            grid.Controls.Add(_language, 1, 2);
        }
        g.Controls.Add(grid);
        return g;
    }

    private static void PickDir(TextBox target)
    {
        using var dlg = new FolderBrowserDialog { ShowNewFolderButton = true };
        var abs = ResolveStoragePath(target.Text);
        if (Directory.Exists(abs)) dlg.SelectedPath = abs;
        if (dlg.ShowDialog() == DialogResult.OK)
            target.Text = Path.GetFullPath(dlg.SelectedPath);
    }

    private static string ResolveStoragePath(string path)
    {
        var p = path.Trim();
        if (p.Length == 0) return Tr("(程序目录)");
        return AppConfig.NormalizeStoragePath(p);
    }

    private Control BuildPlcCards()
    {
        _s7Cpu.Items.AddRange(Enum.GetNames<S7.Net.CpuType>());
        _plcProtocol.Items.AddRange([Tr("三菱 MC 3E"), "Modbus TCP", Tr("西门子 S7"), Tr("欧姆龙 FINS/UDP"),
            Tr("PLC4X 西门子 S7"), "PLC4X Modbus TCP", Tr("PLC4X 三菱 SLMP")]);
        _plcProtocol.SelectedIndex = 0;
        var link = new Label { Dock = DockStyle.Top, Height = 52, ForeColor = Theme.PrimaryDark, AutoEllipsis = true };
        // Empty alignment cells still need an explicit small size: WinForms panels
        // default to 100x100 and can overflow their 60px table row at narrow widths.
        var rowSpacer = new Panel { Size = new Size(1, 1) };
        var heartbeatSpacer = new Panel { Size = new Size(1, 1) };
        var communication = BuildPlcCard(Tr("PLC 通讯协议"), [
            (Tr("通讯协议"), _plcProtocol),
            (Tr("设备连接"), _chkPlc),
            ("", rowSpacer),
            (Tr("PLC IP 地址 / 主机名"), _txtPlcIp),
            (Tr("通讯端口"), _numPlcPort),
            (Tr("轮询间隔（ms）"), _numPoll),
            (Tr("心跳地址"), _txtHeartbeat),
            (Tr("心跳通信"), _chkHeartbeat),
            ("", heartbeatSpacer),
            (Tr("Modbus 单元 ID"), _plcUnit),
            ("S7 CPU", _s7Cpu), ("S7 Rack", _s7Rack), ("S7 Slot", _s7Slot),
            (Tr("FINS 源节点"), _finsSource), (Tr("FINS 目标节点"), _finsDestination),
        ]);
        void UpdateProtocol()
        {
            var index = Math.Max(0, _plcProtocol.SelectedIndex);
            // 只显示当前协议用得到的参数,其余收起重排
            ShowFields(communication,
                _plcProtocol, _chkPlc, rowSpacer, _txtPlcIp, _numPlcPort, _numPoll,
                _txtHeartbeat, _chkHeartbeat, heartbeatSpacer,
                index is 1 or 5 ? _plcUnit : null,
                index is 2 or 4 ? _s7Cpu : null, index is 2 or 4 ? _s7Rack : null, index is 2 or 4 ? _s7Slot : null,
                index == 3 ? _finsSource : null, index == 3 ? _finsDestination : null);
            if (_loading)
            {
                _lastProtocol = index;
                return;
            }
            if (_lastProtocol != index)
            {
                // 用户换协议时,还是上一个协议默认值的端口和心跳地址跟着换,免得一换协议就存不了
                if (_numPlcPort.Value == DefaultPorts[_lastProtocol]) _numPlcPort.Value = DefaultPorts[index];
                if (_chkHeartbeat.Checked && _txtHeartbeat.Text.Trim() == DefaultHeartbeats[_lastProtocol])
                    _txtHeartbeat.Text = DefaultHeartbeats[index];
                _lastProtocol = index;
            }
        }
        _plcProtocol.SelectedIndexChanged += (_, _) => UpdateProtocol();
        UpdateProtocol();

        void UpdateMode()
        {
            link.Text = Tr("请求、结果和扫码设备在「工位联动」里配置。")
                + " " + ProtocolHints[Math.Max(0, _plcProtocol.SelectedIndex)];
        }
        // 换协议后点位的写法和常用端口都变了,下面的说明要跟着换
        _plcProtocol.SelectedIndexChanged += (_, _) => UpdateMode();
        UpdateMode();
        var test = Theme.MakeButton(Tr("测试 PLC 连接"), Theme.PrimarySoft, Theme.PrimaryDark, 145);
        _btnPlcTest = test;
        test.Click += async (_, _) =>
        {
            var candidate = _cfg.Clone();
            ApplyConnection(candidate.Plc);
            candidate.RunMode = _cboMode.SelectedIndex == 0 ? "Sim" : "Real";
            test.Enabled = false;
            try
            {
                await Task.Run(() =>
                {
                    using var connection = PlcLinks.Create(candidate);
                    connection.Connect();
                    if (candidate.Plc.WordRules.FirstOrDefault() is { } rule)
                        connection.ReadWord(rule.RequestAddress);
                });
                Logger.Ok("PLC 连接测试成功");
                if (!IsDisposed) ScanDialog.Show(this, Tr("PLC 连接测试成功"));
            }
            catch (Exception ex)
            {
                Logger.Error("PLC 连接测试失败", ex);
                if (!IsDisposed) ScanDialog.Show(this, TrF("PLC 测试失败：{0}", ex.Message));
            }
            finally { if (!IsDisposed) test.Enabled = true; }
        };

        test.Height = 32;
        test.Font = Theme.FontSmall;
        var testRow = Theme.MakeControlRow(DockStyle.None, 42, Theme.PageBg, false, test);
        var content = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false,
        };
        content.Controls.AddRange([communication, link, testRow]);
        content.ParentChanged += (_, _) =>
        {
            if (content.Parent is not Control parent) return;
            void FitCards()
            {
                foreach (Control card in content.Controls)
                    card.Width = Math.Max(360, parent.ClientSize.Width - parent.Padding.Horizontal - 20);
            }
            parent.Resize += (_, _) => FitCards();
            FitCards();
        };
        return content;
    }

    private static Control BuildPlcCard(string title, params (string Caption, Control Input)[] fields) =>
        BuildPlcCard(title, 3, fields);

    private static Control BuildPlcCard(string title, int columns, params (string Caption, Control Input)[] fields)
    {
        var card = Theme.MakeCard();
        card.Size = new Size(640, 47 + (fields.Length + columns - 1) / columns * 60);
        card.Padding = new Padding(10, 6, 10, 6);
        card.Margin = new Padding(0, 0, 0, 8);
        columns = Math.Max(1, columns);
        var rows = (fields.Length + columns - 1) / columns;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows };
        for (var row = 0; row < rows; row++)
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        for (var i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
        for (var i = 0; i < fields.Length; i++)
        {
            var (caption, input) = fields[i];
            // A 36px flow row starts below the 21px caption. Leave enough room for
            // the row and its bottom margin in every language.
            var field = new Panel { Dock = DockStyle.Fill, Height = 60, Margin = new Padding(0, 0, 8, 3) };
            input.Dock = DockStyle.Top;
            field.Controls.Add(input);
            field.Controls.Add(new Label { Text = caption, Dock = DockStyle.Top, Height = 21, ForeColor = Theme.TextMuted });
            grid.Controls.Add(field, i % columns, i / columns);
        }
        card.Controls.Add(grid);
        card.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 25, Font = Theme.FontBold, ForeColor = Theme.PrimaryDark });
        return card;
    }

    /// <summary>只显示与当前协议相关的字段,其余收起并重排,避免一屏里堆满置灰的输入框。</summary>
    private static void ShowFields(Control card, params Control?[] visible)
    {
        var grid = card.Controls.OfType<TableLayoutPanel>().First();
        var row = 0;
        var column = 0;
        var shown = 0;
        foreach (var field in grid.Controls.OfType<Panel>())
        {
            field.Visible = visible.Any(item => item != null && field.Controls.Contains(item));
            if (!field.Visible) continue;
            grid.SetColumn(field, column);
            grid.SetRow(field, row);
            if (++column == grid.ColumnCount)
            {
                column = 0;
                row++;
            }
            shown++;
        }
        card.Height = 47 + (shown + grid.ColumnCount - 1) / grid.ColumnCount * 60;
    }

    private GroupBox BuildIdentityGroup() => BuildScannerFields(Tr("设备"), 3,
        ("", _chkEnabled), (Tr("名称"), _txtName), (Tr("设备 ID"), _txtDeviceId));

    private GroupBox BuildConnectionGroup()
    {
        _transport.Items.AddRange(["TCP", Tr("串口"), Tr("厂商 SDK")]);
        _serialParity.Items.AddRange(Enum.GetNames<System.IO.Ports.Parity>());
        _serialStop.Items.AddRange(["One", "Two", "OnePointFive"]);
        _transport.SelectedIndexChanged += (_, _) =>
        {
            if (_readOnly) return;
            UpdateScannerTransportFields();
            RefreshSdkPlugins(_current?.SdkPluginId);
            RefreshModels();
        };
        return BuildScannerFields(Tr("连接方式"), 3, (Tr("传输方式"), _transport),
            (Tr("连接角色"), _cboRole), (Tr("连接 IP"), _txtIp), (Tr("端口"), _numPort),
            (Tr("串口"), _serialPort), (Tr("波特率"), _serialBaud), (Tr("数据位"), _serialData),
            (Tr("校验"), _serialParity), (Tr("停止位"), _serialStop));
    }

    private GroupBox BuildBrandSdkGroup()
    {
        _sdkPlugin.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            UpdateSdkPluginState();
            RefreshModels();
        };
        var applyDefaults = Theme.MakeButton(Tr("应用型号默认参数"), Theme.PrimarySoft, Theme.PrimaryDark, 150);
        applyDefaults.Height = 30;
        applyDefaults.Font = Theme.FontSmall;
        applyDefaults.Click += (_, _) => ApplyPreset();
        return BuildScannerFields(Tr("品牌与 SDK"), 3, (Tr("品牌"), _cboBrand), (Tr("型号"), _cboModel),
            (Tr("SDK 驱动"), _sdkPlugin), (Tr("SDK 状态"), _sdkPluginState), (Tr("参数预设"), applyDefaults));
    }

    private void UpdateScannerTransportFields()
    {
        var serial = _transport.SelectedIndex == 1;
        var sdk = _transport.SelectedIndex == 2;
        _serialPort.Enabled = _serialBaud.Enabled = _serialData.Enabled = _serialParity.Enabled = _serialStop.Enabled = serial;
        _cboRole.Enabled = _txtIp.Enabled = _numPort.Enabled = !serial && !sdk;
        _sdkPlugin.Enabled = sdk;
    }

    private GroupBox BuildProtocolGroup() => BuildScannerFields(Tr("协议设置"), 3,
        (Tr("触发模式"), _cboTriggerModeCh), (Tr("读码指令"), _txtTriggerCommand), (Tr("超时 (ms)"), _numTimeout),
        (Tr("结束符"), _txtTerminator), (Tr("剔除前缀"), _txtPrefix), (Tr("未读码文本"), _txtNoRead),
        (Tr("编码"), _cboEncoding));

    private static GroupBox BuildScannerFields(string title, int columns, params (string Caption, Control Input)[] fields)
    {
        var group = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(8, 2, 8, 3) };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = columns * 2, RowCount = (fields.Length + columns - 1) / columns,
        };
        for (var i = 0; i < columns; i++)
        {
            // 标签列宽按这组里最长的标签实测:中文四字约 48px,不会超过 72 的老宽度;
            // 英文标签更长,按文字放宽,避免标签压到旁边的输入框
            int captionWidth = 72;
            for (var j = i; j < fields.Length; j += columns)
                captionWidth = Math.Max(captionWidth, TextRenderer.MeasureText(fields[j].Caption, Theme.FontSmall,
                    Size.Empty, TextFormatFlags.SingleLine).Width + 6);
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, captionWidth));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
        }
        for (var i = 0; i < grid.RowCount; i++)
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / grid.RowCount));
        for (var i = 0; i < fields.Length; i++)
        {
            var (caption, input) = fields[i];
            var column = i % columns * 2;
            var row = i / columns;
            if (caption.Length > 0)
                grid.Controls.Add(new Label { Text = caption, Anchor = AnchorStyles.Left, AutoSize = true }, column, row);
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            input.Margin = new Padding(2, 0, 10, 0);
            grid.Controls.Add(input, column + (caption.Length > 0 ? 1 : 0), row);
            if (caption.Length == 0) grid.SetColumnSpan(input, 2);
        }
        group.Controls.Add(grid);
        return group;
    }

    private FlowLayoutPanel BuildScannerTestRow()
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        var connect = Theme.MakeButton(Tr("测试连接"), Theme.PrimarySoft, Theme.PrimaryDark, 94);
        var scan = Theme.MakeButton(Tr("试扫并查看结果"), Theme.PanelBg, Theme.PrimaryDark, 130);
        _btnScannerConnect = connect;
        _btnScannerScan = scan;
        connect.Height = scan.Height = 30;
        connect.Font = scan.Font = Theme.FontSmall;
        async Task Check(bool read)
        {
            connect.Enabled = scan.Enabled = false;
            try { await TestScannerAsync(read); }
            finally { if (!IsDisposed) connect.Enabled = scan.Enabled = true; }
        }
        connect.Click += async (_, _) => await Check(false);
        scan.Click += async (_, _) => await Check(true);
        flow.Controls.AddRange([connect, scan]);
        return flow;
    }

    private TableLayoutPanel BuildButtonRow()
    {
        // [保存状态] …… [保存本页] [关闭]
        var row = new TableLayoutPanel
        {
            ColumnCount = 3, RowCount = 1, BackColor = Theme.SurfaceMuted, Margin = Padding.Empty,
            Padding = new Padding(10, 0, 10, 0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _saveState.Anchor = AnchorStyles.Left;
        var save = Theme.MakeButton(Tr("保存本页"), Theme.Primary, Color.White, 110);
        var cancel = Theme.MakeButton(Tr("关闭"), Theme.GridHead, Theme.Text, 80);
        save.Height = cancel.Height = 32;
        save.Font = cancel.Font = Theme.FontSmall;
        save.Margin = cancel.Margin = new Padding(6, 8, 6, 8);
        save.Click += (_, _) => SaveValues();
        cancel.Click += (_, _) => Close();
        _btnClose = cancel;
        row.Controls.Add(_saveState, 0, 0);
        row.Controls.Add(save, 1, 0);
        row.Controls.Add(cancel, 2, 0);
        return row;
    }

    // ---------- 设备列表与详情绑定 ----------

    private void LoadValues()
    {
        _loading = true;
        _cboMode.SelectedIndex = _cfg.IsSim ? 0 : 1;
        if (Session.IsAdmin)
        {
            _language.SelectedItem = Strings.Normalize(_cfg.Language);
            if (_language.SelectedIndex < 0) _language.SelectedIndex = 0;
        }
        _scanMode.SelectedIndex = _cfg.IsListener ? 1 : 0;
        _enableWebhook.Checked = _cfg.Webhook.Enabled;
        _webhookUrl.Text = _cfg.Webhook.Url;
        _webhookAuth.SelectedIndex = Math.Max(0, Array.IndexOf(WebhookAuthTypes, _cfg.Webhook.AuthType));
        _webhookSecret.Text = _cfg.Webhook.Secret;
        _webhookScan.Checked = _cfg.Webhook.Events.Contains(WebhookDispatcher.ScanRecorded);
        _webhookAlarm.Checked = _cfg.Webhook.Events.Contains(WebhookDispatcher.PlcAlarm);
        _chkSimAuto.Checked = _cfg.SimAutoTrigger;
        _numSimInterval.Value = _cfg.SimTriggerIntervalMs;
        _numDuplicateTransmissionWindow.Value = Math.Clamp(_cfg.DuplicateTransmissionWindowMs,
            (int)_numDuplicateTransmissionWindow.Minimum, (int)_numDuplicateTransmissionWindow.Maximum);

        _chkPlc.Checked = _cfg.Plc.Enabled;
        _plcProtocol.SelectedIndex = Math.Max(0, Array.IndexOf(PlcProtocols, _cfg.Plc.Protocol));
        _s7Cpu.SelectedItem = _cfg.Plc.S7Cpu;
        _s7Rack.Value = Clamp(_cfg.Plc.S7Rack, _s7Rack);
        _s7Slot.Value = Clamp(_cfg.Plc.S7Slot, _s7Slot);
        _finsSource.Value = Clamp(_cfg.Plc.FinsSourceNode, _finsSource);
        _finsDestination.Value = Clamp(_cfg.Plc.FinsDestinationNode, _finsDestination);
        _plcUnit.Value = _cfg.Plc.UnitId;
        RefreshRules();
        _txtPlcIp.Text = _cfg.Plc.Ip;
        _numPlcPort.Value = _cfg.Plc.Port;
        _numPoll.Value = _cfg.Plc.PollIntervalMs;
        _chkHeartbeat.Checked = _cfg.Plc.HeartbeatEnabled;
        _txtHeartbeat.Text = _cfg.Plc.HeartbeatDevice;

        _txtDataDir.Text = _cfg.Storage.DataDir;
        _txtCsvDir.Text = _cfg.Storage.CsvDir;

        _cboBrand.Items.Clear();
        foreach (var brand in ScannerDrivers.Brands) _cboBrand.Items.Add(brand);
        _cboRole.Items.AddRange(["TcpClient", "TcpServer"]);
        _cboTriggerModeCh.Items.AddRange([Tr("Passive(PLC/硬件触发)"), Tr("Command(软件发指令)")]);
        _cboEncoding.Items.AddRange(["ASCII", "UTF8"]);

        _lstScanners.Items.Clear();
        foreach (var s in _cfg.Scanners)
            _lstScanners.Items.Add(new ScannerItem(s));
        _loading = false; // 先解除守卫,初始选中才走 OnSelectScanner 填充详情
        if (_lstScanners.Items.Count > 0) _lstScanners.SelectedIndex = 0;
    }

    private sealed class ScannerItem(ScannerChannelConfig cfg)
    {
        public ScannerChannelConfig Config { get; } = cfg;
        public override string ToString() => (Config.Enabled ? "" : Tr("[停用] ")) + Config.Name;
    }

    private void OnSelectScanner()
    {
        if (_loading) return;
        CommitCurrentToConfig();
        var item = _lstScanners.SelectedItem as ScannerItem;
        _current = item?.Config;
        _loading = true;
        if (_current != null)
        {
            var s = _current;
            _chkEnabled.Checked = s.Enabled;
            _txtName.Text = s.Name;
            _txtDeviceId.Text = s.DeviceId;
            _cboBrand.SelectedItem = s.Brand;
            _cboRole.SelectedItem = s.Role;
            _transport.SelectedIndex = s.Transport switch { "Serial" => 1, "Sdk" => 2, _ => 0 };
            UpdateScannerTransportFields();
            RefreshSdkPlugins(s.SdkPluginId);
            _sdkPlugin.SelectedItem = _sdkPlugin.Items.OfType<SdkPluginItem>()
                .FirstOrDefault(item => item.Plugin?.PluginId == s.SdkPluginId)
                ?? _sdkPlugin.Items.OfType<SdkPluginItem>().FirstOrDefault();
            UpdateSdkPluginState();
            RefreshModels();
            _cboModel.SelectedItem = _cboModel.Items.OfType<ModelItem>().FirstOrDefault(item => item.Value == s.Model);
            _serialPort.Text = s.SerialPortName.ToUpperInvariant();
            _serialBaud.Value = Clamp(s.BaudRate, _serialBaud);
            _serialData.Value = Clamp(s.DataBits, _serialData);
            _serialParity.SelectedItem = s.Parity;
            _serialStop.SelectedItem = s.StopBits;
            _txtIp.Text = s.Ip;
            _numPort.Value = Clamp(s.Port, _numPort);
            _cboTriggerModeCh.SelectedIndex = s.Mode == "Command" ? 1 : 0;
            _txtTriggerCommand.Text = AppConfig.Escape(s.TriggerCommand);
            _numTimeout.Value = Clamp(s.TimeoutMs, _numTimeout);
            _txtTerminator.Text = AppConfig.Escape(s.Terminator);
            _txtPrefix.Text = AppConfig.Escape(s.ResultPrefix);
            _txtNoRead.Text = s.NoReadString;
            // Preserve an existing value even if this app version does not offer it in the list.
            // Replacing it while merely opening Settings makes the page look dirty and can
            // trigger the discard prompt when navigating away without any user edits.
            if (!_cboEncoding.Items.Contains(s.EncodingName)) _cboEncoding.Items.Add(s.EncodingName);
            _cboEncoding.SelectedItem = s.EncodingName;
        }
        _loading = false;
    }

    private static decimal Clamp(int v, NumericUpDown n) => Math.Max(n.Minimum, Math.Min(n.Maximum, v));

    /// <summary>切走或保存前,把当前详情写回内存配置对象并刷新列表;切换设备互不串改。</summary>
    private void CommitCurrentToConfig()
    {
        PullEditorState();
        RefreshListItem();
    }

    /// <summary>把四页界面上的值同步到内存里的编辑配置(_cfg)。只读控件,不改界面。</summary>
    private void PullEditorState()
    {
        if (_current != null)
        {
            var s = _current;
            s.Enabled = _chkEnabled.Checked;
            s.Name = _txtName.Text.Trim();
            s.Brand = _cboBrand.SelectedItem?.ToString() ?? s.Brand;
            s.Model = (_cboModel.SelectedItem as ModelItem)?.Value ?? s.Model;
            s.Role = _cboRole.SelectedItem?.ToString() ?? s.Role;
            s.Transport = _transport.SelectedIndex switch { 1 => "Serial", 2 => "Sdk", _ => "Tcp" };
            s.SdkPluginId = (_sdkPlugin.SelectedItem as SdkPluginItem)?.Plugin?.PluginId ?? s.SdkPluginId;
            s.SerialPortName = _serialPort.Text.Trim().ToUpperInvariant();
            s.BaudRate = (int)_serialBaud.Value;
            s.DataBits = (int)_serialData.Value;
            s.Parity = _serialParity.SelectedItem?.ToString() ?? "None";
            s.StopBits = _serialStop.SelectedItem?.ToString() ?? "One";
            s.Ip = _txtIp.Text.Trim();
            s.Port = (int)_numPort.Value;
            s.Mode = _cboTriggerModeCh.SelectedIndex == 1 ? "Command" : "Passive";
            s.TriggerCommand = AppConfig.Unescape(_txtTriggerCommand.Text);
            s.Terminator = AppConfig.Unescape(_txtTerminator.Text);
            s.ResultPrefix = AppConfig.Unescape(_txtPrefix.Text);
            s.NoReadString = _txtNoRead.Text;
            s.EncodingName = _cboEncoding.SelectedItem?.ToString() ?? "ASCII";
            s.TimeoutMs = (int)_numTimeout.Value;
        }
        ApplyConnection(_cfg.Plc);
        _cfg.RunMode = _cboMode.SelectedIndex == 0 ? "Sim" : "Real";
        _cfg.ScanMode = _scanMode.SelectedIndex == 1 ? "Listener" : "PlcTrigger";
        var webhookEvents = new List<string>();
        if (_webhookScan.Checked) webhookEvents.Add(WebhookDispatcher.ScanRecorded);
        if (_webhookAlarm.Checked) webhookEvents.Add(WebhookDispatcher.PlcAlarm);
        _cfg.Webhook = new WebhookConfig
        {
            Enabled = _enableWebhook.Checked, Url = _webhookUrl.Text.Trim(),
            AuthType = WebhookAuthTypes[Math.Max(0, _webhookAuth.SelectedIndex)], Secret = _webhookSecret.Text,
            Events = webhookEvents,
        };
        _cfg.SimAutoTrigger = _chkSimAuto.Checked;
        _cfg.SimTriggerIntervalMs = (int)_numSimInterval.Value;
        _cfg.DuplicateTransmissionWindowMs = (int)_numDuplicateTransmissionWindow.Value;
        if (Session.IsAdmin && _language.SelectedItem is string language)
            _cfg.Language = Strings.Normalize(language);
        try
        {
            _cfg.Storage.DataDir = ResolveStoragePath(_txtDataDir.Text);
            _cfg.Storage.CsvDir = ResolveStoragePath(_txtCsvDir.Text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 目录输入到一半还不合法:这里不抛,保存时会提示
        }
    }

    private void RefreshListItem()
    {
        var item = _lstScanners.Items.OfType<ScannerItem>().FirstOrDefault(x => ReferenceEquals(x.Config, _current));
        if (item == null) return;
        var index = _lstScanners.Items.IndexOf(item);
        var selection = _lstScanners.SelectedIndex;
        var wasLoading = _loading;
        _loading = true;
        try
        {
            _lstScanners.Items[index] = item;
            if (_lstScanners.SelectedIndex != selection) _lstScanners.SelectedIndex = selection;
        }
        finally { _loading = wasLoading; }
    }

    private void RefreshModels()
    {
        _cboModel.Items.Clear();
        var pluginId = (_sdkPlugin.SelectedItem as SdkPluginItem)?.Plugin?.PluginId;
        foreach (var m in ScannerDrivers.Models(_cboBrand.SelectedItem?.ToString() ?? "Keyence",
                     _transport.SelectedIndex == 2 ? "Sdk" : "Tcp", pluginId))
            _cboModel.Items.Add(new ModelItem(m));
        if (_cboModel.Items.Count > 0) _cboModel.SelectedIndex = 0;
    }

    /// <summary>
    /// 型号下拉项。下拉框里显示的是型号名,通配项"其他"按界面语言显示;
    /// 配置文件里存的始终是 <see cref="ModelItem.Value"/>(即预设表里的型号值),不随语言变化。
    /// </summary>
    internal sealed record ModelItem(string Value)
    {
        public override string ToString() => Value == ScannerDrivers.AnyModel ? Tr(Value) : Value;
    }

    private sealed record SdkPluginItem(IScannerSdkPlugin? Plugin, string Label)
    {
        public override string ToString() => Label;
    }

    private void RefreshSdkPlugins(string? preferredId = null)
    {
        _sdkPlugin.Items.Clear();
        var plugins = ScannerSdkPlugins.ForBrand(_cboBrand.SelectedItem?.ToString() ?? "");
        foreach (var plugin in plugins) _sdkPlugin.Items.Add(new SdkPluginItem(plugin, plugin.DisplayName));
        if (_sdkPlugin.Items.Count == 0)
            _sdkPlugin.Items.Add(new SdkPluginItem(null, Tr("未安装此品牌 SDK 插件")));
        _sdkPlugin.SelectedItem = _sdkPlugin.Items.OfType<SdkPluginItem>()
            .FirstOrDefault(item => item.Plugin?.PluginId.Equals(preferredId, StringComparison.OrdinalIgnoreCase) == true)
            ?? _sdkPlugin.Items[0];
        UpdateSdkPluginState();
    }

    private void UpdateSdkPluginState()
    {
        var item = _sdkPlugin.SelectedItem as SdkPluginItem;
        _sdkPluginState.Text = item?.Plugin is { } plugin
            ? TrF("已加载 {0} · API v{1}", plugin.DisplayName, plugin.ApiMajorVersion)
            : TrF("未检测到插件。放入 {0}", ScannerSdkPlugins.PluginDirectory);
    }

    private void AddScanner()
    {
        if (!EnsureEditable()) return;
        var s = new ScannerChannelConfig
        {
            Name = TrF("扫码枪{0}", _cfg.Scanners.Count + 1),
        };
        ScannerDrivers.Resolve(s.Brand).ApplyDefaults(s);
        _cfg.Scanners.Add(s);
        _lstScanners.Items.Add(new ScannerItem(s));
        _lstScanners.SelectedIndex = _lstScanners.Items.Count - 1;
    }

    private void DeleteScanner()
    {
        if (!EnsureEditable()) return;
        if (_lstScanners.SelectedItem is not ScannerItem item) return;
        if (ScanDialog.Show(this, TrF("确认删除扫码器「{0}」?\n历史记录按设备 ID 归属保留,不会随配置删除。", item.Config.Name), Tr("确认删除"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _cfg.Scanners.Remove(item.Config);
        _current = null;
        _loading = true;
        _lstScanners.Items.Remove(item);
        _loading = false;
        _lstScanners.SelectedIndex = _lstScanners.Items.Count > 0 ? Math.Max(0, _lstScanners.SelectedIndex - 1) : -1;
        if (_lstScanners.Items.Count == 0)
        {
            _current = null;
        }
    }

    private void ApplyPreset()
    {
        if (!EnsureEditable()) return;
        if (_current == null) return;
        CommitCurrentToConfig();
        var tmp = new ScannerChannelConfig();
        tmp.Model = (_cboModel.SelectedItem as ModelItem)?.Value ?? _current.Model;
        tmp.Brand = _current.Brand;
        tmp.Transport = _current.Transport;
        tmp.SdkPluginId = (_sdkPlugin.SelectedItem as SdkPluginItem)?.Plugin?.PluginId ?? _current.SdkPluginId;
        if (tmp.Transport == "Sdk" && (_sdkPlugin.SelectedItem as SdkPluginItem)?.Plugin == null)
        {
            ScanDialog.Show(this, TrF("品牌「{0}」尚未安装原生 SDK 插件。请先部署插件，再应用型号预设。", tmp.Brand),
                Tr("SDK 插件未安装"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ScannerDrivers.ApplyDefaults(tmp);
        _current.Role = tmp.Role;
        _current.SdkPluginId = tmp.SdkPluginId;
        _current.Port = tmp.Port;
        _current.Mode = tmp.Mode;
        _current.TriggerCommand = tmp.TriggerCommand;
        _current.Terminator = tmp.Terminator;
        _current.EncodingName = tmp.EncodingName;
        Logger.Info($"参数设置：为扫码器「{_current.Name}」应用型号默认参数");
        // IP/名称/启用状态保留,不覆盖
        OnSelectScanner();
        ScanDialog.Show(this, Tr("已应用型号默认参数;请对照设备说明书核对端口、指令与结束符。"), Tr("预设已应用"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---------- 保存 ----------

    private async Task TestScannerAsync(bool read)
    {
        CommitCurrentToConfig();
        if (_current == null) return;
        var candidate = _cfg.Clone().Scanners.Single(s => s.DeviceId == _current.DeviceId);
        var simulated = _cboMode.SelectedIndex == 0;
        WriteScannerTestLog(LogLevel.Info, TrF("扫码器「{0}」开始测试连接", candidate.Name));
        try
        {
            using var channel = ScannerDrivers.Create(candidate, simulated);
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<ScanResultEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.ConnectionChanged += (_, up) => { if (up) connected.TrySetResult(); };
            channel.ResultReceived += (_, item) => response.TrySetResult(item);
            channel.Start();
            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(candidate.TimeoutMs, 500, 15000));
            await connected.Task.WaitAsync(timeout);
            if (IsDisposed) return;
            WriteScannerTestLog(LogLevel.Ok, TrF("扫码器「{0}」连接测试成功", candidate.Name));
            if (!read)
            {
                ScanDialog.Show(this, TrF("扫码器「{0}」已连接", candidate.Name));
                return;
            }
            WriteScannerTestLog(LogLevel.Info, TrF("扫码器「{0}」开始试扫", candidate.Name));
            if (!simulated && !candidate.Mode.Equals("Command", StringComparison.OrdinalIgnoreCase))
            {
                WriteScannerTestLog(LogLevel.Info, TrF("扫码器「{0}」为被动接收，等待设备触发", candidate.Name));
                ScanDialog.Show(this, Tr("当前为被动接收，请在确认后通过扫码器本身触发一次读码。"));
            }
            else
                await Task.Run(channel.TriggerRead);
            var item = await response.Task.WaitAsync(timeout);
            if (!IsDisposed)
            {
                var result = item.Barcode.Length == 0 ? Tr("设备返回未读码") : TrF("解析结果：{0}", item.Barcode);
                var raw = item.RawFrame.Length == 0 ? "" : TrF("\n原始帧：{0}", item.RawFrame);
                WriteScannerTestLog(item.Barcode.Length == 0 ? LogLevel.Warn : LogLevel.Ok,
                    TrF("扫码器「{0}」试扫结果：{1}{2}", candidate.Name, result, raw));
                ScanDialog.Show(this, result + raw, Tr("试扫结果"));
            }
        }
        catch (Exception ex)
        {
            WriteScannerTestLog(LogLevel.Error, TrF("扫码器「{0}」测试失败：{1}", candidate.Name, ex.Message));
            if (!IsDisposed) ScanDialog.Show(this, TrF("扫码器测试失败：{0}", ex.Message));
        }
    }

    private void WriteScannerTestLog(LogLevel level, string message)
    {
        Logger.WritePublic(level, message);
    }

    private void ApplyConnection(PlcConfig plc)
    {
        plc.Enabled = _chkPlc.Checked;
        plc.Protocol = PlcProtocols[Math.Max(0, _plcProtocol.SelectedIndex)];
        plc.S7Cpu = _s7Cpu.SelectedItem?.ToString() ?? "S71200";
        plc.S7Rack = (short)_s7Rack.Value;
        plc.S7Slot = (short)_s7Slot.Value;
        plc.FinsSourceNode = (byte)_finsSource.Value;
        plc.FinsDestinationNode = (byte)_finsDestination.Value;
        plc.UnitId = (byte)_plcUnit.Value;
        plc.Ip = _txtPlcIp.Text.Trim();
        plc.Port = (int)_numPlcPort.Value;
        plc.PollIntervalMs = (int)_numPoll.Value;
        plc.HeartbeatEnabled = _chkHeartbeat.Checked;
        plc.HeartbeatDevice = _txtHeartbeat.Text.Trim();
    }

    private Control BuildRules()
    {
        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var add = Theme.MakeButton(Tr("添加工位"), Theme.Primary, Color.White, 94);
        var edit = Theme.MakeButton(Tr("编辑"), Theme.PrimarySoft, Theme.PrimaryDark, 72);
        var remove = Theme.MakeButton(Tr("删除"), Theme.PanelBg, Theme.Danger, 72);
        add.Click += (_, _) => { Logger.Info("参数设置：添加工位规则"); EditRule(-1); };
        edit.Click += (_, _) => { if (_rules.SelectedIndex >= 0) { Logger.Info("参数设置：编辑工位规则"); EditRule(_rules.SelectedIndex); } };
        remove.Click += (_, _) =>
        {
            var index = _rules.SelectedIndex;
            if (index < 0) return;
            Logger.Info("参数设置：删除工位规则");
            _cfg.Plc.WordRules.RemoveAt(index);
            RefreshRules();
        };
        _rules.DoubleClick += (_, _) => { if (_rules.SelectedIndex >= 0) EditRule(_rules.SelectedIndex); };
        host.Controls.Add(_rules);
        host.Controls.Add(Theme.MakeControlRow(DockStyle.Bottom, 48, Theme.PageBg, false, add, edit, remove));
        host.Controls.Add(new Label
        {
            Dock = DockStyle.Top, Height = 46, TextAlign = ContentAlignment.MiddleLeft,
            Text = Tr("PLC 触发模式读取请求后扫码。监听模式直接保存扫码器上传结果，推送 PLC 后等待其清除结果寄存器确认。"),
        });
        return host;
    }

    private void RefreshRules()
    {
        _rules.Items.Clear();
        foreach (var rule in _cfg.Plc.WordRules)
        {
            var targets = rule.ScannerIds.Select(id => _cfg.Scanners.FirstOrDefault(x => x.DeviceId == id)?.Name ?? Tr("设备不存在"));
            _rules.Items.Add($"{rule.Name}  {rule.RequestAddress}={rule.RequestValue}  →  {string.Join(Tr("、"), targets)}  →  {rule.ResultAddress} ({rule.SuccessValue}/{rule.FailureValue})");
        }
    }

    private void EditRule(int index)
    {
        if (!EnsureEditable()) return;
        CommitCurrentToConfig();
        var prefix = _plcProtocol.SelectedIndex switch { 1 or 5 => "H", 2 or 4 => "DB1.DBW", _ => "D" };
        var stride = _plcProtocol.SelectedIndex is 2 or 4 ? 2 : 1;
        var used = _cfg.Plc.WordRules.SelectMany(rule => new[] { rule.RequestAddress, rule.ResultAddress })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_chkHeartbeat.Checked) used.Add(_txtHeartbeat.Text.Trim());
        var offset = 100;
        while (used.Contains($"{prefix}{offset}") || used.Contains($"{prefix}{offset + stride}")) offset += stride * 2;
        var rule = index >= 0 ? _cfg.Plc.WordRules[index] : new PlcWordRule
        {
            Name = _cfg.Plc.WordRules.Count == 0 ? Tr("上料") : TrF("工位 {0}", _cfg.Plc.WordRules.Count + 1),
            RequestAddress = $"{prefix}{offset}",
            ResultAddress = $"{prefix}{offset + stride}",
        };
        var name = new TextBox { Text = rule.Name };
        var request = new TextBox { Text = rule.RequestAddress };
        var result = new TextBox { Text = rule.ResultAddress };
        static NumericUpDown Word(ushort value) => new() { Maximum = ushort.MaxValue, Value = value };
        var idle = Word(rule.IdleValue);
        var trigger = Word(rule.RequestValue);
        var success = Word(rule.SuccessValue);
        var failure = Word(rule.FailureValue);
        var barcode = new TextBox { Text = rule.BarcodeAddress };
        var barcodeWords = new NumericUpDown { Minimum = 1, Maximum = 120, Value = Math.Clamp(rule.BarcodeWords, 1, 120) };
        var duplicatePolicy = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        duplicatePolicy.Items.AddRange([Tr("允许并标记"), Tr("告警并允许"), Tr("拒绝并回写失败")]);
        duplicatePolicy.SelectedIndex = rule.DuplicatePolicy switch { "Allow" => 0, "Reject" => 2, _ => 1 };
        var duplicateAllStations = new CheckBox { Text = Tr("跨所有工位检查"), AutoSize = true, Checked = rule.DuplicateScope == "AllStations" };
        var duplicateDays = new NumericUpDown { Minimum = 1, Maximum = 3650, Value = Math.Clamp(rule.DuplicateLookbackDays, 1, 3650) };
        var all = new CheckBox { Text = Tr("全部绑定扫码器成功才算成功"), Checked = rule.RequireAll, AutoSize = true };
        var scanners = _cfg.Scanners.ToArray();
        var assignedElsewhere = _cfg.IsListener
            ? _cfg.Plc.WordRules.Where((_, ruleIndex) => ruleIndex != index)
                .SelectMany(otherRule => otherRule.ScannerIds).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var targets = new CheckedListBox
        {
            CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.None,
            Size = new Size(660, Math.Clamp(scanners.Length * 24 + 4, 56, 220)),
        };
        for (var i = 0; i < scanners.Length; i++)
        {
            var occupied = assignedElsewhere.Contains(scanners[i].DeviceId);
            var label = !scanners[i].Enabled ? TrF("{0}（已停用）", scanners[i].Name)
                : occupied ? TrF("{0}（已被其他工位绑定）", scanners[i].Name) : scanners[i].Name;
            targets.Items.Add(label, scanners[i].Enabled && !occupied && rule.ScannerIds.Contains(scanners[i].DeviceId));
        }
        using var scannerDropdown = new ToolStripDropDown { AutoClose = true, Padding = Padding.Empty };
        scannerDropdown.Items.Add(new ToolStripControlHost(targets)
        {
            AutoSize = false, Size = targets.Size, Margin = Padding.Empty, Padding = Padding.Empty,
        });
        var scannerPicker = new Panel { Dock = DockStyle.Fill, Height = 34 };
        var scannerSelection = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, TabStop = false };
        var scannerPickerButton = new Button { Dock = DockStyle.Right, Width = 36, Text = "▼" };
        scannerPicker.Controls.Add(scannerSelection);
        scannerPicker.Controls.Add(scannerPickerButton);
        using var scannerToolTip = new ToolTip();
        void UpdateScannerSelection()
        {
            var selected = targets.CheckedItems.Cast<string>().ToArray();
            scannerSelection.Text = selected.Length == 0
                ? Tr("请选择扫码器")
                : TrF("{0} 台已选：{1}", selected.Length, string.Join(Tr("、"), selected));
            scannerToolTip.SetToolTip(scannerSelection, string.Join(Tr("、"), selected));
        }
        targets.ItemCheck += (_, e) =>
        {
            if (!scanners[e.Index].Enabled || assignedElsewhere.Contains(scanners[e.Index].DeviceId))
                e.NewValue = CheckState.Unchecked;
            targets.BeginInvoke((Action)UpdateScannerSelection);
        };
        scannerPickerButton.Click += (_, _) => scannerDropdown.Show(scannerPicker, new Point(0, scannerPicker.Height));
        scannerSelection.Click += (_, _) => scannerDropdown.Show(scannerPicker, new Point(0, scannerPicker.Height));
        UpdateScannerSelection();
        using var dialog = new Form { Text = Tr("工位配置"), ShowInTaskbar = false };
        Theme.ApplyForm(dialog);
        dialog.ClientSize = new Size(720, 800);
        var requestGroup = BuildPlcCard(Tr("工位与请求"), 2, [
            (Tr("工位名称"), name), (Tr("请求地址"), request),
            (Tr("空闲值"), idle), (Tr("请求值"), trigger),
        ]);
        var resultGroup = BuildPlcCard(Tr("结果回写"), 2, [
            (Tr("结果地址"), result), (Tr("成功条件"), all),
            (Tr("成功值"), success), (Tr("失败值"), failure),
        ]);
        var barcodeGroup = BuildPlcCard(Tr("条码回写（监听模式可选）"), 2, [
            (Tr("条码首地址（监听模式可选）"), barcode), (Tr("条码字数"), barcodeWords),
        ]);
        var duplicateGroup = BuildPlcCard(Tr("重复产品 ID 处理"), 3, [
            (Tr("重复策略"), duplicatePolicy), (Tr("检查范围"), duplicateAllStations), (Tr("回溯天数"), duplicateDays),
        ]);
        var scannerLabel = new Label { Text = Tr("选择本工位的扫码设备（可多选）"), Dock = DockStyle.Fill, Height = 27 };
        var scannerNote = new Label
        {
            Text = _cfg.IsListener
                ? Tr("监听模式下，每台扫码器只能绑定一个工位；各设备到码分别保存并推送。")
                : Tr("PLC触发模式下，可将扫码器复用到多个工位；工位请求按顺序处理。"),
            Dock = DockStyle.Fill, ForeColor = Theme.TextMuted, Height = 42,
        };
        var ok = Theme.MakeButton(Tr("确定"), Theme.Primary, Color.White, 80);
        var cancel = Theme.MakeButton(Tr("取消"), Theme.PanelBg, Theme.Text, 80);
        ok.Height = cancel.Height = 32;
        cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || request.Text.Trim().Length == 0 ||
                result.Text.Trim().Length == 0 || targets.CheckedIndices.Count == 0)
            {
                ScanDialog.Show(dialog, Tr("请填写工位和请求、结果地址，并选择扫码器"));
                return;
            }
            rule.Name = name.Text.Trim();
            rule.RequestAddress = request.Text.Trim();
            rule.ResultAddress = result.Text.Trim();
            rule.IdleValue = (ushort)idle.Value;
            rule.RequestValue = (ushort)trigger.Value;
            rule.SuccessValue = (ushort)success.Value;
            rule.FailureValue = (ushort)failure.Value;
            rule.RequireAll = all.Checked;
            rule.BarcodeAddress = barcode.Text.Trim();
            rule.BarcodeWords = (int)barcodeWords.Value;
            rule.DuplicatePolicy = duplicatePolicy.SelectedIndex switch { 0 => "Allow", 2 => "Reject", _ => "Alert" };
            rule.DuplicateScope = duplicateAllStations.Checked ? "AllStations" : "Station";
            rule.DuplicateLookbackDays = (int)duplicateDays.Value;
            rule.ScannerIds = targets.CheckedIndices.Cast<int>().Select(i => scanners[i].DeviceId).ToList();
            if (index < 0) _cfg.Plc.WordRules.Add(rule);
            dialog.DialogResult = DialogResult.OK;
        };
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8,
            Padding = new Padding(10), BackColor = Theme.PageBg,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 175));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 175));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 115));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        requestGroup.Dock = resultGroup.Dock = barcodeGroup.Dock = duplicateGroup.Dock = scannerLabel.Dock = scannerNote.Dock = DockStyle.Fill;
        content.Controls.Add(requestGroup, 0, 0);
        content.Controls.Add(resultGroup, 0, 1);
        content.Controls.Add(barcodeGroup, 0, 2);
        content.Controls.Add(duplicateGroup, 0, 3);
        content.Controls.Add(scannerLabel, 0, 4);
        content.Controls.Add(scannerPicker, 0, 5);
        content.Controls.Add(scannerNote, 0, 6);
        content.Controls.Add(Theme.MakeControlRow(DockStyle.Fill, 48, Theme.PageBg, true, cancel, ok), 0, 7);
        dialog.Controls.Add(content);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        SimpleFormChrome.Apply(dialog);
        if (dialog.ShowDialog(this) == DialogResult.OK) RefreshRules();
    }

    // ---------- 按页保存 ----------

    private ConfigSection CurrentSection => (ConfigSection)Math.Max(0, _tabs?.SelectedIndex ?? 0);

    /// <summary>把某一页在编辑配置里的内容拷到目标配置上;其余页面保持目标配置原来的值。</summary>
    private static void CopySection(ConfigSection section, AppConfig from, AppConfig to)
    {
        switch (section)
        {
            case ConfigSection.Scanners:
                to.Scanners = from.Scanners;
                break;
            case ConfigSection.Plc:
                // 工位规则属于「工位联动」页;拷贝一份,不改编辑配置里的对象
                var rules = to.Plc.WordRules;
                to.Plc = from.Clone().Plc;
                to.Plc.WordRules = rules;
                break;
            case ConfigSection.Rules:
                to.Plc.WordRules = from.Plc.WordRules;
                break;
            case ConfigSection.Runtime:
                to.RunMode = from.RunMode;
                to.ScanMode = from.ScanMode;
                to.Language = from.Language;
                to.Webhook = from.Webhook;
                to.SimAutoTrigger = from.SimAutoTrigger;
                to.SimTriggerIntervalMs = from.SimTriggerIntervalMs;
                to.DuplicateTransmissionWindowMs = from.DuplicateTransmissionWindowMs;
                to.Storage = from.Storage;
                break;
        }
    }

    /// <summary>哪些页面上有还没保存的修改。</summary>
    private List<ConfigSection> DirtyPages()
    {
        var dirty = new List<ConfigSection>();
        try
        {
            PullEditorState();
            var baseline = _editorBaseline;
            if (baseline == null) return dirty;
            foreach (var section in AllSections)
            {
                var probe = baseline.Clone();
                CopySection(section, _cfg, probe);
                if (ConfigAudit.Diff(baseline, probe).Count > 0) dirty.Add(section);
            }
        }
        catch
        {
            // 输入到一半的非法值不在这里处理,保存时会给出提示
        }
        return dirty;
    }

    /// <summary>标签页标题前用圆点标出还没保存的页面。</summary>
    private void UpdateDirtyMarkers()
    {
        if (_tabs is null || _loading) return;
        var dirty = DirtyPages();
        for (var i = 0; i < _tabs.TabCount; i++)
        {
            var text = (dirty.Contains((ConfigSection)i) ? "● " : "") + PageTitles[i];
            if (_tabs.TabPages[i].Text != text) _tabs.TabPages[i].Text = text;
        }
    }

    internal void ShowPage(ConfigSection section) => _tabs!.SelectedIndex = (int)section;

    /// <summary>本页自己的检查:界面层的检查加上配置项的格式检查。返回第一处问题和它所在的页面。</summary>
    private ConfigError? PageError(AppConfig merged, ConfigSection section)
    {
        switch (section)
        {
            case ConfigSection.Scanners:
                if (merged.Scanners.GroupBy(s => s.DeviceId, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                    return new(ConfigSection.Scanners, Tr("检测到重复的设备 ID，请删除重复配置后重新添加设备。"));
                if (merged.Scanners.GroupBy(s => s.Name.Trim(), StringComparer.OrdinalIgnoreCase).Any(g => g.Key.Length == 0 || g.Count() > 1))
                    return new(ConfigSection.Scanners, Tr("扫码器名称不能为空或重复。"));
                if (!merged.Scanners.Any(s => s.Enabled))
                    return new(ConfigSection.Scanners, Tr("至少保留一台启用扫码器;如需停用请取消勾选「启用该设备」。"));
                break;
            case ConfigSection.Runtime:
                // M9:存储目录可写性校验,失败明确报错,不静默回退到其他目录
                foreach (var (label, text) in new[] { (Tr("数据库目录"), _txtDataDir.Text), (Tr("CSV 导出目录"), _txtCsvDir.Text) })
                {
                    if (text.Trim().Length == 0) continue;
                    try
                    {
                        var absolute = ResolveStoragePath(text);
                        Directory.CreateDirectory(absolute);
                        var probe = Path.Combine(absolute, $".write-test-{Guid.NewGuid():N}");
                        File.WriteAllText(probe, "ok");
                        File.Delete(probe);
                    }
                    catch (Exception ex)
                    {
                        return new(ConfigSection.Runtime, TrF("{0}不可用：{1}\n{2}\n请检查磁盘与权限后再保存。", label, text.Trim(), ex.Message));
                    }
                }
                if (merged.Webhook.Enabled)
                {
                    try { WebhookDispatcher.Endpoint(merged.Webhook); }
                    catch (Exception ex) when (ex is ArgumentException or UriFormatException)
                    {
                        return new(ConfigSection.Runtime, TrF("Webhook 接收地址无效：{0}", ex.Message));
                    }
                    if (merged.Webhook.Events.Count == 0)
                        return new(ConfigSection.Runtime, Tr("Webhook 至少要订阅一个事件（扫码记录或 PLC 报警）。"));
                }
                break;
        }
        return PlcLinks.FindError(merged, section);
    }

    /// <summary>数据库目录变了要单独确认:现有数据库不会自动搬过去。</summary>
    private bool ConfirmDataDirectoryChange(string newDataDirectory)
    {
        var previousDataDir = AppConfig.NormalizeStoragePath(_target.Storage.DataDir);
        if (string.Equals(previousDataDir, newDataDirectory, StringComparison.OrdinalIgnoreCase)) return true;
        return ScanDialog.Show(this,
                TrF("数据库目录将从：\n{0}\n\n改为：\n{1}\n\n当前数据库不会在线迁移；新目录在下次启动生效。保存前请停止扫码并按 README 备份、复制和验证 records.db。是否保存？", previousDataDir, newDataDirectory),
                Tr("确认数据库目录变更"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    /// <summary>
    /// 按页保存:只把当前页写进配置文件,也只校验当前页自己的内容。别的页还没保存的修改留在界面上,
    /// 等各自保存;配置整体能不能运行,由启动自动扫码前的整体校验把关。
    /// </summary>
    private void SaveValues()
    {
        if (!EnsureEditable()) return;
        var section = CurrentSection;
        var page = PageTitles[(int)section];
        var batch = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var time = DateTime.Now;
        var name = Session.CurrentName;
        var role = Session.Current?.Role ?? "";
        // 审计记录和文件日志固定用中文:结果码、页名和摘要模板都不翻译。只有校验原因是当时的界面文案,
        // 跟随操作者使用的界面语言。Audit(...) 是"这段文字刻意不翻译"的标记,LanguageTests 据此放行。
        string Audit(string template, params object?[] args) => args.Length > 0 ? string.Format(template, args) : template;
        var who = Audit("操作人={0}({1})", name, role);
        var pageZh = PageTitlesZh[(int)section];
        ConfigAuditEntry Entry(string result, string reason, IReadOnlyList<ConfigChange> changes) => new()
        {
            BatchId = batch, Time = time, Operator = name, Role = role, Result = result, Reason = reason, Changes = changes,
        };
        // 审计:文件日志立即可查,数据库里的审计表随数据库备份;写库失败不影响保存
        void Record(ConfigAuditEntry entry, LogLevel level, string summary)
        {
            Logger.WritePublic(level, summary);
            foreach (var change in entry.Changes)
                Logger.WritePublic(LogLevel.Info, Audit("参数改动[{0}] {1}: {2} → {3} {4}", pageZh, change.Path, change.OldValue, change.NewValue, who));
            try { _db?.InsertConfigAudit(entry); }
            catch (Exception ex) { Logger.Warn($"审计记录写入数据库失败(文件日志里已有): {ex.Message}"); }
        }
        IReadOnlyList<ConfigChange> changes = [];
        try
        {
            CommitCurrentToConfig();
            var merged = _target.Clone();
            CopySection(section, _cfg, merged);
            changes = ConfigAudit.Diff(_target, merged);
            var dataDirectoryChanged = section == ConfigSection.Runtime &&
                !string.Equals(_target.Storage.DataDir, merged.Storage.DataDir, StringComparison.OrdinalIgnoreCase);

            var error = PageError(merged, section);
            if (error != null)
            {
                Record(Entry(ConfigAuditEntry.ResultRejected, error.Message, changes), LogLevel.Warn, Audit("参数保存被拒绝[{0}] {1}：{2}", pageZh, who, error.Message));
                ShowPage(error.Section);
                ScanDialog.Show(this, TrF("{0}\n\n「{1}」的内容没有保存。", error.Message, PageTitles[(int)error.Section]),
                    Tr("无法保存"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (section == ConfigSection.Runtime && !ConfirmDataDirectoryChange(merged.Storage.DataDir))
            {
                Record(Entry(ConfigAuditEntry.ResultCancelled, ConfigAuditEntry.ReasonDataDirectoryChangeUnconfirmed, []), LogLevel.Info, Audit("参数保存被取消[{0}] {1}：未确认数据库目录变更", pageZh, who));
                return;
            }

            merged.Save();
            _target.CopyFrom(merged);
            if (_editorBaseline != null) CopySection(section, _cfg.Clone(), _editorBaseline);
            var languageChanged = !string.Equals(Strings.Language, _target.Language, StringComparison.OrdinalIgnoreCase);
            if (languageChanged)
            {
                Strings.Use(_target.Language);
                LanguageChanged?.Invoke();
            }
            Record(Entry(ConfigAuditEntry.ResultSaved, "", changes), LogLevel.Ok, Audit("参数已保存[{0}]，改动 {1} 项 {2}", pageZh, changes.Count, who));
            if (dataDirectoryChanged)
                ScanDialog.Show(this, Tr("数据库目录配置已保存，将在下次启动生效。当前进程仍使用原数据库；请完成备份和迁移后再重启。"),
                    Tr("需要重启"), MessageBoxButtons.OK, MessageBoxIcon.Information);

            var others = DirtyPages();
            UpdateDirtyMarkers();
            // 跨页的联动问题不拦保存,这里提前提醒;启动自动扫码时还会整体校验一次
            var pending = PlcLinks.FindError(_target, null);
            _saveState.Text = others.Count == 0
                ? TrF("{0} 已保存 {1:HH:mm:ss}", page, time)
                : TrF("{0} 已保存；未保存：{1}", page, string.Join(Tr("、"), others.Select(item => PageTitles[(int)item])));
            if (pending != null)
                ScanDialog.Show(this,
                    TrF("{0} 已保存。\n\n提醒：{1}\n请到「{2}」处理。开始自动扫码前会检查整体配置，没处理会无法启动。", page, pending.Message, PageTitles[(int)pending.Section]),
                    Tr("已保存，还有一项待处理"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (!dataDirectoryChanged)
                ScanDialog.Show(this, TrF("{0} 已保存。", page), Tr("保存成功"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Record(Entry(ConfigAuditEntry.ResultFailed, $"{ex.GetType().Name} {ex.Message}", changes), LogLevel.Error,
                Audit("参数保存失败[{0}] {1}：{2} {3}", pageZh, who, ex.GetType().Name, ex.Message));
            ScanDialog.Show(this, Tr("保存失败: ") + ex.Message);
        }
    }
}
