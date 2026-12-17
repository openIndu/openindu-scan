using System.Text;
using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

public sealed class LogForm : Form
{
    private readonly QueryDatePicker _from = DateInput();
    private readonly QueryDatePicker _to = DateInput();
    private readonly TextBox _fromTime = TimeInput("00:00:00");
    private readonly TextBox _toTime = TimeInput("23:59:59");
    private static QueryDatePicker DateInput() => new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 103 };
    private static TextBox TimeInput(string value) => new() { Text = value, Width = 73, MaxLength = 8, TextAlign = HorizontalAlignment.Center };
    private readonly ComboBox _level = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly TextBox _query = new() { AccessibleName = Tr("关键词"), Width = 82 };
    private readonly Label _status = new()
    {
        Width = 390, Height = 34, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.TextMuted,
    };
    private readonly ToolTip _statusTip = new();
    private readonly TextBox _viewer = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both, BorderStyle = BorderStyle.None,
        BackColor = Theme.PanelBg, Font = Theme.FontSmall, WordWrap = false,
    };
    private readonly Button _download = Theme.MakeButton(Tr("导出查询结果"), Theme.Primary, Color.White, 108);
    private CancellationTokenSource? _pending;
    private sealed record Filter(DateTime From, DateTime To, string Level, string Keyword);
    private Filter? _loaded;
    private static readonly string LogDirectory = Path.Combine(AppContext.BaseDirectory, "logs");

    public LogForm()
    {
        Text = Tr("日志");
        Theme.ApplyForm(this);
        Font = Theme.FontSmall;
        Padding = new Padding(10);
        _level.Items.AddRange([Tr("全部级别"), "INFO", "OK", "WARN", "ERROR"]);
        _level.SelectedIndex = 0;
        var refresh = Theme.MakeButton(Tr("查询"), Theme.PrimarySoft, Theme.PrimaryDark, 60);
        var reset = Theme.MakeButton(Tr("重置"), Theme.PanelBg, Theme.Text, 60);
        var folder = Theme.MakeButton(Tr("打开日志目录"), Theme.PanelBg, Theme.Text, 108);
        var actions = new[] { refresh, reset, _download, folder };
        foreach (var action in actions) action.Font = Theme.FontSmall;
        void AlignButtons()
        {
            foreach (var action in actions) action.Height = _level.Height;
        }
        AlignButtons();
        _level.SizeChanged += (_, _) => AlignButtons();
        _download.Enabled = false;
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, BackColor = Theme.PageBg, Padding = new Padding(0, 0, 0, 4),
        };
        // 每组的宽度由组内控件决定:标签在不同语言下宽度不同,写死的宽度会把后面的输入框裁掉
        Control Group(params Control[] controls)
        {
            var row = Theme.MakeControlRow(DockStyle.Top, 34, Theme.PageBg, false, controls);
            row.AutoSize = true;
            row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.MinimumSize = new Size(0, 34);
            row.Margin = Padding.Empty;
            return row;
        }
        _level.Width = 78;
        _from.AccessibleName = Tr("开始日期");
        _to.AccessibleName = Tr("结束日期");
        _fromTime.AccessibleName = Tr("开始时间");
        _toTime.AccessibleName = Tr("结束时间");
        bar.Controls.Add(Group(new Label { Text = Tr("关键词"), AutoSize = true }, _query));
        bar.Controls.Add(Group(new Label { Text = Tr("开始"), AutoSize = true }, _from, _fromTime));
        bar.Controls.Add(Group(new Label { Text = Tr("结束"), AutoSize = true }, _to, _toTime));
        bar.Controls.Add(Group(_level, refresh, reset, _status));
        _status.TextChanged += (_, _) => _statusTip.SetToolTip(_status, _status.Text);
        Disposed += (_, _) => _statusTip.Dispose();
        var tools = Theme.MakeControlRow(DockStyle.Bottom, 38, Theme.PageBg, true, _download, folder);
        Controls.Add(_viewer);
        Controls.Add(bar);
        Controls.Add(tools);
        AcceptButton = refresh;
        folder.Click += (_, _) =>
        {
            try
            {
                var path = Directory.CreateDirectory(LogDirectory).FullName;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
                Logger.Info("日志管理：打开日志目录");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Logger.Error("打开日志目录失败", ex);
                _status.Text = TrF("打开日志目录失败：{0}", ex.Message);
            }
        };
        Shown += async (_, _) => await RefreshLogAsync();
        refresh.Click += async (_, _) => await RefreshLogAsync();
        reset.Click += async (_, _) =>
        {
            Logger.Info("日志管理：重置筛选条件");
            var today = DateTime.Today;
            _query.Clear();
            _from.Value = _to.Value = today;
            _fromTime.Text = "00:00:00";
            _toTime.Text = "23:59:59";
            _level.SelectedIndex = 0;
            await RefreshLogAsync();
        };
        _download.Click += async (_, _) => await ExportAsync();
        Disposed += (_, _) => _pending?.Cancel();
    }

    private static IEnumerable<string> ReadMatches(Filter filter, CancellationToken token)
    {
        if (!Directory.Exists(LogDirectory)) yield break;
        foreach (var path in Directory.EnumerateFiles(LogDirectory, "*.log").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
                || day < filter.From.Date || day > filter.To.Date) continue;
            FileStream stream;
            try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var entries = new List<(DateTime At, string Level, string Text)>();
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                var close = line.Length > 14 ? line.IndexOf(']', 14) : -1;
                if (line.Length > 14 && line[13] == '[' && close > 14
                    && TimeOnly.TryParseExact(line[..12], "HH:mm:ss.fff",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time))
                {
                    entries.Add((day + time.ToTimeSpan(), line[14..close], line));
                }
                else if (line.Length > 10 && line[9] == '[' && TimeOnly.TryParseExact(line[..8], "HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var legacy))
                {
                    var end = line.IndexOf(']', 10);
                    if (end > 10) entries.Add((day + legacy.ToTimeSpan(), line[10..end], line));
                }
                else if (entries.Count != 0)
                {
                    var previous = entries[^1];
                    entries[^1] = (previous.At, previous.Level, previous.Text + Environment.NewLine + line);
                }
            }
            foreach (var entry in entries.OrderBy(item => item.At))
            {
                token.ThrowIfCancellationRequested();
                if (entry.At < filter.From || entry.At - filter.To >= TimeSpan.FromSeconds(1)) continue;
                if (filter.Level.Length > 0 && !string.Equals(entry.Level, filter.Level, StringComparison.OrdinalIgnoreCase)) continue;
                if (!entry.Text.Contains(filter.Keyword, StringComparison.OrdinalIgnoreCase)) continue;
                yield return $"{day:yyyy-MM-dd} {entry.Text}";
            }
        }
    }

    private void UpdateViewer(Action update)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) Invoke(update);
            else update();
        }
        catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
    }

    private async Task RefreshLogAsync()
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (!QueryTimeRange.TryRead(_from.Value, _fromTime.Text, _to.Value, _toTime.Text,
            out var from, out var to, out var error))
        {
            _status.Text = error;
            _status.ForeColor = Theme.Danger;
            return;
        }
        var filter = new Filter(from, to, _level.SelectedIndex > 0 ? _level.Text : "", _query.Text.Trim());
        _pending?.Cancel();
        using var request = new CancellationTokenSource();
        _pending = request;
        _loaded = null;
        _viewer.Clear();
        _download.Enabled = false;
        _status.ForeColor = Theme.TextMuted;
        _status.Text = Tr("正在读取日志…");
        try
        {
            var result = await Task.Run(() =>
            {
                var lines = new Queue<string>();
                long total = 0;
                foreach (var entry in ReadMatches(filter, request.Token))
                {
                    total++;
                    if (lines.Count == 2000) lines.Dequeue();
                    lines.Enqueue(entry);
                }
                return (total, text: string.Join(Environment.NewLine, lines));
            }, request.Token);
            UpdateViewer(() =>
            {
                if (request.IsCancellationRequested) return;
                if (result.total == 0)
                {
                    _status.Text = TrF("匹配 0 条{0}{1:yyyy-MM-dd HH:mm:ss} 至 {2:yyyy-MM-dd HH:mm:ss}", Environment.NewLine, filter.From, filter.To);
                    return;
                }
                _viewer.Text = result.text;
                _viewer.SelectionStart = _viewer.TextLength;
                _viewer.ScrollToCaret();
                _loaded = filter;
                _download.Enabled = true;
                var period = TrF("{0:yyyy-MM-dd HH:mm:ss} 至 {1:yyyy-MM-dd HH:mm:ss}", filter.From, filter.To);
                _status.Text = result.total > 2000
                    ? TrF("匹配 {0:N0} 条（显示最近 2,000 条）{1}{2}", result.total, Environment.NewLine, period)
                    : TrF("匹配 {0:N0} 条{1}{2}", result.total, Environment.NewLine, period);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Error("读取日志失败", ex);
            UpdateViewer(() =>
            {
                if (request.IsCancellationRequested) return;
                _status.Text = ex is FileNotFoundException or DirectoryNotFoundException ? Tr("所选日期暂无日志") : TrF("读取失败：{0}", ex.Message);
            });
        }
        finally
        {
            UpdateViewer(() => { if (_pending == request) _pending = null; });
        }
    }

    private async Task ExportAsync()
    {
        var filter = _loaded;
        if (filter == null) return;
        using var dialog = new SaveFileDialog { FileName = TrF("扫码日志_{0:yyyyMMddHHmmss}_{1:yyyyMMddHHmmss}.log", filter.From, filter.To), Filter = Tr("日志文件|*.log") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var target = Path.GetFullPath(dialog.FileName);
        if (string.Equals(Path.GetDirectoryName(target), LogDirectory, StringComparison.OrdinalIgnoreCase))
        {
            ScanDialog.Show(this, Tr("请将导出文件保存到运行日志目录之外。"));
            return;
        }
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var hasMatches = await Task.Run(() =>
            {
                using var matches = ReadMatches(filter, CancellationToken.None).GetEnumerator();
                if (!matches.MoveNext()) return false;
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(output, Encoding.UTF8);
                do { writer.WriteLine(matches.Current); } while (matches.MoveNext());
                return true;
            });
            if (!hasMatches)
            {
                UpdateViewer(() => _status.Text = Tr("所选时间范围暂无可导出的日志"));
                return;
            }
            File.Move(temporary, target, true);
            Logger.Info("日志管理：导出查询结果");
            UpdateViewer(() => _status.Text = TrF("已导出至 {0}", target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Error("导出查询日志失败", ex);
            UpdateViewer(() => _status.Text = TrF("导出失败：{0}", ex.Message));
            try { File.Delete(temporary); }
            catch (Exception cleanupError) { Logger.Warn($"清理日志导出临时文件失败：{cleanupError.Message}"); }
        }
    }
}
