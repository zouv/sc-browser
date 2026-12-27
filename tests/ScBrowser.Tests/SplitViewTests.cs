using ScBrowser.Browser;

namespace ScBrowser.Tests;

/// <summary>拆分视图纯换算：比例钳制、方向切换、持久化字符串解析。</summary>
public class SplitViewTests
{
    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.0, 0.15)]
    [InlineData(-1.0, 0.15)]
    [InlineData(1.0, 0.85)]
    [InlineData(9.0, 0.85)]
    public void 比例应钳制在可读范围(double input, double expected)
    {
        Assert.Equal(expected, SplitViews.ClampRatio(input), 6);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void 非有限比例退回默认值(double input)
    {
        Assert.Equal(SplitViews.DefaultRatio, SplitViews.ClampRatio(input), 6);
    }

    [Fact]
    public void 切换方向应在并排与堆叠间往返()
    {
        Assert.Equal(SplitViewLayout.Stacked, SplitViews.Toggle(SplitViewLayout.SideBySide));
        Assert.Equal(SplitViewLayout.SideBySide, SplitViews.Toggle(SplitViewLayout.Stacked));
    }

    [Fact]
    public void 方向持久化字符串应可往返且未知值退回并排()
    {
        Assert.Equal("sideBySide", SplitViews.ToStorageString(SplitViewLayout.SideBySide));
        Assert.Equal("stacked", SplitViews.ToStorageString(SplitViewLayout.Stacked));
        Assert.Equal(SplitViewLayout.SideBySide, SplitViews.ParseLayout(SplitViews.ToStorageString(SplitViewLayout.SideBySide)));
        Assert.Equal(SplitViewLayout.Stacked, SplitViews.ParseLayout(SplitViews.ToStorageString(SplitViewLayout.Stacked)));
        Assert.Equal(SplitViewLayout.SideBySide, SplitViews.ParseLayout(null));
        Assert.Equal(SplitViewLayout.SideBySide, SplitViews.ParseLayout("unknown"));
        Assert.Equal(SplitViewLayout.Stacked, SplitViews.ParseLayout("STACKED"));
    }
}
