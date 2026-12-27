using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using ScBrowser.Browser;

namespace ScBrowser.Views.Controls;

/// <summary>
/// 标签页内容区宿主：把各标签的 WebView2 控件挂进可视化树，并按当前激活页 / 拆分视图切换显示。
/// <para>
/// <b>为什么所有 WebView2 都留在树上、只切 Visible 而不销毁</b>：销毁重建会丢失页面
/// 状态（滚动位置、表单、视频进度）并造成切换卡顿。全部保留 + 切换可见性是主流做法，
/// 代价就是每标签一份渲染进程内存（详见 <see cref="BrowserTab"/> 的进程模型说明）。
/// </para>
/// <para>
/// <b>拆分视图</b>：两个标签各自一个 WebView2，放进 Grid 的两列（或两行），中间留一列/一行
/// 放 <see cref="GridSplitter"/>。分隔条必须独占一列/一行——WebView2 是子 HWND，压在它上面的
/// WPF 元素收不到鼠标（airspace），但相邻布局列里的 WPF 元素正常可交互。
/// </para>
/// <para>
/// <b>airspace 提示</b>：WebView2 是基于 HWND 的控件，任何 WPF 元素都无法绘制在它之上。
/// 因此本控件只负责「填满内容区」，一切需要盖在网页之上的浮层（地址栏下拉等）
/// 必须走独立的顶层窗口（本项目尚未实现这类浮层，见 <c>ROADMAP.md</c> P1-5）。
/// </para>
/// </summary>
public sealed class BrowserContentHost : Grid, IBrowserTabHost
{
    /// <summary>分隔条占用的宽度/高度（DIP）。</summary>
    private const double SplitterThickness = 6;

    private readonly Dictionary<BrowserTab, WebView2> _views = [];
    private readonly GridSplitter _splitter;

    private BrowserTab? _active;
    private BrowserTab? _splitFirst;
    private BrowserTab? _splitSecond;
    private SplitViewLayout _layout = SplitViewLayout.SideBySide;
    private double _ratio = SplitViews.DefaultRatio;

    /// <summary>用户点击了拆分视图的另一侧页面（该侧 WebView2 获得焦点）→ 请求切换激活标签。</summary>
    public event EventHandler<BrowserTab>? TabActivationRequested;

    /// <summary>用户拖动分隔条改变了比例（已钳制）；由窗口层写回 <see cref="TabManager"/>。</summary>
    public event EventHandler<double>? SplitRatioChanged;

    public BrowserContentHost()
    {
        _splitter = new GridSplitter
        {
            Visibility = Visibility.Collapsed,
            ShowsPreview = false,
            Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _splitter.SetResourceReference(Control.BackgroundProperty, "SeparatorBrush");
        _splitter.DragCompleted += OnSplitterDragCompleted;
        Children.Add(_splitter);
    }

    public void AttachTab(BrowserTab tab)
    {
        // 惰性恢复的标签还没有引擎（View 为 null）；引擎创建后 BrowserTab 会再发一次
        // EngineAttached，那时才真正挂进来。
        if (tab.View is not { } view)
        {
            return;
        }

        if (_views.TryGetValue(tab, out var previous) && ReferenceEquals(previous, view))
        {
            return;
        }

        if (_views.TryGetValue(tab, out var stale))
        {
            RemoveView(stale);
        }

        _views[tab] = view;
        view.Visibility = Visibility.Collapsed;
        view.GotFocus += OnViewGotFocus;
        if (!Children.Contains(view))
        {
            Children.Add(view);
        }

        ApplyLayout();
    }

    public void DetachTab(BrowserTab tab)
    {
        if (_views.Remove(tab, out var view))
        {
            RemoveView(view);
        }

        ApplyLayout();
    }

    public void UpdateContent(
        BrowserTab? active,
        BrowserTab? splitFirst,
        BrowserTab? splitSecond,
        SplitViewLayout layout,
        double ratio)
    {
        _active = active;
        _splitFirst = splitFirst;
        _splitSecond = splitSecond;
        _layout = layout;
        _ratio = SplitViews.ClampRatio(ratio);
        ApplyLayout();
    }

    private void RemoveView(WebView2 view)
    {
        view.GotFocus -= OnViewGotFocus;
        if (Children.Contains(view))
        {
            Children.Remove(view);
        }
    }

    private void ApplyLayout()
    {
        var splitActive = _splitFirst is { } first
            && _splitSecond is { } second
            && !ReferenceEquals(first, second)
            && _views.ContainsKey(first)
            && _views.ContainsKey(second);

        // 清掉旧的行列定义前先摘掉子元素的附加属性，避免残留的行列下标越界。
        foreach (UIElement child in Children)
        {
            Grid.SetRow(child, 0);
            Grid.SetColumn(child, 0);
            Grid.SetRowSpan(child, 1);
            Grid.SetColumnSpan(child, 1);
        }

        ColumnDefinitions.Clear();
        RowDefinitions.Clear();

        foreach (var (tab, view) in _views)
        {
            view.Visibility = splitActive
                ? (ReferenceEquals(tab, _splitFirst) || ReferenceEquals(tab, _splitSecond)
                    ? Visibility.Visible
                    : Visibility.Collapsed)
                : (ReferenceEquals(tab, _active) ? Visibility.Visible : Visibility.Collapsed);
        }

        if (splitActive)
        {
            if (_layout == SplitViewLayout.SideBySide)
            {
                ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(_ratio, GridUnitType.Star),
                });
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SplitterThickness) });
                ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1 - _ratio, GridUnitType.Star),
                });
                RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                Grid.SetColumn(_views[_splitFirst!], 0);
                Grid.SetColumn(_views[_splitSecond!], 2);
                PlaceSplitter(row: 0, column: 1, direction: GridResizeDirection.Columns);
            }
            else
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                RowDefinitions.Add(new RowDefinition
                {
                    Height = new GridLength(_ratio, GridUnitType.Star),
                });
                RowDefinitions.Add(new RowDefinition { Height = new GridLength(SplitterThickness) });
                RowDefinitions.Add(new RowDefinition
                {
                    Height = new GridLength(1 - _ratio, GridUnitType.Star),
                });

                Grid.SetRow(_views[_splitFirst!], 0);
                Grid.SetRow(_views[_splitSecond!], 2);
                PlaceSplitter(row: 1, column: 0, direction: GridResizeDirection.Rows);
            }
        }
        else
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _splitter.Visibility = Visibility.Collapsed;
        }
    }

    private void PlaceSplitter(int row, int column, GridResizeDirection direction)
    {
        Grid.SetRow(_splitter, row);
        Grid.SetColumn(_splitter, column);
        _splitter.ResizeDirection = direction;
        _splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
        _splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
        _splitter.VerticalAlignment = VerticalAlignment.Stretch;
        _splitter.Visibility = Visibility.Visible;
    }

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        var (first, second) = _layout == SplitViewLayout.SideBySide
            ? (ColumnDefinitions[0].ActualWidth, ColumnDefinitions[2].ActualWidth)
            : (RowDefinitions[0].ActualHeight, RowDefinitions[2].ActualHeight);

        var total = first + second;
        if (total <= 0)
        {
            return;
        }

        // GridSplitter 会把星号列改写成像素值：结算成比例后重建星号定义，窗口缩放时仍按比例伸缩。
        _ratio = SplitViews.ClampRatio(first / total);
        ApplyLayout();
        SplitRatioChanged?.Invoke(this, _ratio);
    }

    private void OnViewGotFocus(object sender, RoutedEventArgs e)
    {
        if (_views.Count == 0 || sender is not WebView2 view)
        {
            return;
        }

        // GotFocus 可能在引擎初始化 / 重新挂载时触发；只有拆分视图里可见的非激活侧才算用户点了那一侧。
        if (view.Visibility != Visibility.Visible)
        {
            return;
        }

        foreach (var (tab, candidate) in _views)
        {
            if (ReferenceEquals(candidate, view)
                && !ReferenceEquals(tab, _active)
                && (ReferenceEquals(tab, _splitFirst) || ReferenceEquals(tab, _splitSecond)))
            {
                TabActivationRequested?.Invoke(this, tab);
                return;
            }
        }
    }
}
