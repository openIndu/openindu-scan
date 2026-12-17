using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

/// <summary>用户管理:管理员可增删用户/重置密码;普通用户仅可改自己密码。</summary>
public sealed class UserManageForm : Form
{
    private readonly Database _db;
    private readonly DataGridView _grid = new();
    private string _appliedSearch = "";
    private string? _appliedRole;
    private readonly TextBox _search = new() { Width = 190, PlaceholderText = Tr("搜索用户名") };
    private readonly ComboBox _roleFilter = new() { Width = 115, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _resultCount = new() { AutoSize = true, ForeColor = Theme.TextMuted };
    private readonly Label[] _summaryValues = new Label[4];
    private IReadOnlyList<UserAccount> _visibleAccounts = [];

    public UserManageForm(Database db)
    {
        _db = db;
        Text = Tr("用户管理");
        Theme.ApplyForm(this);
        Font = Theme.FontSmall;
        Size = new Size(890, 520);
        FormBorderStyle = FormBorderStyle.Sizable;

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.GridHead;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.GridHead;
        _grid.BackgroundColor = Theme.PanelBg;
        _grid.BorderStyle = BorderStyle.None;
        _grid.GridColor = Theme.Border;
        _grid.ColumnHeadersHeight = 32;
        _grid.RowTemplate.Height = 34;
        _grid.MultiSelect = false;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.PrimarySoft;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        _grid.Columns.Add("id", "ID");
        _grid.Columns["id"]!.Visible = false;
        _grid.Columns.Add("sequence", Tr("序号"));
        _grid.Columns.Add("username", Tr("用户名"));
        _grid.Columns.Add("role", Tr("角色"));
        _grid.Columns.Add("created", Tr("创建时间"));
        _grid.Columns["sequence"]!.FillWeight = 38;
        _grid.Columns["username"]!.FillWeight = 120;
        if (Session.IsAdmin)
        {
            _grid.Columns.Add(new DataGridViewButtonColumn { Name = "reset", HeaderText = Tr("操作"), Text = Tr("重置密码"), UseColumnTextForButtonValue = true, FillWeight = 68 });
            _grid.Columns.Add(new DataGridViewButtonColumn { Name = "delete", HeaderText = "", Text = Tr("删除"), UseColumnTextForButtonValue = true, FillWeight = 54 });
            _grid.CellContentClick += async (_, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                var action = _grid.Columns[e.ColumnIndex].Name;
                if (action == "reset") ResetPassword();
                if (action == "delete") await DeleteUserAsync();
            };
        }

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6, 3, 6, 0) };
        if (Session.IsAdmin)
        {
            var add = Theme.MakeButton(Tr("新增用户"), Theme.Primary, Color.White, 100);
            add.Height = 30;
            add.Font = Theme.FontSmall;
            add.Click += async (_, _) => await AddUserAsync();
            header.Controls.Add(add);
        }
        var password = Theme.MakeButton(Tr("修改我的密码"), Theme.PanelBg, Theme.PrimaryDark, 126);
        Theme.StyleTool(password);
        password.Height = 30;
        password.Font = Theme.FontSmall;
        password.Click += (_, _) => ChangeOwnPassword();
        header.Controls.Add(password);

        var summary = new TableLayoutPanel { Dock = DockStyle.Top, Height = 70, ColumnCount = 4, Padding = new Padding(8, 0, 8, 6) };
        // 行高必须显式设定:否则这一行会按卡片面板的默认高度(100px)排,超出 70px 的表格,卡片底部被裁掉
        summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var summaryNames = new[] { Tr("用户总数"), Tr("管理员"), Tr("工程师"), Tr("操作员") };
        for (var i = 0; i < summaryNames.Length; i++)
        {
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            var card = Theme.MakeCard();
            card.Dock = DockStyle.Fill;
            card.Padding = new Padding(8, 3, 8, 3);
            var value = new Label { Dock = DockStyle.Fill, Font = Theme.FontLarge, ForeColor = Theme.PrimaryDark };
            _summaryValues[i] = value;
            card.Controls.Add(value);
            card.Controls.Add(new Label { Text = summaryNames[i], Dock = DockStyle.Top, Height = 20, ForeColor = Theme.TextMuted });
            summary.Controls.Add(card, i, 0);
        }

        _roleFilter.Items.AddRange([Tr("全部角色"), Tr("管理员"), Tr("工程师"), Tr("操作员")]);
        _roleFilter.SelectedIndex = 0;
        _search.AutoSize = false;
        _search.BorderStyle = BorderStyle.FixedSingle;
        var query = Theme.MakeButton(Tr("查询"), Theme.Primary, Color.White, 66);
        var reset = Theme.MakeButton(Tr("重置"), Theme.PrimarySoft, Theme.PrimaryDark, 66);
        query.Click += (_, _) =>
        {
            _appliedSearch = _search.Text.Trim();
            _appliedRole = _roleFilter.SelectedIndex > 0 ? _roleFilter.Text : null;
            ApplyFilters();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            query.PerformClick();
        };
        reset.Click += (_, _) =>
        {
            Logger.Info("用户管理：重置筛选条件");
            _search.Clear();
            _roleFilter.SelectedIndex = 0;
            query.PerformClick();
        };
        AcceptButton = query;
        void MatchFilterHeight() => _search.Height = query.Height = reset.Height = _roleFilter.Height;
        MatchFilterHeight();
        _roleFilter.SizeChanged += (_, _) => MatchFilterHeight();
        var filters = Theme.MakeControlRow(DockStyle.Top, 40, Theme.SurfaceMuted, false, _search, _roleFilter, query, reset, _resultCount);
        filters.Padding = new Padding(8, 0, 8, 0);

        Controls.Add(_grid);
        Controls.Add(filters);
        Controls.Add(summary);
        Controls.Add(header);
        SimpleFormChrome.Apply(this, showMaximize: true);
        Shown += async (_, _) => await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (IsDisposed) return;
        _resultCount.Text = Tr("正在加载用户…");
        foreach (Control control in Controls) control.Enabled = false;
        try
        {
            var users = await Task.Run(_db.ListUsers);
            if (!IsDisposed) SetAccounts(users);
        }
        catch (Exception ex)
        {
            Logger.Error("读取用户列表失败", ex);
            if (!IsDisposed) _resultCount.Text = Tr("读取用户失败，请重新打开用户管理");
        }
        finally
        {
            if (!IsDisposed)
                foreach (Control control in Controls) control.Enabled = true;
        }
    }

    private void SetAccounts(IReadOnlyList<UserAccount> users)
    {
        _visibleAccounts = Session.IsAdmin ? users : users.Where(user => user.Id == Session.Current?.Id).ToList();
        _summaryValues[0].Text = _visibleAccounts.Count.ToString();
        var roles = new[] { "admin", "engineer", "operator" };
        for (var i = 0; i < roles.Length; i++)
            _summaryValues[i + 1].Text = _visibleAccounts.Count(user => string.Equals(user.Role, roles[i], StringComparison.OrdinalIgnoreCase)).ToString();
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var query = _appliedSearch;
        var role = _appliedRole;
        _grid.Rows.Clear();
        foreach (var user in _visibleAccounts)
        {
            var displayRole = RoleDisplayName(user.Role);
            if (!user.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (role != null && displayRole != role)) continue;
            _grid.Rows.Add(user.Id, _grid.Rows.Count + 1, user.Username, displayRole, user.CreatedAt.ToString("yyyy-MM-dd HH:mm"));
        }
        _resultCount.Text = TrF("当前显示 {0} 条", _grid.Rows.Count);
    }

    private static string RoleDisplayName(string role) => role.Trim().ToLowerInvariant() switch
    {
        "admin" => Tr("管理员"),
        "engineer" => Tr("工程师"),
        "operator" => Tr("操作员"),
        _ => role + Tr("(未知)"),
    };

    private DataGridViewRow? SelectedRow() =>
        _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0] : null;

    private async Task AddUserAsync()
    {
        if (!RequireAdministrator(Tr("添加用户"))) return;
        // M7:单一表单替代三连 Prompt;取消/Esc/关闭均不创建,校验失败保留已填内容
        using var dlg = new AddUserForm();
        while (true)
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            if (!_db.AddUser(dlg.UserName, dlg.Password, dlg.Role))
            {
                ScanDialog.Show(this, Tr("添加失败:用户名已存在"), Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                continue; // 表单内容保留,便于改名重试
            }
            Logger.Info($"用户 {Session.CurrentName} 添加了用户 {dlg.UserName}({dlg.Role})");
            await ReloadAsync();
            return;
        }
    }

    /// <summary>添加用户单一表单:用户名/密码/确认密码/角色下拉,统一校验后提交。</summary>
    private sealed class AddUserForm : Form
    {
        private readonly TextBox _txtUser = new() { Width = 200, TabIndex = 0 };
        private readonly TextBox _txtPwd = new() { Width = 200, UseSystemPasswordChar = true, TabIndex = 1 };
        private readonly TextBox _txtPwd2 = new() { Width = 200, UseSystemPasswordChar = true, TabIndex = 2 };
        private readonly ComboBox _cboRole = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList, TabIndex = 3 };

        public string UserName => _txtUser.Text.Trim();
        public string Password => _txtPwd.Text;
        public string Password2 => _txtPwd2.Text;
        // M8:三角色下拉,稳定标识保存;默认操作员
        public string Role => _cboRole.SelectedIndex switch
        {
            0 => "admin",
            1 => "engineer",
            _ => "operator",
        };

        public AddUserForm()
        {
            Text = Tr("添加用户");
            Theme.ApplyForm(this);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(370, 232);
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;

            _cboRole.Items.AddRange([Tr("管理员"), Tr("工程师"), Tr("操作员")]);
            _cboRole.SelectedIndex = 2; // 默认操作员

            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 4; i++) _table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            AddRow(Tr("用户名"), _txtUser, 0);
            AddRow(Tr("密  码"), _txtPwd, 1);
            AddRow(Tr("确认密码"), _txtPwd2, 2);
            AddRow(Tr("角  色"), _cboRole, 3);

            var ok = Theme.MakeButton(Tr("创建"), Theme.Primary, Color.White, 90);
            var cancel = Theme.MakeButton(Tr("取消"), Theme.PanelBg, Theme.Text, 90);
            ok.Height = cancel.Height = 30;
            cancel.DialogResult = DialogResult.Cancel;
            ok.Click += (_, _) =>
            {
                var error =
                    UserName.Length == 0 ? Tr("请输入用户名") :
                    Password.Length == 0 ? Tr("请输入密码") :
                    Password != Password2 ? Tr("两次输入的密码不一致") : null;
                if (error != null)
                {
                    ScanDialog.Show(this, error, Tr("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return; // 表单保持打开,已填内容不丢
                }
                DialogResult = DialogResult.OK;
            };
            ok.Font = cancel.Font = Theme.FontSmall;
            var bottom = Theme.MakeControlRow(DockStyle.Bottom, 44, Theme.GridHead, true, cancel, ok);

            Controls.Add(_table);
            Controls.Add(bottom);
            AcceptButton = ok;
            CancelButton = cancel;
            SimpleFormChrome.Apply(this);
        }

        private readonly TableLayoutPanel _table = new() { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(8, 6, 8, 0) };

        private void AddRow(string label, Control c, int row)
        {
            var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(2, 0, 0, 0) };
            c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            c.Margin = new Padding(2, 0, 2, 0);
            _table.Controls.Add(lbl, 0, row);
            _table.Controls.Add(c, 1, row);
        }
    }

    private void ResetPassword()
    {
        if (!RequireAdministrator(Tr("重置其他用户密码"))) return;
        var row = SelectedRow();
        if (row == null) { ScanDialog.Show(this, Tr("请先选中用户")); return; }
        var username = row.Cells["username"].Value!.ToString();
        var id = Convert.ToInt64(row.Cells["id"].Value);
        if (!ShowPasswordChange(Tr("重置密码"), TrF("为 {0} 设置新密码", username), false, (_, password) =>
            _db.ChangePassword(id, password) ? null : Tr("密码保存失败，请重试"))) return;
        Logger.Info($"用户 {Session.CurrentName} 重置了 {username} 的密码");
        ScanDialog.Show(this, Tr("密码已重置"));
    }

    private async Task DeleteUserAsync()
    {
        if (!RequireAdministrator(Tr("删除用户"))) return;
        var row = SelectedRow();
        if (row == null) { ScanDialog.Show(this, Tr("请先选中用户")); return; }
        var username = row.Cells["username"].Value!.ToString();
        var id = Convert.ToInt64(row.Cells["id"].Value);
        if (ScanDialog.Show(this, TrF("确认删除用户 {0}?", username), Tr("确认删除"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        if (!_db.DeleteUser(id, username!))
            ScanDialog.Show(this, Tr("删除失败"));
        else
        {
            Logger.Info($"用户 {Session.CurrentName} 删除了用户 {username}");
            await ReloadAsync();
        }
    }

    private void ChangeOwnPassword()
    {
        var user = Session.Current;
        if (user == null) return;
        if (!ShowPasswordChange(Tr("修改密码"), Tr("修改当前账号的密码"), true, (current, password) =>
        {
            if (_db.ValidateUser(user.Username, current) == null) return Tr("当前密码不正确");
            return _db.ChangePassword(user.Id, password) ? null : Tr("密码保存失败，请重试");
        })) return;
        Logger.Info($"用户 {Session.CurrentName} 修改了自己的密码");
        ScanDialog.Show(this, Tr("密码已修改"));
    }

    private bool ShowPasswordChange(string title, string subtitle, bool requireCurrent,
        Func<string, string, string?> save)
    {
        using var form = new Form { Text = title, ShowInTaskbar = false };
        Theme.ApplyForm(form);
        form.ClientSize = new Size(430, requireCurrent ? 360 : 290);
        var fields = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 4, 18, 0), BackColor = Theme.PanelBg };
        TextBox AddField(string label)
        {
            var input = new TextBox { UseSystemPasswordChar = true, AccessibleName = label, TabIndex = fields.Controls.Count };
            var host = Theme.MakeInputHost(input);
            host.Height = 38;
            host.Dock = DockStyle.Top;
            host.TabIndex = input.TabIndex;
            fields.Controls.Add(host);
            host.BringToFront();
            var caption = new Label { Text = label, Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft };
            fields.Controls.Add(caption);
            fields.Controls.SetChildIndex(caption, 1);
            return input;
        }
        var current = requireCurrent ? AddField(Tr("当前密码")) : null;
        var password = AddField(Tr("新密码"));
        var confirmation = AddField(Tr("确认新密码"));
        var header = new Label { Text = subtitle, Dock = DockStyle.Top, Height = 31, TextAlign = ContentAlignment.MiddleLeft };
        var error = new Label { Dock = DockStyle.Bottom, Height = 28, ForeColor = Theme.Danger };
        fields.Controls.Add(header);
        fields.Controls.Add(error);

        var ok = Theme.MakeButton(Tr("确定"), Theme.Primary, Color.White, 84);
        var cancel = Theme.MakeButton(Tr("取消"), Theme.PanelBg, Theme.Text, 84);
        Theme.StyleTool(cancel);
        ok.Font = cancel.Font = Theme.FontSmall;
        ok.Height = cancel.Height = 32;
        cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) =>
        {
            if ((requireCurrent && string.IsNullOrEmpty(current?.Text)) || string.IsNullOrWhiteSpace(password.Text))
                error.Text = Tr("请填写密码");
            else if (password.Text != confirmation.Text)
            {
                error.Text = Tr("两次输入的新密码不一致");
                confirmation.Focus();
            }
            else
            {
                var failure = save(current?.Text ?? "", password.Text);
                if (failure == null) form.DialogResult = DialogResult.OK;
                else error.Text = failure;
            }
        };
        form.Controls.Add(fields);
        form.Controls.Add(Theme.MakeControlRow(DockStyle.Bottom, 48, Theme.GridHead, true, cancel, ok));
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        SimpleFormChrome.Apply(form);
        form.Shown += (_, _) => (current ?? password).Focus();
        return form.ShowDialog(this) == DialogResult.OK;
    }

    private bool RequireAdministrator(string operation)
    {
        if (Session.IsAdmin) return true;
        Logger.Warn($"拒绝越权操作: user={Session.CurrentName}, operation={operation}");
        ScanDialog.Show(this, TrF("权限不足：仅管理员可{0}", operation), Tr("拒绝访问"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }
}

/// <summary>简单输入对话框。</summary>
public static class Prompt
{
    public static string? Show(Form owner, string title, string label, bool mask = false)
    {
        using var form = new Form { Text = title, ShowInTaskbar = false };
        Theme.ApplyForm(form);
        form.ClientSize = new Size(420, 190);
        form.BackColor = Theme.Border;
        form.Padding = new Padding(1);
        var frame = new Panel { Dock = DockStyle.Fill, BackColor = Theme.PageBg };
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 10, 18, 8), BackColor = Theme.PanelBg };
        var txt = new TextBox { UseSystemPasswordChar = mask, AccessibleName = label };
        var input = Theme.MakeInputHost(txt);
        input.Dock = DockStyle.Top;
        var lbl = new Label { Text = label, Dock = DockStyle.Top, Height = 31, TextAlign = ContentAlignment.MiddleLeft };
        body.Controls.Add(input);
        body.Controls.Add(lbl);

        var ok = Theme.MakeButton(Tr("确定"), Theme.Primary, Color.White, 84);
        var cancel = Theme.MakeButton(Tr("取消"), Theme.PanelBg, Theme.Text, 84);
        Theme.StyleTool(cancel);
        ok.Height = cancel.Height = 32;
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        ok.Font = cancel.Font = Theme.FontSmall;
        var buttons = Theme.MakeControlRow(DockStyle.Bottom, 48, Theme.GridHead, true, cancel, ok);
        frame.Controls.Add(body);
        frame.Controls.Add(buttons);
        form.Controls.Add(frame);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        SimpleFormChrome.Apply(form);
        form.Shown += (_, _) => txt.Focus();
        return form.ShowDialog(owner) == DialogResult.OK ? txt.Text : null;
    }
}
