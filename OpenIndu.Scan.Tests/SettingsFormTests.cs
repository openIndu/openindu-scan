using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.UI;
using Xunit;

namespace OpenIndu.Scan.Tests;

[CollectionDefinition("Settings form", DisableParallelization = true)]
public sealed class SettingsFormCollection { }

/// <summary>
/// 参数设置页的行为测试:在离屏窗口里真实构造设置页并操作控件。
/// 登录会话是进程内全局的,所以这类测试不与其他测试类并行。
/// </summary>
[Collection("Settings form")]
public sealed class SettingsFormTests
{
    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static T Find<T>(Control root, Func<T, bool> predicate) where T : Control =>
        Descendants(root).OfType<T>().First(predicate);

    private static T OnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() => { try { result = action(); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
        return result;
    }

    private static int WithSession(string role, Func<int> action)
    {
        var previous = Session.Current;
        Session.Current = new UserAccount { Username = "tester", Role = role };
        try { return action(); }
        finally { Session.Current = previous; }
    }

    /// <summary>以指定角色登录,在界面线程(STA)上执行测试步骤。</summary>
    private static void OnUi(string role, Func<int> action) => OnSta(() => WithSession(role, action));

    /// <summary>离屏显示设置页,并自动关掉测试中弹出的提示框(记下标题)。</summary>
    private sealed class Harness : IDisposable
    {
        public SettingsForm Form { get; }
        public List<string> Dialogs { get; } = [];
        private readonly System.Windows.Forms.Timer _closer = new() { Interval = 150 };

        public Harness(AppConfig config, Database? db = null)
        {
            Form = new SettingsForm(config, db)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ShowInTaskbar = false,
            };
            _closer.Tick += (_, _) =>
            {
                foreach (var open in Application.OpenForms.Cast<Form>().ToArray())
                    if (open.Modal && open != Form)
                    {
                        Dialogs.Add(open.Text);
                        open.Close();
                    }
            };
            _closer.Start();
            Form.Show();
            Application.DoEvents();
        }

        public void Dispose()
        {
            _closer.Dispose();
            if (!Form.IsDisposed) Form.Dispose();
        }
    }

    [Fact]
    public void NewSettingsPageStartsClean() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        config.Scanners[0].EncodingName = "GB2312";
        using var harness = new Harness(config);
        Assert.False(harness.Form.HasUnsavedChanges);
        return 0;
    });

    [Fact]
    public void Engineer_SeesAReadOnlyPage_AndCanStillRunConnectionTests() => OnUi("engineer", () =>
    {
        using var harness = new Harness(new AppConfig());
        Assert.False(Find<Button>(harness.Form, button => button.Text == "保存本页").Enabled);
        Assert.True(Find<Button>(harness.Form, button => button.Text == "关闭").Enabled);
        var inputs = Descendants(harness.Form).Where(control => control is TextBox or ComboBox or NumericUpDown).ToArray();
        Assert.NotEmpty(inputs);
        Assert.All(inputs, control => Assert.False(control.Enabled, $"{control.GetType().Name} '{control.Text}'"));
        Assert.True(Find<Button>(harness.Form, button => button.Text == "测试连接").Enabled);
        Assert.True(Find<Button>(harness.Form, button => button.Text == "测试 PLC 连接").Enabled);
        return 0;
    });

    [Fact]
    public void ChoosingABrand_RefreshesItsModels() => OnUi("admin", () =>
    {
        using var harness = new Harness(new AppConfig());
        var brand = Find<ComboBox>(harness.Form, combo => combo.Text == "Keyence");
        var model = Find<ComboBox>(harness.Form, combo => combo.Text == "SR-1000");
        brand.SelectedIndex = brand.Items.IndexOf("HIKROBOT");
        // 下拉项带着原值:显示文字可以翻译,写进配置的型号值不能变
        Assert.Equal(new[] { "ID2000", "其他" }, model.Items.Cast<SettingsForm.ModelItem>().Select(item => item.Value));
        Assert.Equal(new[] { "ID2000", "其他" }, model.Items.Cast<object>().Select(item => item.ToString()!));
        Assert.Equal("ID2000", model.Text);
        Assert.True(harness.Form.HasUnsavedChanges);
        return 0;
    });

    [Fact]
    public void SavingTheOnlyChangedPage_WritesItAuditsItAndShowsTheResult() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        var file = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        try
        {
            using var harness = new Harness(config, db);
            Find<TextBox>(harness.Form, box => box.Text == config.Scanners[0].Name).Text = "上料扫码枪";
            Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
            // 保存后停留在设置页并显示保存结果;要离开时点"关闭"
            Assert.False(harness.Form.IsDisposed);
            Assert.Contains("已保存", Find<Label>(harness.Form, label => label.Text.Contains("已保存")).Text);
            Assert.False(harness.Form.HasUnsavedChanges);
            Assert.Contains("保存成功", harness.Dialogs);
            Assert.Equal("上料扫码枪", config.Scanners[0].Name);
            var audit = db.QueryConfigAudit();
            Assert.Equal(["已保存"], audit.Select(row => row.Result).Distinct());
            Assert.Contains(audit, row => row.Path == "Scanners[上料扫码枪].Name"
                && row.OldValue == "\"进料口扫码枪\"" && row.NewValue == "\"上料扫码枪\"" && row.Operator == "tester");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    });

    [Fact]
    public void SavingOnePage_KeepsAnotherPagesUnsavedEdits() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        using var harness = new Harness(config);
        var tabs = Find<TabControl>(harness.Form, _ => true);
        Find<TextBox>(harness.Form, box => box.Text == config.Scanners[0].Name).Text = "上料扫码枪";
        tabs.SelectedIndex = 1; // PLC 与数据协议
        Application.DoEvents();
        Find<TextBox>(harness.Form, box => box.Text == config.Plc.Ip).Text = "10.0.0.5";
        Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
        Assert.False(harness.Form.IsDisposed);                    // 扫码设备页还没保存,页面留着
        Assert.Contains("保存成功", harness.Dialogs);
        Assert.Equal("10.0.0.5", config.Plc.Ip);                  // 当前页已生效
        Assert.Equal("进料口扫码枪", config.Scanners[0].Name);    // 另一页的修改没有被一起写进去
        Assert.StartsWith("●", tabs.TabPages[0].Text);           // 没保存的页面有标记
        // 保存结果里点出还有哪一页没保存
        Assert.Contains("未保存", Find<Label>(harness.Form, label => label.Text.Contains("已保存")).Text);

        tabs.SelectedIndex = 0;
        Application.DoEvents();
        Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
        Assert.Equal("上料扫码枪", config.Scanners[0].Name);
        // 两页都保存完仍然停留在设置页,未保存标记清掉
        Assert.False(harness.Form.IsDisposed);
        Assert.False(harness.Form.HasUnsavedChanges);
        Assert.StartsWith("扫码设备", tabs.TabPages[0].Text);
        return 0;
    });

    [Fact]
    public void CloseButton_LeavesTheSettingsPageWhenNothingIsUnsaved() => OnUi("admin", () =>
    {
        using var harness = new Harness(new AppConfig());
        Find<Button>(harness.Form, button => button.Text == "关闭").PerformClick();
        Assert.True(harness.Form.IsDisposed);
        Assert.Empty(harness.Dialogs);
        return 0;
    });

    [Fact]
    public void InvalidInputOnAPage_IsRejectedWithThePageNameAndAudited() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        var file = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        try
        {
            using var harness = new Harness(config, db);
            var tabs = Find<TabControl>(harness.Form, _ => true);
            tabs.SelectedIndex = 1;
            Application.DoEvents();
            Find<TextBox>(harness.Form, box => box.Text == "D900").Text = "X20"; // 心跳地址填成了位地址
            Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
            Assert.Contains("无法保存", harness.Dialogs);
            Assert.False(harness.Form.IsDisposed);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal("D900", config.Plc.HeartbeatDevice); // 被拒绝的修改没有生效
            var audit = Assert.Single(db.QueryConfigAudit());
            Assert.Equal("已拒绝", audit.Result);
            Assert.Equal("tester", audit.Operator);
            Assert.Contains("X20", audit.Reason);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    });

    [Fact]
    public void EnglishMode_ShowsEnglishText_WhileAuditAndLogStayChinese() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        var file = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        var lines = new List<string>();
        void Capture(LogLevel level, string message, DateTime time) => lines.Add(message);
        var previous = Strings.Language;
        Strings.Use("en");
        Logger.Logged += Capture;
        try
        {
            using var harness = new Harness(config, db);
            var tabs = Find<TabControl>(harness.Form, _ => true);
            Assert.Equal(["Scanners", "PLC and protocol", "Stations", "Runtime and storage"], tabs.TabPages.Cast<TabPage>().Select(page => page.Text));
            var save = Find<Button>(harness.Form, button => button.Text == "Save page");

            // 被拒绝的保存:提示框和校验原因跟界面走英文,审计结果码和文件日志的摘要固定用中文
            tabs.SelectedIndex = 1;
            Application.DoEvents();
            Find<TextBox>(harness.Form, box => box.Text == "D900").Text = "X20";
            save.PerformClick();
            Assert.Contains("Cannot save", harness.Dialogs);
            var rejected = Assert.Single(db.QueryConfigAudit());
            Assert.Equal(ConfigAuditEntry.ResultRejected, rejected.Result);
            Assert.Contains("X20", rejected.Reason);
            Assert.DoesNotContain("PLC 地址", rejected.Reason); // 原因是操作者当时看到的英文
            Assert.Contains(lines, line => line.StartsWith("参数保存被拒绝[PLC 与数据协议] 操作人=tester(admin)：", StringComparison.Ordinal));

            // 正常保存:结果码、页名和改动摘要都是中文
            tabs.SelectedIndex = 0;
            Application.DoEvents();
            Find<TextBox>(harness.Form, box => box.Text == config.Scanners[0].Name).Text = "Loading scanner";
            save.PerformClick();
            var saved = db.QueryConfigAudit().First(); // 审计查询按时间倒序,最新一条在最前
            Assert.Equal(ConfigAuditEntry.ResultSaved, saved.Result);
            Assert.Contains(lines, line => line.StartsWith("参数已保存[扫码设备]，改动 1 项 操作人=tester(admin)", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.StartsWith("参数改动[扫码设备] ", StringComparison.Ordinal) && line.EndsWith(" 操作人=tester(admin)", StringComparison.Ordinal));
        }
        finally
        {
            Logger.Logged -= Capture;
            Strings.Use(previous);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    });

    [Fact]
    public void EnglishMode_LeavesNoChineseInTheStaticTextOfTheSettingsPage() => OnUi("admin", () =>
    {
        var previous = Strings.Language;
        Strings.Use("en");
        try
        {
            using var harness = new Harness(new AppConfig());
            // 静态文字:标签、按钮、勾选框、分组标题、页签、下拉项、表格列头。输入框和列表里是配置数据,不在这里查
            var texts = Descendants(harness.Form)
                .Where(control => control is Label or Button or CheckBox or RadioButton or GroupBox or TabPage or LinkLabel)
                .Select(control => $"{control.GetType().Name} '{control.Name}': {control.Text}")
                .Concat(Descendants(harness.Form).OfType<ComboBox>().SelectMany(combo =>
                    combo.Items.Cast<object>().Select(item => $"{combo.Name} item: {item}")))
                .Concat(Descendants(harness.Form).OfType<DataGridView>().SelectMany(grid =>
                    grid.Columns.OfType<DataGridViewTextBoxColumn>().Select(column => $"{grid.Name} column: {column.HeaderText}")))
                .ToArray();
            var chinese = texts.Where(text => Regex.IsMatch(text, @"[\u3000-\u303f\u4e00-\u9fff\uff00-\uffef]")).ToArray();
            Assert.True(chinese.Length == 0, "英文界面下这些文字还是中文:\n" + string.Join("\n", chinese));
            Assert.Contains(texts, text => text.EndsWith("Save page", StringComparison.Ordinal)); // 页面确实已经是英文
            Assert.Contains(texts, text => text.EndsWith("Other", StringComparison.Ordinal));     // 通配型号已翻译
        }
        finally { Strings.Use(previous); }
        return 0;
    });

    [Fact]
    public void WebhookSettings_AreValidated_AndTheSecretNeverReachesTheAuditTrail() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        var file = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        try
        {
            using var harness = new Harness(config, db);
            var tabs = Find<TabControl>(harness.Form, _ => true);
            tabs.SelectedIndex = 3; // 运行与存储
            Application.DoEvents();
            Find<CheckBox>(harness.Form, box => box.Text == "开启事件推送").Checked = true;
            var url = InputNextTo(harness.Form, "接收地址");
            var secret = Find<TextBox>(harness.Form, box => box.UseSystemPasswordChar);
            url.Text = "ftp://10.0.0.9/hook";
            Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
            Assert.Contains("无法保存", harness.Dialogs);
            Assert.False(config.Webhook.Enabled);

            url.Text = "http://10.0.0.9/hook";
            secret.Text = "top-secret";
            Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
            Assert.False(harness.Form.IsDisposed); // 这一页有效:保存成功,停留在设置页
            Assert.Equal(("http://10.0.0.9/hook", "top-secret", "Signature"), (config.Webhook.Url, config.Webhook.Secret, config.Webhook.AuthType));
            var audit = db.QueryConfigAudit().Select(row => row.Path + "=" + row.NewValue).ToList();
            Assert.Contains("Webhook.Secret=\"******\"", audit);
            Assert.DoesNotContain(audit, item => item.Contains("top-secret"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    });

    [Fact]
    public void ChoosingThePlc4xSlmpDriver_ShowsOnlyItsOwnFields_AndSavesItsDefaults() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        using var harness = new Harness(config);
        var tabs = Find<TabControl>(harness.Form, _ => true);
        tabs.SelectedIndex = 1; // PLC 与数据协议
        Application.DoEvents();
        var protocol = Find<ComboBox>(harness.Form, combo => combo.Text == "三菱 MC 3E");
        protocol.SelectedIndex = protocol.Items.IndexOf("PLC4X 三菱 SLMP");
        Assert.Equal("5007", Find<NumericUpDown>(harness.Form, box => box.Text == "5007").Text);
        Assert.Contains("SLMP", Find<Label>(harness.Form, label => label.Text.Contains("工位联动」里配置")).Text); // 协议说明跟着换
        Assert.False(Find<ComboBox>(harness.Form, combo => combo.Text == "S71200").Visible); // 别的协议才用得到的参数收起
        Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
        // 默认配置自带的「上料」工位(D100/D101)在 SLMP 下同样有效:保存后没有任何待处理项,停留在设置页
        Assert.Equal(("Plc4xSlmp", 5007, "D900"), (config.Plc.Protocol, config.Plc.Port, config.Plc.HeartbeatDevice));
        Assert.Contains("保存成功", harness.Dialogs);
        Assert.False(harness.Form.IsDisposed);
        return 0;
    });

    private static TextBox InputNextTo(Control root, string caption) =>
        Find<Label>(root, label => label.Text.StartsWith(caption)).Parent!.Controls.OfType<TextBox>().First();

    [Fact]
    public void SwitchingProtocol_TakesDefaultPortAndHeartbeatAlong_SavesEvenIfAnotherPageIsIncomplete() => OnUi("admin", () =>
    {
        var config = new AppConfig();
        using var harness = new Harness(config);
        var tabs = Find<TabControl>(harness.Form, _ => true);
        tabs.SelectedIndex = 1;
        Application.DoEvents();
        var protocol = Find<ComboBox>(harness.Form, combo => combo.Text == "三菱 MC 3E");
        protocol.SelectedIndex = protocol.Items.IndexOf("西门子 S7");
        Assert.Equal("102", Find<NumericUpDown>(harness.Form, box => box.Text == "102").Text);
        // 默认工位的 D100/D101 在 S7 下不是合法地址:这一页照常保存,只提醒去「工位联动」处理
        Find<Button>(harness.Form, button => button.Text == "保存本页").PerformClick();
        Assert.Equal(("S7", 102, "DB1.DBW200"), (config.Plc.Protocol, config.Plc.Port, config.Plc.HeartbeatDevice));
        Assert.Contains(harness.Dialogs, title => title.Contains("还有一项待处理"));
        Assert.False(harness.Form.IsDisposed);
        return 0;
    });
}
