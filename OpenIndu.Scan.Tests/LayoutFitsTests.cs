using System.Drawing;
using System.Windows.Forms;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.UI;
using Xunit;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 界面布局检查:中文和英文两种界面语言下,各个页面都不能有控件被容器裁掉、文字被截断。
/// 页面按主窗口嵌入它们的方式显示在离屏窗口里。构造窗体会切换全局界面语言,所以不与其他测试类并行。
/// </summary>
[Collection("Settings form")]
public sealed class LayoutFitsTests
{
    /// <summary>嵌入页面区域的宽度:950 = 主窗口取最小尺寸 1280×800 时;686 = 1024 宽的屏幕上。</summary>
    private const int PageWidth = 950, NarrowPageWidth = 686, PageHeight = 640;

    private static int OnUi(string language, Func<int> action)
    {
        var previousSession = Session.Current;
        var previousLanguage = Strings.Language;
        Session.Current = new UserAccount { Username = "tester", Role = "admin" };
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { Strings.Use(language); action(); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Session.Current = previousSession;
        Strings.Use(previousLanguage);
        if (error != null) throw error;
        return 0;
    }

    /// <summary>按 MainForm.ShowEmbeddedPage 的方式把页面嵌进一个离屏宿主窗口。</summary>
    private static void WithEmbeddedPage(Func<Form> create, int width, int height, Action<Form> check)
    {
        var page = create();
        var host = new Form
        {
            ClientSize = new Size(width, height), StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000), ShowInTaskbar = false,
        };
        try
        {
            SimpleFormChrome.Remove(page);
            page.MinimumSize = Size.Empty;
            page.TopLevel = false;
            page.FormBorderStyle = FormBorderStyle.None;
            page.Dock = DockStyle.Fill;
            host.Controls.Add(page);
            host.Show();
            page.Show();
            Settle();
            // 页面没有真正显示出来的话,后面所有检查都会被跳过,这个用例就成了空跑
            Assert.True(page.Visible, $"{page.GetType().Name} did not become visible inside the host");
            Assert.Equal(new Size(width, height), page.ClientSize);
            check(page);
        }
        finally
        {
            Settle();
            host.Dispose();
        }
    }

    private static void Settle()
    {
        for (var i = 0; i < 8; i++) { Application.DoEvents(); Thread.Sleep(20); }
        Application.DoEvents();
    }

    [Theory]
    [InlineData("zh-CN", PageWidth)]
    [InlineData("en", PageWidth)]
    [InlineData("zh-CN", NarrowPageWidth)]
    [InlineData("en", NarrowPageWidth)]
    public void Pages_KeepEveryControlInsideItsContainer(string language, int pageWidth) => OnUi(language, () =>
    {
        var issues = new List<string>();
        var file = Path.Combine(Path.GetTempPath(), $"layout-{Guid.NewGuid():N}.db");
        try
        {
            var db = new Database(file);
            WithEmbeddedPage(() => new RecordsForm(db, Path.GetTempPath()), pageWidth, PageHeight,
                page =>
                {
                    issues.AddRange(LayoutCheck.ClippedControls(page).Select(issue => "records: " + issue));
                    var inputs = LayoutCheck.Descendants(page)
                        .Where(c => c is TextBox or DateTimePicker || c is ComboBox && c.AccessibleName == Strings.Tr("扫码设备"))
                        .Select(c => c.RectangleToScreen(c.ClientRectangle) with { Height = c.Height, Y = c.Parent!.PointToScreen(c.Location).Y })
                        .ToArray();
                    var first = LayoutCheck.Descendants(page).OfType<Button>().Single(b => b.Text == Strings.Tr("首页"));
                    var items = first.Parent!.Controls.Cast<Control>().ToArray();
                    Assert.Equal(8, items.Length);
                    Assert.Single(items.Select(c => c.Height).Distinct());
                    Assert.All(items.OfType<Label>(), l => Assert.Equal(ContentAlignment.MiddleCenter, l.TextAlign));
                    foreach (var row in items.GroupBy(c => c.Top / c.Height))
                        Assert.Single(row.Select(c => c.Top).Distinct());
                    Assert.Equal(6, inputs.Length);
                    Assert.Single(inputs.Select(r => (r.Y, r.Height)).Distinct());
                });
            WithEmbeddedPage(() => new LogForm(), pageWidth, PageHeight,
                page => issues.AddRange(LayoutCheck.ClippedControls(page).Select(issue => "logs: " + issue)));
            WithEmbeddedPage(() => new UserManageForm(db), pageWidth, PageHeight,
                page => issues.AddRange(LayoutCheck.ClippedControls(page).Select(issue => "users: " + issue)));
            WithEmbeddedPage(() => new DashboardForm(db), pageWidth, PageHeight, page =>
            {
                issues.AddRange(LayoutCheck.ClippedControls(page).Select(issue => "dashboard: " + issue));
                issues.AddRange(LayoutCheck.TruncatedComboBoxes(page).Select(issue => "dashboard: " + issue));
                issues.AddRange(LayoutCheck.ClippedLabels(page).Select(issue => "dashboard: " + issue));
            });
            WithEmbeddedPage(() => new SettingsForm(new AppConfig(), db), pageWidth, PageHeight, page =>
            {
                var tabs = LayoutCheck.Descendants(page).OfType<TabControl>().Single();
                for (var index = 0; index < tabs.TabCount; index++)
                {
                    tabs.SelectedIndex = index;
                    Settle();
                    issues.AddRange(LayoutCheck.ClippedControls(page)
                        .Select(issue => $"settings '{tabs.TabPages[index].Text}': " + issue));
                }
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
        Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues));
        return 0;
    });
}
