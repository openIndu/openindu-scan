using System.Drawing;
using System.Windows.Forms;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 布局检查:按控件的实际尺寸和实际字体判断,不依赖屏幕大小和缩放比例。
/// </summary>
internal static class LayoutCheck
{
    public static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    /// <summary>可见控件必须完整落在父容器可显示的区域里,否则会被容器裁掉(看不到、点不到)。</summary>
    public static List<string> ClippedControls(Control root)
    {
        var issues = new List<string>();
        foreach (var parent in Descendants(root).Append(root))
        {
            if (!parent.Visible) continue;
            // 可滚动的容器以整个可滚动区域为准(内容可以滚出来看);其他容器以当前可见的客户区为准
            var area = parent is ScrollableControl { AutoScroll: true } ? parent.DisplayRectangle : parent.ClientRectangle;
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible) continue;
                var cut = (Math.Max(0, area.Left - child.Left), Math.Max(0, area.Top - child.Top),
                    Math.Max(0, child.Right - area.Right), Math.Max(0, child.Bottom - area.Bottom));
                if (cut.Item1 > 1 || cut.Item2 > 1 || cut.Item3 > 1 || cut.Item4 > 1)
                    issues.Add(Describe(child) + $" is cut by {Describe(parent)} (left/top/right/bottom = {cut.Item1}/{cut.Item2}/{cut.Item3}/{cut.Item4}px)");
            }
        }
        return issues;
    }

    /// <summary>下拉框要放得下它最长的选项:下拉列表收起时只显示选中的那一项,放不下就被截断。</summary>
    public static List<string> TruncatedComboBoxes(Control root)
    {
        var issues = new List<string>();
        foreach (var combo in Descendants(root).OfType<ComboBox>())
        {
            if (!combo.Visible || combo.Items.Count == 0) continue;
            int widest = combo.Items.Cast<object>()
                .Select(item => TextRenderer.MeasureText(item.ToString() ?? "", combo.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width)
                .DefaultIfEmpty(0).Max();
            int arrow = SystemInformation.VerticalScrollBarWidth;
            if (widest + arrow > combo.Width)
                issues.Add($"combo '{combo.AccessibleName}' shows '{combo.Text}': widest option needs {widest + arrow}px, combo is {combo.Width}px");
        }
        return issues;
    }

    /// <summary>不自动调整大小的标签,文字换行后的总高度不能超过标签高度,否则后面的行看不到。</summary>
    public static List<string> ClippedLabels(Control root)
    {
        var issues = new List<string>();
        foreach (var label in Descendants(root).OfType<Label>())
        {
            if (!label.Visible || label.AutoSize || label.Text.Length == 0) continue;
            int needed = label.GetPreferredSize(new Size(Math.Max(1, label.Width - label.Padding.Horizontal), 0)).Height;
            if (needed > label.Height + 1)
                issues.Add(Describe(label) + $" needs {needed}px of height for its text, has {label.Height}px");
        }
        return issues;
    }

    /// <summary>标签文字在当前宽度内不需要换行(单行就放得下)。</summary>
    public static bool FitsOnOneLine(Label label) =>
        TextRenderer.MeasureText(label.Text, label.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width
            <= label.Width - label.Padding.Horizontal + 1;

    private static string Describe(Control control)
    {
        var text = control.Text.Replace("\r", " ").Replace("\n", " ");
        if (text.Length > 40) text = text[..40] + "…";
        var parent = control.Parent?.GetType().Name ?? "form";
        return $"{control.GetType().Name} '{text}' ({control.Width}x{control.Height} at {control.Left},{control.Top} in {parent})";
    }
}
