using System.Runtime.InteropServices;

namespace OpenIndu.Scan.UI;

/// <summary>极简无边框标题栏，替代系统窗口外框。</summary>
public static class SimpleFormChrome
{
    private static readonly Dictionary<Form, ChromeNativeWindow> Windows = [];

    public static void AttachDrag(Control control, Form form) => control.MouseDown += (_, e) => BeginDrag(form, e);

    public static void Apply(Form form, bool showMinimize = false, bool showMaximize = false)
    {
        if (form.Controls.Find("SimpleFormChrome", false).Length > 0) return;
        form.FormBorderStyle = FormBorderStyle.None;
        if (!showMaximize)
        {
            form.Padding = new Padding(
                Math.Max(1, form.Padding.Left), Math.Max(1, form.Padding.Top),
                Math.Max(1, form.Padding.Right), Math.Max(1, form.Padding.Bottom));
            form.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, form.ClientRectangle,
                Theme.Border, ButtonBorderStyle.Solid);
        }
        var native = new ChromeNativeWindow(form);
        Windows[form] = native;
        form.HandleDestroyed += (_, _) =>
        {
            native.ReleaseHandle();
            Windows.Remove(form);
        };

        var bar = new Panel
        {
            Name = "SimpleFormChrome",
            Dock = DockStyle.Top,
            Height = showMinimize ? 40 : 34,
            BackColor = Theme.GridHead,
            Padding = new Padding(14, 0, 8, 0),
        };
        bar.Paint += (_, e) =>
        {
            Theme.PaintGradient(e.Graphics, bar.ClientRectangle, "#FAFAFA", "#E7E7E7");
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };
        var title = new Label
        {
            Dock = DockStyle.Fill,
            Text = form.Text,
            Font = Theme.FontNormal,
            ForeColor = Theme.TextMuted,
            TextAlign = showMaximize ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent,
        };
        form.TextChanged += (_, _) => title.Text = form.Text;
        title.MouseDown += (_, e) => BeginDrag(form, e);
        bar.MouseDown += (_, e) => BeginDrag(form, e);
        title.DoubleClick += (_, _) => ToggleMaximize(form);
        bar.DoubleClick += (_, _) => ToggleMaximize(form);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 40 + (showMinimize ? 40 : 0) + (showMaximize ? 40 : 0),
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent,
        };
        if (showMinimize)
            actions.Controls.Add(WindowButton("最小化", () => form.WindowState = FormWindowState.Minimized));
        if (showMaximize)
        {
            var maximize = WindowButton(form.WindowState == FormWindowState.Maximized ? "还原" : "最大化",
                () => ToggleMaximize(form));
            actions.Controls.Add(maximize);
            form.Resize += (_, _) =>
            {
                maximize.AccessibleName = form.WindowState == FormWindowState.Maximized ? "还原" : "最大化";
                maximize.Invalidate();
            };
        }
        actions.Controls.Add(WindowButton("关闭", form.Close));
        bar.Controls.Add(title);
        if (showMinimize) actions.Padding = new Padding(0, 3, 0, 0);
        bar.Controls.Add(actions);
        if (showMaximize)
        {
            var brand = new Panel { Dock = DockStyle.Left, Width = actions.Width, BackColor = Color.Transparent };
            var icon = Theme.MakeBrandImage();
            icon.Bounds = new Rectangle(4, (bar.Height - 28) / 2, brand.Width - 8, 28);
            AttachDrag(brand, form);
            AttachDrag(icon, form);
            brand.Controls.Add(icon);
            bar.Controls.Add(brand);
            brand.SendToBack();
        }
        form.Controls.Add(bar);
        bar.SendToBack();
        form.MouseDown += (_, e) => BeginDrag(form, e);
        form.MouseMove += (_, e) => ResizeHitTest(form, e);
        bar.MouseMove += (_, e) => ResizeHitTest(form, e);
    }

    /// <summary>嵌入主窗口容器时移除子窗体自己的标题栏。</summary>
    public static void Remove(Form form)
    {
        foreach (var chrome in form.Controls.Find("SimpleFormChrome", false))
            chrome.Dispose();
        if (Windows.Remove(form, out var native)) native.ReleaseHandle();
    }

    private static void ToggleMaximize(Form form) => form.WindowState =
        form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;

    private static void ResizeHitTest(Form form, MouseEventArgs e)
    {
        if (form.WindowState == FormWindowState.Maximized) { form.Cursor = Cursors.Default; return; }
        var p = form.PointToClient(Control.MousePosition);
        const int grip = 6;
        var left = p.X <= grip;
        var right = p.X >= form.ClientSize.Width - grip;
        var top = p.Y <= grip;
        var bottom = p.Y >= form.ClientSize.Height - grip;
        form.Cursor = (left, top, right, bottom) switch
        {
            (true, true, _, _) => Cursors.SizeNWSE,
            (_, true, true, _) => Cursors.SizeNESW,
            (true, _, _, true) => Cursors.SizeNESW,
            (_, _, true, true) => Cursors.SizeNWSE,
            (true, _, _, _) or (_, _, true, _) => Cursors.SizeWE,
            (_, true, _, _) or (_, _, _, true) => Cursors.SizeNS,
            _ => Cursors.Default,
        };
    }

    private static Button WindowButton(string text, Action action)
    {
        var button = new Button
        {
            AccessibleName = text,
            Width = 40,
            Height = 33,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.Transparent,
            ForeColor = Theme.Text,
            Margin = Padding.Empty,
            TabStop = false,
            Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = text == "关闭" ? Theme.DangerSoft : Theme.PrimarySoft;
        button.Paint += (_, e) =>
        {
            var side = Math.Max(10, button.Height / 3);
            var x = (button.Width - side) / 2;
            var y = (button.Height - side) / 2;
            using var pen = new Pen(button.ForeColor, Math.Max(1f, side / 11f));
            switch (button.AccessibleName)
            {
                case "最小化":
                    e.Graphics.DrawLine(pen, x, y + side / 2, x + side, y + side / 2);
                    break;
                case "最大化":
                    e.Graphics.DrawRectangle(pen, x, y, side, side);
                    break;
                case "还原":
                    var offset = side / 4;
                    e.Graphics.DrawRectangle(pen, x, y + offset, side - offset, side - offset);
                    e.Graphics.DrawLines(pen, new Point[] {
                        new(x + offset, y + offset), new(x + offset, y), new(x + side, y),
                        new(x + side, y + side - offset), new(x + side - offset, y + side - offset),
                    });
                    break;
                case "关闭":
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    e.Graphics.DrawLine(pen, x, y, x + side, y + side);
                    e.Graphics.DrawLine(pen, x + side, y, x, y + side);
                    break;
            }
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static void BeginDrag(Form form, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(form.Handle, 0xA1, (nint)2, nint.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint handle, int message, nint wParam, nint lParam);

    private sealed class ChromeNativeWindow : NativeWindow
    {
        private readonly Form _form;
        public ChromeNativeWindow(Form form) { _form = form; AssignHandle(form.Handle); }

        protected override void WndProc(ref Message m)
        {
            const int WmNcHitTest = 0x0084;
            if (m.Msg == WmNcHitTest && _form.WindowState == FormWindowState.Normal)
            {
                base.WndProc(ref m);
                if ((int)m.Result != 1) return;
                var raw = m.LParam.ToInt64();
                var point = _form.PointToClient(new Point((short)(raw & 0xffff), (short)((raw >> 16) & 0xffff)));
                const int grip = 7;
                var left = point.X < grip;
                var right = point.X >= _form.ClientSize.Width - grip;
                var top = point.Y < grip;
                var bottom = point.Y >= _form.ClientSize.Height - grip;
                m.Result = (left, top, right, bottom) switch
                {
                    (true, true, _, _) => 13,
                    (_, true, true, _) => 14,
                    (true, _, _, true) => 16,
                    (_, _, true, true) => 17,
                    (true, _, _, _) => 10,
                    (_, _, true, _) => 11,
                    (_, true, _, _) => 12,
                    (_, _, _, true) => 15,
                    _ => 1,
                };
                return;
            }
            base.WndProc(ref m);
        }
    }
}
