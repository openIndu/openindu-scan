using System.Drawing.Drawing2D;

namespace OpenIndu.Scan.UI;

/// <summary>openIndu Scan 的统一视觉令牌与 WinForms 基础组件。</summary>
public static class Theme
{
    public static readonly Color Primary = ColorTranslator.FromHtml("#477DA8");
    public static readonly Color PrimaryDark = ColorTranslator.FromHtml("#355D9D");
    public static readonly Color PrimarySoft = ColorTranslator.FromHtml("#CFE1EF");
    public static readonly Color Success = ColorTranslator.FromHtml("#187745");
    public static readonly Color SuccessSoft = ColorTranslator.FromHtml("#D8F0E2");
    public static readonly Color Danger = ColorTranslator.FromHtml("#B23D3D");
    public static readonly Color DangerSoft = ColorTranslator.FromHtml("#F2DDDF");
    public static readonly Color Warning = ColorTranslator.FromHtml("#D97706");
    public static readonly Color PageBg = ColorTranslator.FromHtml("#EEF2F6");
    public static readonly Color PanelBg = Color.White;
    public static readonly Color SurfaceMuted = ColorTranslator.FromHtml("#EDF1F5");
    public static readonly Color Border = ColorTranslator.FromHtml("#B8C1CB");
    public static readonly Color Text = ColorTranslator.FromHtml("#303841");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#68727E");
    public static readonly Color GridHead = ColorTranslator.FromHtml("#DFE3E8");

    public const int RadiusSmall = 3;
    public const int RadiusCard = 3;
    public const int Space = 8;

    public static Font FontNormal { get; } = new("Microsoft YaHei UI", 9F);
    public static Font FontBold { get; } = new("Microsoft YaHei UI", 9F, FontStyle.Bold);
    public static Font FontLarge { get; } = new("Microsoft YaHei UI", 14F, FontStyle.Bold);
    public static Font FontTitle { get; } = new("Microsoft YaHei UI", 18F, FontStyle.Bold);
    public static Font FontCounter { get; } = new("Segoe UI", 22F, FontStyle.Bold);
    public static Font FontLog { get; } = new("Consolas", 9F);

    internal static Font FontSmall { get; } = new("Microsoft YaHei UI", 11F, FontStyle.Regular, GraphicsUnit.Pixel);
    internal static Font FontClock { get; } = new("Consolas", 17F, FontStyle.Bold, GraphicsUnit.Pixel);
    internal static Font ToolIconFont { get; } = new("Segoe UI Symbol", 18F, FontStyle.Regular, GraphicsUnit.Pixel);
    internal static Font ExtraLargeToolIconFont { get; } = new("Segoe UI Symbol", 29F, FontStyle.Regular, GraphicsUnit.Pixel);
    internal static Font LargeToolIconFont { get; } = new("Segoe UI Symbol", 23F, FontStyle.Regular, GraphicsUnit.Pixel);
    internal static readonly Icon? ApplicationIcon = LoadApplicationIcon();

    private static Icon? LoadApplicationIcon()
    {
        using var resource = typeof(Theme).Assembly.GetManifestResourceStream("OpenIndu.Scan.AppIcon");
        if (resource == null) return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var icon = new Icon(resource);
        return (Icon)icon.Clone();
    }

    internal static void PaintGradient(Graphics graphics, Rectangle bounds, string top, string bottom)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var brush = new LinearGradientBrush(bounds, ColorTranslator.FromHtml(top), ColorTranslator.FromHtml(bottom), LinearGradientMode.Vertical);
        graphics.FillRectangle(brush, bounds);
    }

    // A single full-height row keeps native inputs and custom buttons on the same center line.
    internal static TableLayoutPanel MakeControlRow(DockStyle dock, int height, Color background,
        bool alignRight, params Control[] controls)
    {
        var row = new TableLayoutPanel
        {
            Dock = dock, Height = height, BackColor = background, Margin = Padding.Empty,
            RowCount = 1, ColumnCount = controls.Length + 1,
        };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var spacer = alignRight ? 0 : controls.Length;
        for (var i = 0; i < row.ColumnCount; i++)
        {
            if (i == spacer)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                continue;
            }
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var control = controls[alignRight ? i - 1 : i];
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(4, 0, 4, 0);
            row.Controls.Add(control, i, 0);
            if (control is ComboBox)
            {
                // WinForms can measure a native combo taller than its rendered height.
                control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                void CenterCombo()
                {
                    var top = Math.Max(0, (row.DisplayRectangle.Height - control.Height) / 2);
                    control.Margin = new Padding(4, top, 4, 0);
                }
                row.SizeChanged += (_, _) => CenterCombo();
                control.SizeChanged += (_, _) => CenterCombo();
                CenterCombo();
            }
        }
        return row;
    }

    internal static void StyleTool(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.BorderSize = 1;
        button.UseVisualStyleBackColor = false;
        button.BackColor = PanelBg;
        button.ForeColor = Text;
        button.Font = FontSmall;
        button.Cursor = Cursors.Hand;
        if (button is RoundedButton rounded) rounded.IsToolbarButton = true;
    }

    // Decode the 3543px original only once, keeping a small transparent copy for title bars.
    private static readonly Lazy<Bitmap?> TitleLogo = new(() => LoadLogo("openindu_logo_full.jpg"));

    private static Bitmap? LoadLogo(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "resources", file);
        if (!File.Exists(path)) return null;
        using var source = Image.FromFile(path);
        // The full wordmark sits inside a square white canvas.
        var bounds = file == "openindu_logo_full.jpg" && source.Size == new Size(3543, 3543)
            ? new Rectangle(490, 1420, 2564, 704)
            : new Rectangle(Point.Empty, source.Size);
        var image = new Bitmap(144 * bounds.Width / bounds.Height, 144, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var attributes = new System.Drawing.Imaging.ImageAttributes();
        attributes.SetColorKey(Color.FromArgb(230, 230, 230), Color.White);
        graphics.DrawImage(source, new Rectangle(0, 0, image.Width, image.Height),
            bounds.X, bounds.Y, bounds.Width, bounds.Height, GraphicsUnit.Pixel, attributes);
        return image;
    }

    internal static PictureBox MakeBrandImage(bool blendLightBackground = false)
    {
        var picture = new PictureBox
        {
            SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "openIndu", BackColor = Color.Transparent,
        };
        if (!blendLightBackground && TitleLogo.Value is Bitmap title)
            picture.Image = (Bitmap)title.Clone();
        else
            picture.Image = LoadLogo("openindu_logo.jpg");
        picture.Disposed += (_, _) => picture.Image?.Dispose();
        return picture;
    }

    public static void ApplyForm(Form form)
    {
        form.Icon = ApplicationIcon;
        form.Font = FontNormal;
        form.ForeColor = Text;
        form.BackColor = PageBg;
        form.StartPosition = FormStartPosition.CenterParent;
        form.MaximizeBox = false;
        form.MinimizeBox = false;
        form.AutoScaleMode = AutoScaleMode.Dpi;
    }

    /// <summary>保留原 API；调用方自动获得统一圆角按钮。文字比给定宽度长时按文字放宽,避免截断。</summary>
    public static Button MakeButton(string text, Color back, Color fore, int width = 120, bool outlined = true)
    {
        var button = new RoundedButton
        {
            Text = text,
            BackColor = back,
            ForeColor = fore,
            FlatStyle = FlatStyle.Flat,
            FlatAppearance = { BorderSize = outlined ? 1 : 0 },
            Font = FontBold,
            Height = 40,
            Width = width,
            Radius = RadiusSmall,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
            Margin = new Padding(4),
        };
        var measured = TextRenderer.MeasureText(text, button.Font, Size.Empty, TextFormatFlags.SingleLine).Width + 28;
        if (measured > width) button.Width = measured;
        return button;
    }

    public static RoundedPanel MakeCard(int radius = RadiusCard) => new()
    {
        BackColor = PanelBg,
        BorderColor = Border,
        BorderWidth = 1,
        Radius = radius,
        Padding = new Padding(20),
    };

    public static RoundedPanel MakeInputHost(TextBox textBox)
    {
        var host = new RoundedPanel
        {
            BackColor = PanelBg,
            BorderColor = Border,
            BorderWidth = 1,
            Radius = RadiusSmall,
            Height = 42,
            Padding = new Padding(12, 10, 12, 8),
            Margin = new Padding(0, 4, 0, 10),
        };
        textBox.BorderStyle = BorderStyle.None;
        textBox.BackColor = PanelBg;
        textBox.ForeColor = Text;
        textBox.Font = FontNormal;
        textBox.Dock = DockStyle.Fill;
        textBox.Enter += (_, _) => { host.BorderColor = Primary; host.Invalidate(); };
        textBox.Leave += (_, _) => { host.BorderColor = Border; host.Invalidate(); };
        host.Controls.Add(textBox);
        return host;
    }

    public static Label MakeChip(string text, Color foreground, Color background) => new RoundedLabel
    {
        Text = text,
        AutoSize = true,
        Font = FontBold,
        ForeColor = foreground,
        BackColor = background,
        Padding = new Padding(10, 5, 10, 5),
        Margin = new Padding(4),
    };

    internal static GraphicsPath RoundedPath(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0) return path;
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }
        var arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}

public class RoundedPanel : Panel
{
    public int Radius { get; set; } = Theme.RadiusCard;
    public int BorderWidth { get; set; } = 1;
    public Color BorderColor { get; set; } = Theme.Border;

    public RoundedPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.PageBg);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedPath(bounds, Radius);
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillPath(fill, path);
        if (BorderWidth > 0)
        {
            using var pen = new Pen(BorderColor, BorderWidth);
            e.Graphics.DrawPath(pen, path);
        }
        base.OnPaint(e);
    }
}

public class RoundedLabel : Label
{
    public int Radius { get; set; } = Theme.RadiusSmall;

    public RoundedLabel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.PageBg);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedPath(bounds, Radius);
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillPath(fill, path);
        var textBounds = Rectangle.Inflate(bounds, -Padding.Horizontal / 2, -Padding.Vertical / 2);
        TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class BufferedPanel : Panel
{
    public BufferedPanel() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                                       ControlStyles.ResizeRedraw, true);
}

internal sealed class BufferedFlowLayoutPanel : FlowLayoutPanel
{
    public BufferedFlowLayoutPanel() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                                                 ControlStyles.ResizeRedraw, true);
}

public class RoundedButton : Button
{
    public int Radius { get; set; } = Theme.RadiusSmall;

    internal bool IsToolbarButton { get; set; }
    internal string ToolSymbol { get; set; } = "";
    internal Color ToolSymbolColor { get; set; }

    public RoundedButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.PageBg);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedPath(bounds, Radius);
        var fillColor = Enabled ? BackColor : ColorTranslator.FromHtml("#CBD5E1");
        if (IsToolbarButton)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using var gradient = new LinearGradientBrush(bounds, fillColor,
                BackColor == Theme.PanelBg ? Theme.GridHead : fillColor, LinearGradientMode.Vertical);
            using var border = new Pen(Theme.Border);
            e.Graphics.FillPath(gradient, path);
            e.Graphics.DrawPath(border, path);
            if (ToolSymbol.Length > 0)
            {
                var iconFont = Height >= 80 ? Theme.ExtraLargeToolIconFont : Width >= 110 ? Theme.LargeToolIconFont : Theme.ToolIconFont;
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
                int labelWidth = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, flags).Width;
                int iconWidth = TextRenderer.MeasureText(e.Graphics, ToolSymbol, iconFont, Size.Empty, flags).Width;
                const int gap = 4;
                int groupWidth = labelWidth + iconWidth + gap;
                int start = Math.Max(2, (bounds.Width - groupWidth) / 2);
                // Segoe UI Symbol glyphs sit visibly lower than the toolbar label when
                // both font cells are centered; compensate for the glyph's optical center.
                int iconCenterOffset = Math.Max(1, (int)Math.Round(iconFont.Size / 12F));
                TextRenderer.DrawText(e.Graphics, ToolSymbol, iconFont,
                    new Rectangle(start, -iconCenterOffset, iconWidth, bounds.Height), Enabled ? ToolSymbolColor : Theme.TextMuted,
                    flags | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                bounds = new Rectangle(start + iconWidth + gap, 0, Math.Max(0, labelWidth), bounds.Height);
            }
        }
        else
        {
            using var fill = new SolidBrush(fillColor);
            e.Graphics.FillPath(fill, path);
            // 浅色按钮与页面底色接近,不描边就看不出按钮边界
            if (FlatAppearance.BorderSize > 0 || (Enabled && fillColor.GetBrightness() > 0.6f))
            {
                var color = Enabled ? (FlatAppearance.BorderSize > 0 ? Theme.PrimaryDark : Theme.Border) : Color.SlateGray;
                using var outline = new Pen(color) { Alignment = PenAlignment.Inset };
                e.Graphics.DrawPath(outline, path);
            }
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Enabled ? ForeColor : Theme.TextMuted,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            | (IsToolbarButton ? TextFormatFlags.NoPadding : TextFormatFlags.Default));
        if (Focused && ShowFocusCues && IsToolbarButton)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}
