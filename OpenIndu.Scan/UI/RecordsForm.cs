using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

/// <summary>生产记录查询、分页与导出。</summary>
public sealed class RecordsForm : Form
{
    private readonly Database _db;
    private readonly string _csvDir;
    private readonly QueryDatePicker _dtFrom = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd" };
    private readonly QueryDatePicker _dtTo = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd" };
    private readonly TextBox _txtBarcode = new() { PlaceholderText = Tr("输入产品 ID") };
    private readonly ComboBox _cboDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DataGridView _grid = new();
    private readonly Label _lblCount = new() { AutoSize = true, ForeColor = Theme.TextMuted, Font = Theme.FontSmall };
    private readonly Button _btnFirst = Theme.MakeButton(Tr("首页"), Theme.PrimarySoft, Theme.PrimaryDark, 68, outlined: true);
    private readonly Button _btnPrev = Theme.MakeButton(Tr("上一页"), Theme.PrimarySoft, Theme.PrimaryDark, 76, outlined: true);
    private readonly Button _btnNext = Theme.MakeButton(Tr("下一页"), Theme.PrimarySoft, Theme.PrimaryDark, 76, outlined: true);
    private readonly Button _btnLast = Theme.MakeButton(Tr("末页"), Theme.PrimarySoft, Theme.PrimaryDark, 68, outlined: true);
    private readonly ComboBox _cboPageSize = new() { Width = 72, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _timeFrom = new() { MaxLength = 8, TextAlign = HorizontalAlignment.Center, PlaceholderText = "HH:mm:ss" };
    private readonly TextBox _timeTo = new() { MaxLength = 8, TextAlign = HorizontalAlignment.Center, PlaceholderText = "HH:mm:ss" };
    private (DateTime From, DateTime To, string Product, string Device) _applied;
    private (DateTime From, DateTime To, string Product, string Device)? _displayedFilter;
    private int _page = 1;
    private int _queryVersion;
    private bool _exporting;
    private long _total;
    private (string DeviceId, string Channel)[] _devices = [];

    public RecordsForm(Database db, string csvDir)
    {
        _db = db;
        _csvDir = AppConfig.NormalizeStoragePath(csvDir);
        Text = Tr("生产记录");
        Theme.ApplyForm(this);
        Font = Theme.FontSmall;
        ClientSize = new Size(1120, 720);
        MinimumSize = new Size(860, 620);
        FormBorderStyle = FormBorderStyle.Sizable;

        ResetTimes();
        StylePicker(_cboDevice);
        StylePicker(_cboPageSize);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(8),
            BackColor = Theme.PageBg,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(BuildFilterCard(), 0, 0);
        root.Controls.Add(BuildGridCard(), 0, 1);
        root.Controls.Add(BuildPagerCard(), 0, 2);
        Controls.Add(root);

        Shown += async (_, _) =>
        {
            var loadDevices = LoadDevicesAsync();
            await ApplyQueryAsync();
            await loadDevices;
        };
        SimpleFormChrome.Apply(this, showMaximize: true);
    }

    private void ResetTimes()
    {
        var today = DateTime.Today;
        _dtFrom.Value = _dtTo.Value = today;
        _timeFrom.Text = "00:00:00";
        _timeTo.Text = "23:59:59";
    }

    private Control BuildDateField(string label, DateTimePicker date, TextBox time, int width)
    {
        StylePicker(date);
        StylePicker(time);
        date.AutoSize = time.AutoSize = false;
        date.Height = time.Height = _cboDevice.Height;
        time.BorderStyle = BorderStyle.FixedSingle;
        date.AccessibleName = label + Tr("日期");
        time.AccessibleName = label + Tr("时分秒");
        var pair = new TableLayoutPanel
        {
            Height = _cboDevice.Height, BackColor = Theme.PanelBg, ColumnCount = 2, RowCount = 1,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        pair.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        date.Dock = time.Dock = DockStyle.Fill;
        date.Margin = time.Margin = Padding.Empty;
        pair.Controls.Add(date, 0, 0);
        pair.Controls.Add(time, 1, 0);
        return BuildFilterField(label, pair, width);
    }

    private Control BuildFilterCard()
    {
        var card = Theme.MakeCard();
        card.Dock = DockStyle.Top;
        // 不用自动高度:允许换行的 FlowLayoutPanel 上报的 PreferredSize 是按"不换行"算的,
        // 筛选条件换到第二行时卡片不会跟着变高,第二行会被下面的表格盖住。
        // 这里让卡片的高度跟随筛选行的实际高度。
        card.AutoSize = false;
        card.Padding = new Padding(8, 5, 8, 5);
        card.Margin = new Padding(0, 0, 0, 6);

        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = Theme.PanelBg,
            Margin = Padding.Empty,
        };
        _txtBarcode.BorderStyle = BorderStyle.FixedSingle;
        _txtBarcode.AutoSize = false;
        _txtBarcode.Height = _cboDevice.Height;

        filters.Controls.Add(BuildFilterField(Tr("产品 ID"), _txtBarcode, 118));
        filters.Controls.Add(BuildDateField(Tr("开始时间"), _dtFrom, _timeFrom, 188));
        filters.Controls.Add(BuildDateField(Tr("结束时间"), _dtTo, _timeTo, 188));
        filters.Controls.Add(BuildFilterField(Tr("扫码设备"), _cboDevice, 118));

        void AlignInputs()
        {
            int height = _cboDevice.Height;
            foreach (Control input in new Control[] { _txtBarcode, _dtFrom, _timeFrom, _dtTo, _timeTo })
            {
                input.MinimumSize = new Size(0, height);
                input.MaximumSize = new Size(0, height);
                input.Height = height;
            }
            _dtFrom.Parent!.Height = _dtTo.Parent!.Height = height;
        }
        Shown += (_, _) => AlignInputs();
        _cboDevice.SizeChanged += (_, _) => AlignInputs();
        _cboDevice.Items.Add(Tr("全部设备"));
        _cboDevice.SelectedIndex = 0;

        var btnQuery = Theme.MakeButton(Tr("查询"), Theme.Primary, Color.White, 64, outlined: true);
        btnQuery.Click += async (_, _) => await ApplyQueryAsync();
        var btnReset = Theme.MakeButton(Tr("重置"), Theme.SurfaceMuted, Theme.Text, 56, outlined: true);
        btnReset.Click += async (_, _) =>
        {
            Logger.Info("生产记录：重置筛选条件");
            ResetTimes();
            _txtBarcode.Clear();
            _cboDevice.SelectedIndex = 0;
            await ApplyQueryAsync();
        };
        AcceptButton = btnQuery;
        foreach (var button in new[] { btnQuery, btnReset })
        {
            button.Height = FilterHeight;
            button.Font = Theme.FontSmall;
            button.Margin = new Padding(3, FilterLabelHeight, 0, 2);
            filters.Controls.Add(button);
        }

        card.Controls.Add(filters);
        FollowFlowHeight(card, filters);
        return card;
    }

    /// <summary>
    /// 让卡片的高度跟随一个会换行的流式面板:按卡片当前宽度实测面板换行后需要的高度。
    /// 流式面板对外的 PreferredSize 是按"不换行"算的,卡片不能靠自动高度;窗口变窄(或文字更长的语言)
    /// 时筛选条件会换到第二行,卡片必须跟着变高,否则第二行会被下面的内容盖住。
    /// </summary>
    private static void FollowFlowHeight(Control card, FlowLayoutPanel flow)
    {
        void Fit()
        {
            var available = Math.Max(360, card.ClientSize.Width - card.Padding.Horizontal);
            int height = flow.GetPreferredSize(new Size(available, 0)).Height + card.Padding.Vertical;
            if (card.Height != height) card.Height = height;
        }
        card.Resize += (_, _) => Fit();
        // 面板里文字变了(例如记录数提示变长)会改变换行情况
        flow.ControlAdded += (_, e) =>
        {
            if (e.Control is { } added) added.SizeChanged += (_, _) => Fit();
        };
        foreach (Control control in flow.Controls) control.SizeChanged += (_, _) => Fit();
    }

    private Control BuildGridCard()
    {
        var card = Theme.MakeCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(1);
        card.Margin = new Padding(0, 0, 0, 6);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _grid.EnableHeadersVisualStyles = false;
        _grid.BackgroundColor = Theme.PanelBg;
        _grid.BorderStyle = BorderStyle.None;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.GridColor = Theme.Border;
        _grid.ColumnHeadersHeight = 32;
        _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.GridHead;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.FontSmall;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.GridHead;
        _grid.DefaultCellStyle.Font = Theme.FontSmall;
        _grid.DefaultCellStyle.BackColor = Theme.PanelBg;
        _grid.DefaultCellStyle.ForeColor = Theme.Text;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.PrimarySoft;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.PrimaryDark;
        _grid.DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
        _grid.RowTemplate.Height = 30;

        foreach (var (name, header) in new[] { ("id", "ID"), ("time", Tr("时间")), ("barcode", Tr("产品 ID")), ("channel", Tr("扫码枪")), ("duration", Tr("耗时(ms)")), ("duplicate", Tr("重复类型")), ("result", Tr("结果")), ("operator", Tr("操作员")) })
            _grid.Columns.Add(name, header);
        foreach (var (name, weight, min) in new[] { ("id", 6f, 50), ("time", 22f, 170), ("barcode", 32f, 130), ("channel", 11f, 100), ("duration", 9f, 80), ("duplicate", 12f, 92), ("result", 7f, 60), ("operator", 9f, 80) })
        {
            _grid.Columns[name]!.FillWeight = weight;
            _grid.Columns[name]!.MinimumWidth = min;
        }
        var timeColumn = _grid.Columns["time"]!;
        timeColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        timeColumn.Width = timeColumn.MinimumWidth;
        timeColumn.Resizable = DataGridViewTriState.False;

        // Reserve scrollbar space even on empty or short pages so querying cannot move columns.
        void SizeColumns()
        {
            var columns = _grid.Columns.Cast<DataGridViewColumn>().Where(c => c != timeColumn).ToArray();
            int extra = Math.Max(0, _grid.Width - SystemInformation.VerticalScrollBarWidth
                - timeColumn.Width - columns.Sum(c => c.MinimumWidth));
            float weight = columns.Sum(c => c.FillWeight);
            foreach (var column in columns)
                column.Width = column.MinimumWidth + (int)(extra * column.FillWeight / weight);
        }
        _grid.SizeChanged += (_, _) => SizeColumns();
        SizeColumns();
        card.Controls.Add(_grid);
        return card;
    }

    private Control BuildPagerCard()
    {
        var card = Theme.MakeCard();
        card.Dock = DockStyle.Bottom;
        card.AutoSize = false;
        card.Height = 80;
        card.Padding = new Padding(14, 8, 14, 8);
        card.Margin = Padding.Empty;

        var btnExport = Theme.MakeButton(Tr("导出 CSV"), Theme.Success, Color.White, 76, outlined: true);
        btnExport.Click += async (_, _) => await ExportCsvAsync();
        var perPage = new Label { Text = Tr("每页"), AutoSize = true, ForeColor = Theme.TextMuted };
        _lblCount.Font = Theme.FontSmall;
        _cboPageSize.Items.AddRange(["50", "100", "200"]);
        _cboPageSize.SelectedIndex = 0;

        _cboPageSize.SelectedIndexChanged += async (_, _) => await LoadDataAsync(1);


        _btnFirst.Click += async (_, _) => await LoadDataAsync(1);
        _btnPrev.Click += async (_, _) => await LoadDataAsync(Math.Max(1, _page - 1));
        _btnNext.Click += async (_, _) => await LoadDataAsync(_page + 1);
        _btnLast.Click += async (_, _) => await LoadDataAsync(PageCount());
        var buttons = new[] { _btnFirst, _btnPrev, _btnNext, _btnLast, btnExport };
        foreach (var button in buttons) button.Font = Theme.FontSmall;
        void MatchPageSize()
        {
            int height = _cboPageSize.Height;
            foreach (var button in buttons) button.Height = height;
            foreach (var label in new[] { _lblCount, perPage })
            {
                label.TextAlign = ContentAlignment.MiddleCenter;
                label.MinimumSize = new Size(0, height);
                label.MaximumSize = new Size(0, height);
            }
        }
        MatchPageSize();
        _cboPageSize.SizeChanged += (_, _) => MatchPageSize();
        Shown += (_, _) => MatchPageSize();
        // The complete pager is wider than a narrow embedded page in English. A
        // wrapping flow keeps every action reachable instead of clipping Export CSV.
        var pager = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = Theme.PanelBg,
            Margin = Padding.Empty,
            Padding = new Padding(4, 0, 4, 0),
        };
        pager.Controls.AddRange([perPage, _cboPageSize, _btnFirst, _btnPrev, _btnNext, _btnLast, btnExport, _lblCount]);
        foreach (Control item in pager.Controls)
        {
            item.Margin = new Padding(4, 2, 4, 2);
            item.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        }
        card.Controls.Add(pager);
        FollowFlowHeight(card, pager);
        return card;
    }

    private const int FilterLabelHeight = 22;
    private const int FilterHeight = 30;


    private static Control BuildFilterField(string label, Control control, int width)
    {
        var field = new Panel
        {
            Width = width,
            Height = FilterLabelHeight + FilterHeight,
            Margin = new Padding(0, 0, 6, 2),
            BackColor = Theme.PanelBg,
        };
        var host = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.PanelBg, AccessibleName = label,
            Padding = Padding.Empty,
        };

        if (control is not Panel) control.AccessibleName = label;
        control.Font = Theme.FontSmall;
        control.Enter += (_, _) => host.Invalidate();
        control.Leave += (_, _) => host.Invalidate();
        host.Controls.Add(control);
        host.Layout += (_, _) =>
        {
            var bounds = host.DisplayRectangle;
            control.SetBounds(bounds.Left, bounds.Top + Math.Max(0, (bounds.Height - control.Height) / 2),
                bounds.Width, control.Height);
        };
        field.Controls.Add(host);
        field.Controls.Add(new Label
        {
            Text = label, Dock = DockStyle.Top, Height = FilterLabelHeight,
            Font = Theme.FontSmall, ForeColor = Theme.TextMuted, TextAlign = ContentAlignment.MiddleLeft,
        });
        return field;
    }

    private static void StylePicker(Control control)
    {
        control.Font = Theme.FontSmall;
        control.ForeColor = Theme.Text;
        control.BackColor = Theme.PanelBg;
        control.Margin = Padding.Empty;
    }

    private async Task ApplyQueryAsync()
    {
        if (!QueryTimeRange.TryRead(_dtFrom.Value, _timeFrom.Text, _dtTo.Value, _timeTo.Text,
            out var from, out var to, out var error))
        {
            _lblCount.Text = error;
            return;
        }
        _applied = (from, to, _txtBarcode.Text.Trim(), SelectedDeviceId());
        await LoadDataAsync(1);
    }

    private static string DuplicateStatus(ScanRecord record) =>
        (record.DuplicateTransmission, record.DuplicateProduct) switch
        {
            (true, true) => Tr("设备与产品重复"),
            (true, false) => Tr("设备重复上报"),
            (false, true) => Tr("产品 ID 重复"),
            _ => "",
        };

    private int PageSize() => int.TryParse(_cboPageSize.Text, out var size) ? size : 50;
    private int PageCount() => Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize()));

    private string SelectedDeviceId() =>
        _cboDevice.SelectedIndex > 0 ? ((_cboDevice.SelectedIndex - 1) < _devices.Length ? _devices[_cboDevice.SelectedIndex - 1].DeviceId : "") : "";

    private async Task LoadDevicesAsync()
    {
        _cboDevice.Enabled = false;
        try
        {
            var devices = await Task.Run(_db.GetKnownDevices);
            if (IsDisposed) return;
            SetDevices(devices);
        }
        catch (Exception ex)
        {
            Logger.Error("读取扫码设备列表失败", ex);
            if (!IsDisposed) _lblCount.Text = Tr("读取扫码设备列表失败，仍可查询全部设备");
        }
        finally
        {
            if (!IsDisposed) _cboDevice.Enabled = true;
        }
    }

    private void SetDevices((string DeviceId, string Channel)[] devices)
    {
        _devices = devices;
        _cboDevice.Items.Clear();
        _cboDevice.Items.Add(Tr("全部设备"));
        foreach (var device in _devices)
            _cboDevice.Items.Add(device.Channel == device.DeviceId ? device.Channel : $"{device.Channel} ({device.DeviceId})");
        _cboDevice.DropDownWidth = Math.Max(_cboDevice.Width, _cboDevice.Items.Cast<string>()
            .Max(item => TextRenderer.MeasureText(item, _cboDevice.Font).Width) + 28);
        _cboDevice.SelectedIndex = 0;
    }

    private async Task LoadDataAsync(int page)
    {
        if (_applied.From == default || IsDisposed) return;
        var version = ++_queryVersion;
        var (from, to, product, device) = _applied;
        var size = PageSize();
        _lblCount.Text = Tr("正在查询…");
        _btnFirst.Enabled = _btnPrev.Enabled = _btnNext.Enabled = _btnLast.Enabled = false;
        try
        {
            var result = await Task.Run(() =>
            {
                var data = _db.QueryRecordsPage(from, to, product, device, page, size, exactTimes: true);
                var last = Math.Max(1, (int)Math.Ceiling(data.Total / (double)size));
                return page <= last ? data : _db.QueryRecordsPage(from, to, product, device, last, size, exactTimes: true);
            });
            if (IsDisposed || version != _queryVersion) return;
            _displayedFilter = (from, to, product, device);
            _total = result.Total;
            _page = result.Page;
            _grid.SuspendLayout();
            try
            {
                _grid.Rows.Clear();
                foreach (var record in result.Items)
                    _grid.Rows.Add(record.Id, record.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"), record.Barcode, record.Channel,
                        record.DurationMs, DuplicateStatus(record), record.Result, record.Operator);
            }
            finally { _grid.ResumeLayout(); }
            _lblCount.Text = TrF("第 {0} / {1} 页，共 {2} 条", _page, PageCount(), _total);
        }
        catch (Exception ex)
        {
            Logger.Error("查询生产记录失败", ex);
            if (!IsDisposed && version == _queryVersion) _lblCount.Text = TrF("查询失败：{0}", ex.Message);
        }
        finally
        {
            if (!IsDisposed && version == _queryVersion)
            {
                _btnFirst.Enabled = _btnPrev.Enabled = _page > 1;
                _btnNext.Enabled = _btnLast.Enabled = _page < PageCount();
            }
        }
    }

    private async Task ExportCsvAsync()
    {
        if (_exporting || _displayedFilter is not { } filter) return;
        _exporting = true;
        var (from, to, product, device) = _applied;
        try
        {
            await Task.Run(() => Directory.CreateDirectory(_csvDir));
            if (IsDisposed) return;
            using var dialog = new SaveFileDialog
            {
                Filter = Tr("CSV 文件|*.csv"),
                FileName = TrF("扫码记录_{0:yyyyMMdd}_{1:yyyyMMdd}.csv", from, to),
                InitialDirectory = _csvDir,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var output = dialog.FileName;
            var count = await Task.Run(() => CsvExporter.Export(_db.EnumerateRecords(from, to, product, device, exactTimes: true), output));
            if (IsDisposed) return;
            if (count == 0)
            {
                ScanDialog.Show(this, Tr("当前查询无数据"));
                return;
            }
            Logger.Info($"导出 {count} 条记录到 {dialog.FileName}");
            ScanDialog.Show(this, TrF("已导出 {0} 条记录", count));
        }
        catch (Exception ex)
        {
            Logger.Error("导出CSV失败", ex);
            if (!IsDisposed) ScanDialog.Show(this, Tr("导出失败: ") + ex.Message);
        }
        finally { _exporting = false; }
    }
}
