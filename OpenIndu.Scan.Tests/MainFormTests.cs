using System.Drawing;
using System.Windows.Forms;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.UI;
using Xunit;

namespace OpenIndu.Scan.Tests;

[Collection("Settings form")]
public sealed class MainFormTests
{
    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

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

    private sealed class Harness : IDisposable
    {
        public MainForm Form { get; }
        public List<string> Dialogs { get; } = [];
        private readonly System.Windows.Forms.Timer _closer = new() { Interval = 150 };

        public Harness(AppConfig config, Database db)
        {
            Form = new MainForm(config, db, false)
            {
                WindowState = FormWindowState.Normal,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-32000, -32000),
                ShowInTaskbar = false,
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
    public void LeavingSettingsWithoutChangesDoesNotPrompt() => OnSta(() => WithSession("admin", () =>
    {
        var file = Path.Combine(Path.GetTempPath(), $"mainform-settings-{Guid.NewGuid():N}.db");
        try
        {
            var config = new AppConfig();
            config.Scanners[0].EncodingName = "GB2312";
            using var harness = new Harness(config, new Database(file));
            var settings = Descendants(harness.Form).OfType<Button>().Single(button => button.Text == "参数设置");
            settings.PerformClick();
            Application.DoEvents();
            var users = Descendants(harness.Form).OfType<Button>().Single(button => button.Text == "用户管理");
            users.PerformClick();
            Assert.Empty(harness.Dialogs);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    }));

    [Fact]
    public void ManualScannerSelectorAppearsOnlyOnManualScanPage() => OnSta(() => WithSession("admin", () =>
    {
        var file = Path.Combine(Path.GetTempPath(), $"mainform-manual-{Guid.NewGuid():N}.db");
        var previousLanguage = Strings.Language;
        try
        {
            Strings.Use("zh-CN");
            using var harness = new Harness(new AppConfig(), new Database(file));
            var duration = Descendants(harness.Form).OfType<Label>().Single(label => label.AccessibleName == "最近扫码耗时");
            var details = Assert.IsType<TableLayoutPanel>(duration.Parent);
            var sequence = Descendants(harness.Form).OfType<Label>().Single(label => label.AccessibleName == "今日成功序号");
            var product = Descendants(harness.Form).OfType<Label>().Single(label => label.AccessibleName == "最新产品 ID");
            var verdict = Descendants(harness.Form).OfType<Label>().Single(label => label.AccessibleName == "扫码结果");
            var scanner = Descendants(harness.Form).OfType<Label>().Single(label => label.AccessibleName == "扫码设备");
            Assert.Equal(Strings.Tr("暂无记录"), duration.Text);
            Assert.Equal(Strings.Tr("暂无记录"), product.Text);
            Assert.Equal(Strings.Tr("暂无记录"), verdict.Text);
            Assert.Equal("0", sequence.Text);
            Assert.Equal(Strings.Tr("暂无记录"), scanner.Text);
            Assert.Equal(4, details.GetPositionFromControl(duration).Row);
            Assert.Equal(3, details.GetPositionFromControl(sequence).Row);
            Assert.DoesNotContain(Descendants(harness.Form).OfType<ComboBox>(), combo => combo.AccessibleName == "当前扫码器");

            Descendants(harness.Form).OfType<Button>().Single(button => button.Text == "手动扫码").PerformClick();
            Application.DoEvents();
            var selector = Descendants(harness.Form).OfType<ComboBox>().Single(combo => combo.AccessibleName == "当前扫码器");
            Assert.True(selector.Visible);
            Assert.Equal("进料口扫码枪", selector.SelectedItem?.ToString());
            Assert.Empty(LayoutCheck.ClippedControls(selector.Parent!.Parent!));
            Assert.Contains(Descendants(harness.Form).OfType<Button>(), button => button.Text == "开始扫码" && button.Visible);

            Descendants(harness.Form).OfType<Button>().Single(button => button.Text == "生产记录").PerformClick();
            Assert.DoesNotContain(Descendants(harness.Form).OfType<ComboBox>(), combo => combo.AccessibleName == "当前扫码器");
            var manualNav = Descendants(harness.Form).OfType<Button>().Single(button => button.Text == "手动扫码");
            var dashboardNav = Descendants(harness.Form).OfType<Button>().Single(button => button.Text == "数据看板");
            Assert.Equal(dashboardNav.BackColor, manualNav.BackColor);
        }
        finally
        {
            Strings.Use(previousLanguage);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    }));

    [Theory]
    [InlineData("zh-CN", 1024)]
    [InlineData("en", 1024)]
    [InlineData("zh-CN", 900)]
    [InlineData("en", 900)]
    public void ToolbarButtonsStayInsideTheToolbar(string language, int formWidth) => OnSta(() => WithSession("admin", () =>
    {
        var config = new AppConfig();
        var file = Path.Combine(Path.GetTempPath(), $"mainform-{Guid.NewGuid():N}.db");
        var previousLanguage = Strings.Language;
        try
        {
            Strings.Use(language);
            using var harness = new Harness(config, new Database(file));
            harness.Form.MinimumSize = Size.Empty;
            harness.Form.Size = new Size(formWidth, 720);
            harness.Form.PerformLayout();
            Application.DoEvents();

            var row = Descendants(harness.Form).OfType<FlowLayoutPanel>()
                .First(panel => panel.Controls.OfType<Button>().Count() >= 8);
            var buttons = row.Controls.Cast<Button>().Where(button => button.Visible).OrderBy(button => button.Left).ToArray();
            Assert.Equal(10, buttons.Length);
            Assert.Single(buttons.Select(button => button.Width).Distinct());
            Assert.All(buttons, button => Assert.True(button.Left + button.Width + button.Margin.Right <= row.ClientSize.Width));
            for (var i = 1; i < buttons.Length; i++)
                Assert.True(buttons[i].Left >= buttons[i - 1].Right + buttons[i - 1].Margin.Right);

            var modeValues = Descendants(harness.Form).OfType<Label>()
                .Where(label => label.Text is "手动" or "自动" or "Manual" or "Auto")
                .OrderBy(label => label.Left).ToArray();
            Assert.Equal(2, modeValues.Length);
            Assert.Equal(modeValues[0].Height, modeValues[1].Height);
            Assert.Equal(modeValues[0].Top, modeValues[1].Top);
            Assert.All(modeValues, label => Assert.Equal(ContentAlignment.MiddleCenter, label.TextAlign));
            Assert.DoesNotContain(Descendants(harness.Form).OfType<ComboBox>(), combo =>
                combo.AccessibleName is "当前扫码器" or "Current scanner");
        }
        finally
        {
            Strings.Use(previousLanguage);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        return 0;
    }));
}
