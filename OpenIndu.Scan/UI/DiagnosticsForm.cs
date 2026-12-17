using static OpenIndu.Scan.Core.Strings;
namespace OpenIndu.Scan.UI;

public sealed class DiagnosticsForm : Form
{
    public DiagnosticsForm(Func<IReadOnlyList<(string Device, string State, Color Color)>> readStatus)
    {
        Text = Tr("运行诊断");
        Theme.ApplyForm(this);
        Font = Theme.FontSmall;
        ClientSize = new Size(540, Math.Clamp(154 + readStatus().Count * 42, 310, 540));
        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 6) };
        var heading = new Label
        {
            Dock = DockStyle.Top, Height = 38, Text = Tr("设备与运行状态"),
            Font = Theme.FontBold, ForeColor = Theme.PrimaryDark, TextAlign = ContentAlignment.MiddleLeft,
        };
        var monitor = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.PanelBg };
        var close = Theme.MakeButton(Tr("关闭"), Theme.PrimarySoft, Theme.PrimaryDark, 80);
        close.Height = 30;
        close.Font = Theme.FontSmall;
        close.Click += (_, _) => Close();
        var footer = Theme.MakeControlRow(DockStyle.Bottom, 48, Theme.PageBg, true, close);
        var updated = new Label { Dock = DockStyle.Fill, ForeColor = Theme.TextMuted, TextAlign = ContentAlignment.MiddleLeft };
        footer.Controls.Add(updated, 0, 0);
        content.Controls.Add(monitor);
        content.Controls.Add(heading);
        content.Controls.Add(footer);
        Controls.Add(content);
        AcceptButton = CancelButton = close;
        SimpleFormChrome.Apply(this);

        var rows = new List<(Label Name, Label State)>();
        void RefreshStatus()
        {
            var status = readStatus();
            while (rows.Count < status.Count)
            {
                var row = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(12, 0, 12, 0) };
                var name = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
                var state = new Label { Dock = DockStyle.Right, Width = 112, TextAlign = ContentAlignment.MiddleRight };
                row.Controls.Add(name);
                row.Controls.Add(state);
                monitor.Controls.Add(row);
                row.BringToFront();
                rows.Add((name, state));
            }
            for (var i = 0; i < rows.Count; i++)
            {
                var (name, state) = rows[i];
                name.Parent!.Visible = i < status.Count;
                if (i >= status.Count) continue;
                name.Text = status[i].Device;
                state.Text = "●  " + status[i].State;
                state.ForeColor = status[i].Color;
            }
            updated.Text = TrF("更新于 {0:HH:mm:ss}", DateTime.Now);
        }

        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => RefreshStatus();
        Shown += (_, _) => { RefreshStatus(); timer.Start(); };
        Disposed += (_, _) => timer.Dispose();
    }
}
