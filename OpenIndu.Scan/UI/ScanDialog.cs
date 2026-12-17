using static OpenIndu.Scan.Core.Strings;
namespace OpenIndu.Scan.UI;

internal static class ScanDialog
{
    internal static DialogResult Show(Form owner, string message, string title = "提示",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
    {
        title = Tr(title); // 默认标题是编译期常量,只能在这里翻译;调用方传来的标题已翻译,Tr 原样返回
        var confirmation = buttons == MessageBoxButtons.YesNo;
        var accent = icon == MessageBoxIcon.Error ? Theme.Danger
            : icon == MessageBoxIcon.Warning ? Theme.Warning : Theme.PrimaryDark;
        var size = TextRenderer.MeasureText(message, Theme.FontNormal, new Size(420, 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        using var dialog = new Form { Text = title, ShowInTaskbar = false };
        Theme.ApplyForm(dialog);
        dialog.ClientSize = new Size(488, Math.Clamp(size.Height + 125, 172, 430));
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 11, 18, 8), BackColor = Theme.PanelBg };
        var content = new TextBox
        {
            Text = message, Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, TabStop = false,
            BackColor = Theme.PanelBg, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
            ScrollBars = size.Height > 280 ? ScrollBars.Vertical : ScrollBars.None,
        };
        var heading = new Label { Text = title, Dock = DockStyle.Top, Height = 26, ForeColor = accent, Font = Theme.FontBold };
        body.Controls.Add(content);
        body.Controls.Add(heading);

        var primary = Theme.MakeButton(Tr("确定"), accent, Color.White, 84);
        primary.DialogResult = confirmation ? DialogResult.Yes : DialogResult.OK;
        primary.Height = 31;
        primary.Font = Theme.FontSmall;
        TableLayoutPanel actions;
        if (confirmation)
        {
            var cancel = Theme.MakeButton(Tr("取消"), Theme.PanelBg, Theme.Text, 84);
            Theme.StyleTool(cancel);
            cancel.DialogResult = DialogResult.No;
            cancel.Height = 31;
            cancel.Font = Theme.FontSmall;
            actions = Theme.MakeControlRow(DockStyle.Bottom, 48, Theme.GridHead, true, cancel, primary);
            dialog.AcceptButton = cancel;
            dialog.CancelButton = cancel;
            dialog.Shown += (_, _) => cancel.Focus();
        }
        else
        {
            actions = Theme.MakeControlRow(DockStyle.Bottom, 48, Theme.GridHead, true, primary);
            dialog.CancelButton = primary;
        }
        dialog.Controls.Add(body);
        dialog.Controls.Add(actions);
        SimpleFormChrome.Apply(dialog);
        // 设置页等嵌入页带自动滚动:模态弹窗关闭后焦点回到原控件,滚动容器会把内容滚到该控件,
        // 把用户正在看的位置冲掉。这里记下弹窗前的滚动位置,关闭后放回去。
        var scrolled = NearestScrollable(owner);
        var position = scrolled?.AutoScrollPosition ?? Point.Empty;
        void Restore()
        {
            if (scrolled is { IsDisposed: false } && scrolled.AutoScrollPosition != position)
                scrolled.AutoScrollPosition = new Point(-position.X, -position.Y);
        }
        var result = dialog.ShowDialog(owner);
        Restore();
        if (!owner.IsDisposed) owner.BeginInvoke((Action)Restore);
        return result;
    }

    private static ScrollableControl? NearestScrollable(Control? control)
    {
        for (var current = control; current != null; current = current.Parent)
            if (current is ScrollableControl { AutoScroll: true } scrollable) return scrollable;
        return null;
    }
}
