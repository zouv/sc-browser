namespace ScBrowser.Browser;

/// <summary>拆分视图的排列方向（对齐 Chromium <c>split_tabs::SplitTabLayout</c>）。</summary>
public enum SplitViewLayout
{
    /// <summary>左右并排。</summary>
    SideBySide,

    /// <summary>上下堆叠。</summary>
    Stacked,
}

/// <summary>一个拆分视图的状态：标识、方向与分隔比例（第一个标签占可用空间的百分比）。</summary>
public sealed record SplitViewState(string Id, SplitViewLayout Layout, double Ratio);

/// <summary>
/// 拆分视图的纯换算：比例钳制、方向切换、持久化字符串。
/// 与 <see cref="TabManager"/> 分离，便于单测机械验证。
/// </summary>
public static class SplitViews
{
    /// <summary>默认对半分。</summary>
    public const double DefaultRatio = 0.5;

    /// <summary>最小比例：再小就看不到页面内容了。</summary>
    public const double MinRatio = 0.15;

    /// <summary>最大比例（另一侧至少留 15%）。</summary>
    public const double MaxRatio = 1 - MinRatio;

    /// <summary>把分隔比例钳制到可读范围；非有限数（NaN/Infinity）退回默认值。</summary>
    public static double ClampRatio(double ratio) =>
        double.IsFinite(ratio) ? Math.Clamp(ratio, MinRatio, MaxRatio) : DefaultRatio;

    /// <summary>切换排列方向。</summary>
    public static SplitViewLayout Toggle(SplitViewLayout layout) =>
        layout == SplitViewLayout.SideBySide ? SplitViewLayout.Stacked : SplitViewLayout.SideBySide;

    /// <summary>持久化/缓存用的稳定字符串。</summary>
    public static string ToStorageString(SplitViewLayout layout) =>
        layout == SplitViewLayout.Stacked ? "stacked" : "sideBySide";

    /// <summary>解析持久化字符串；未知值退回左右并排。</summary>
    public static SplitViewLayout ParseLayout(string? value) =>
        string.Equals(value, "stacked", StringComparison.OrdinalIgnoreCase)
            ? SplitViewLayout.Stacked
            : SplitViewLayout.SideBySide;
}
