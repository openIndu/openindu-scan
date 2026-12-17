using OpenIndu.Scan.UI;
using Xunit;

namespace OpenIndu.Scan.Tests;

/// <summary>工具栏按钮宽度的压缩算法。纯函数,不构造窗体,不依赖屏幕大小。</summary>
public sealed class ToolbarWidthTests
{
    private const int Floor = 52;

    [Fact]
    public void KeepsPreferredWidthsWhenTheyFit()
    {
        Assert.Equal(new[] { 80, 54, 95, 133 }, MainForm.FitWidths([80, 54, 95, 133], 400, Floor));
    }

    [Fact]
    public void ScalesProportionallyWhenNoButtonReachesTheFloor()
    {
        Assert.Equal(new[] { 100, 50, 50 }, MainForm.FitWidths([200, 100, 100], 200, 20));
    }

    [Fact]
    public void PinsButtonsAtTheFloorAndSharesTheRest()
    {
        // [200,100,60,20] 放进 300:后两个按比例会缩到 47 / 16,不足 52,固定在 52;前两个分摊剩下的 196
        Assert.Equal(new[] { 130, 65, 52, 52 }, MainForm.FitWidths([200, 100, 60, 20], 300, Floor));
    }

    [Fact]
    public void DropsTheFloorWhenEveryButtonWouldBePinned()
    {
        // 全部缩到 52 也要 104,超过预算 60:不再保底,整体等比缩,总宽仍然放得下
        var widths = MainForm.FitWidths([300, 200], 60, Floor);
        Assert.InRange(widths.Sum(), 60 - widths.Length, 60);
        Assert.InRange(widths[0], 35, 36);
        Assert.InRange(widths[1], 23, 24);
    }

    [Fact]
    public void EnglishToolbarFitsOnASmallScreen()
    {
        // 1280 宽窗口下英文界面 11 个工具栏按钮的实测宽度。1024 宽的屏幕上工具栏只有 648px,
        // 扣掉每钮 4px 间距后是 604px:必须放得下,否则最右的切换语言按钮会被裁掉
        int[] preferred = [80, 54, 95, 133, 85, 70, 59, 55, 89, 90, 52];
        var widths = MainForm.FitWidths(preferred, 648 - 4 * preferred.Length, Floor);
        Assert.InRange(widths.Sum(), 604 - preferred.Length, 604);
    }

    [Theory]
    [InlineData(604)]  // 1024 宽的屏幕
    [InlineData(860)]  // 1280 宽的窗体
    [InlineData(424)]  // 800 宽的屏幕:连最小宽度都放不下
    public void NeverExceedsTheBudget(int budget)
    {
        var random = new Random(20261216);
        for (var trial = 0; trial < 2000; trial++)
        {
            var preferred = Enumerable.Range(0, random.Next(2, 14)).Select(_ => random.Next(41, 340)).ToArray();
            var widths = MainForm.FitWidths(preferred, budget, Floor);
            if (preferred.Sum() <= budget)
            {
                Assert.Equal(preferred, widths);                                 // 本来就放得下:不压缩
                continue;
            }
            Assert.InRange(widths.Sum(), budget - preferred.Length, budget);     // 向下取整最多每钮少 1px
            Assert.All(widths, width => Assert.InRange(width, 1, preferred.Max()));
            Assert.Equal(preferred.Length, widths.Length);
        }
    }
}
