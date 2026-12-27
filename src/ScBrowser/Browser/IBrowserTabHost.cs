namespace ScBrowser.Browser;

/// <summary>
/// 标签页内容区的「宿主」抽象：由视图层实现，负责把 <see cref="BrowserTab"/> 的
/// WebView2 控件挂进可视化树、切换显示、以及从树上摘除。
/// <para>
/// 之所以抽成接口：<see cref="TabManager"/> 只管标签页的业务生命周期（状态、集合、
/// 当前页），不依赖任何 WPF 控件；可视化树的挂载/摘除由视图实现。
/// </para>
/// </summary>
public interface IBrowserTabHost
{
    /// <summary>把标签页的 WebView2 控件加入可视化树（初始隐藏）。</summary>
    void AttachTab(BrowserTab tab);

    /// <summary>从可视化树移除标签页的 WebView2 控件。</summary>
    void DetachTab(BrowserTab tab);

    /// <summary>
    /// 刷新内容区显示：<paramref name="active"/> 是当前激活页；当 <paramref name="splitFirst"/> /
    /// <paramref name="splitSecond"/> 非空时，两者按 <paramref name="layout"/> 与
    /// <paramref name="ratio"/> 同时显示（拆分视图），否则只显示激活页。
    /// </summary>
    void UpdateContent(
        BrowserTab? active,
        BrowserTab? splitFirst,
        BrowserTab? splitSecond,
        SplitViewLayout layout,
        double ratio);
}
