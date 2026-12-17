using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

public sealed class LoginForm : Form
{
    private static readonly Font DialogFont = new("Microsoft YaHei UI", 13F, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font BrandFont = new("Microsoft YaHei UI", 21F, FontStyle.Bold, GraphicsUnit.Pixel);
    private static readonly Color DialogSurface = ColorTranslator.FromHtml("#F8FAFC");
    private static bool TestRecoveryEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("OPENINDU_SCAN_ENABLE_TEST_ADMIN_RECOVERY"), "1", StringComparison.Ordinal);

    private readonly Database _db;
    private readonly TextBox _txtUser = new();
    private readonly TextBox _txtPwd = new() { UseSystemPasswordChar = true };
    private readonly Label _lblMsg = new() { Dock = DockStyle.Fill, ForeColor = Theme.Danger, TextAlign = ContentAlignment.MiddleLeft };

    public LoginForm(Database db, bool switchingUser = false)
    {
        _db = db;
        Text = switchingUser ? Tr("切换用户") : Tr("操作员登录");
        Theme.ApplyForm(this);
        Font = DialogFont;
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(430, switchingUser ? 340 : 320);
        Padding = new Padding(1);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ColorTranslator.FromHtml("#8798AB");

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = DialogSurface };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildTitleBar(), 0, 0);
        root.Controls.Add(BuildBody(switchingUser), 0, 1);
        Controls.Add(root);
    }

    private Control BuildTitleBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
            BackColor = Theme.Border, Padding = new Padding(0, 0, 0, 1),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = new Label
        {
            Text = Text, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(13, 0, 0, 0),
            BackColor = DialogSurface, ForeColor = Theme.TextMuted, TextAlign = ContentAlignment.MiddleLeft,
        };
        var close = new Button
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = Tr("关闭"),
            FlatStyle = FlatStyle.Flat, BackColor = DialogSurface, ForeColor = Theme.TextMuted,
            Cursor = Cursors.Hand, TabStop = false,
        };
        close.FlatAppearance.BorderSize = 0;
        close.FlatAppearance.MouseOverBackColor = Theme.DangerSoft;
        close.Paint += (_, e) =>
        {
            var x = close.ClientSize.Width / 2f;
            var y = close.ClientSize.Height / 2f;
            var radius = Math.Max(4f, close.DeviceDpi / 24f);
            using var pen = new Pen(close.ForeColor, 1.35f);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLine(pen, x - radius, y - radius, x + radius, y + radius);
            e.Graphics.DrawLine(pen, x + radius, y - radius, x - radius, y + radius);
        };
        close.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        bar.Controls.Add(title, 0, 0);
        bar.Controls.Add(close, 1, 0);
        SimpleFormChrome.AttachDrag(bar, this);
        SimpleFormChrome.AttachDrag(title, this);
        return bar;
    }

    private Control BuildBody(bool switchingUser)
    {
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(30, 12, 30, 10), BackColor = DialogSurface };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, switchingUser ? 100 : 80));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(BuildIdentity(switchingUser), 0, 0);
        body.Controls.Add(BuildField(Tr("用户名"), _txtUser), 0, 1);
        body.Controls.Add(BuildField(Tr("密码"), _txtPwd), 0, 2);
        body.Controls.Add(_lblMsg, 0, 3);
        body.Controls.Add(BuildActions(), 0, 4);
        body.Controls.Add(BuildDatabaseInfo(), 0, 5);
        return body;
    }

    private Control BuildDatabaseInfo()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, BackColor = DialogSurface };
        if (!_db.HasAdministrator())
        {
            _lblMsg.Text = Tr("当前用户库缺少管理员；不会自动恢复默认密码");
            if (!TestRecoveryEnabled)
            {
                panel.Controls.Add(new Label
                {
                    Text = Tr("测试恢复默认关闭；请按 README 显式启用"),
                    AutoSize = true,
                    ForeColor = Theme.TextMuted,
                    Font = Theme.FontNormal,
                    Margin = new Padding(0, 6, 0, 0),
                });
                return panel;
            }
            var recover = new LinkLabel
            {
                Text = Tr("测试环境恢复管理员…"),
                AutoSize = true,
                LinkColor = Theme.Danger,
                Font = Theme.FontNormal,
                Margin = new Padding(0, 6, 0, 0),
            };
            recover.LinkClicked += (_, _) => RecoverTestAdministrator();
            panel.Controls.Add(recover);
        }
        return panel;
    }

    private void RecoverTestAdministrator()
    {
        var username = Prompt.Show(this, Tr("测试环境管理员恢复"), Tr("新管理员用户名:"));
        if (string.IsNullOrWhiteSpace(username)) return;
        var password = Prompt.Show(this, Tr("测试环境管理员恢复"), Tr("新密码(至少 8 位):"), mask: true);
        if (string.IsNullOrEmpty(password)) return;
        var confirmation = Prompt.Show(this, Tr("确认新密码"), Tr("再次输入新密码:"), mask: true);
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            ScanDialog.Show(this, Tr("两次密码不一致"), Tr("恢复已取消"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var backupDir = Path.Combine(Path.GetDirectoryName(_db.DatabasePath)!, "backups");
        var backupPath = Path.Combine(backupDir, $"records-before-admin-recovery-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        var answer = ScanDialog.Show(this,
            TrF("仅限测试环境。程序将先创建一致性备份：\n{0}\n\n然后新增管理员“{1}”，不会修改任何现有密码。是否继续？", backupPath, username.Trim()),
            Tr("确认管理员恢复"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes) return;
        try
        {
            _db.RecoverTestAdministrator(username, password, backupPath, "RECOVER TEST ADMIN", TestRecoveryEnabled);
            ScanDialog.Show(this, Tr("恢复管理员已创建，请使用新账号登录。"), Tr("恢复完成"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            _txtUser.Text = username.Trim();
            _txtPwd.Clear();
            _lblMsg.Text = "";
        }
        catch (Exception ex)
        {
            Logger.Error("测试环境管理员恢复失败", ex);
            ScanDialog.Show(this, Tr("恢复失败：") + ex.Message, Tr("错误"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private Control BuildIdentity(bool switchingUser)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = switchingUser ? 3 : 2,
            Margin = Padding.Empty, BackColor = DialogSurface,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        var brand = Theme.MakeBrandImage(blendLightBackground: true);
        brand.Size = new Size(36, 36);
        brand.Anchor = AnchorStyles.None;
        brand.Margin = Padding.Empty;
        brand.BackColor = DialogSurface;
        panel.Controls.Add(brand, 0, 0);
        panel.Controls.Add(new Label
        {
            Text = Tr("扫码系统"), Dock = DockStyle.Fill, Margin = Padding.Empty,
            Font = BrandFont, ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleCenter,
        }, 0, 1);

        if (switchingUser)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.Controls.Add(new Label
            {
                Text = TrF("当前用户：{0}", Session.CurrentName), Dock = DockStyle.Fill, Margin = Padding.Empty,
                ForeColor = Theme.TextMuted, TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true,
            }, 0, 2);
        }
        return panel;
    }

    private static Control BuildField(string label, TextBox box)
    {
        var field = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = DialogSurface };
        field.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        field.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        box.BorderStyle = BorderStyle.FixedSingle;
        box.AccessibleName = label;
        box.Dock = DockStyle.Top;
        box.Margin = new Padding(0, 4, 0, 0);
        field.Controls.Add(box, 1, 0);
        return field;
    }

    private Control BuildActions()
    {
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = DialogSurface,
            Margin = new Padding(3, 0, 3, 0),
        };
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var login = Theme.MakeButton(Tr("登录"), Theme.Primary, Color.White);
        var exit = Theme.MakeButton(Tr("取消"), Theme.GridHead, Theme.Text);
        login.Font = exit.Font = DialogFont;
        login.Height = exit.Height = 34;
        login.Anchor = exit.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        login.Margin = new Padding(0, 0, 6, 0);
        exit.Margin = new Padding(6, 0, 0, 0);
        login.Click += (_, _) => DoLogin();
        exit.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        actions.Controls.Add(login, 0, 0);
        actions.Controls.Add(exit, 1, 0);
        AcceptButton = login;
        CancelButton = exit;
        return actions;
    }

    private void DoLogin()
    {
        var user = _txtUser.Text.Trim();
        if (user.Length == 0 || _txtPwd.Text.Length == 0) { _lblMsg.Text = Tr("请输入用户名和密码"); return; }
        var account = _db.ValidateUser(user, _txtPwd.Text);
        if (account == null) { _lblMsg.Text = Tr("用户名或密码错误"); Logger.Warn($"登录失败: {user}"); return; }
        if (account.Username == "admin" && _txtPwd.Text == "123456")
        {
            ScanDialog.Show(this, Tr("检测到管理员仍在使用默认密码,请立即修改。"), Tr("安全提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            var newPwd = Prompt.Show(this, Tr("修改默认密码"), Tr("请输入新密码(至少 6 位):"), mask: true);
            if (!string.IsNullOrEmpty(newPwd) && newPwd.Length >= 6)
            {
                _db.ChangePassword(account.Id, newPwd);
                Logger.Ok("管理员已修改默认密码");
                ScanDialog.Show(this, Tr("密码已修改,请使用新密码重新登录。"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                _txtPwd.Clear();
                return;
            }
            Logger.Warn("跳过了默认密码修改(取消或密码不足 6 位)");
        }
        Session.Current = account;
        Logger.Ok($"用户 {user} 登录成功");
        DialogResult = DialogResult.OK;
    }
}
