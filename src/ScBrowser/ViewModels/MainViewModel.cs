using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScBrowser.Browser;
using ScBrowser.Services;
using ScBrowser.Storage;

namespace ScBrowser.ViewModels;

/// <summary>
/// 外壳主视图模型：标签条、工具栏、地址栏的粘合层。
/// 真正的浏览逻辑在 <see cref="TabManager"/> / <see cref="BrowserTab"/>；这里只做
/// 状态投影与命令转译，不直接操作 WebView2。
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly TabManager _tabs;
    private readonly BookmarkRepository _bookmarks;
    private readonly SettingsService _settings;
    private readonly HistoryRepository _history;
    private readonly DownloadManager? _downloads;
    private readonly ExtensionService? _extensions;

    public MainViewModel(
        TabManager tabs,
        BookmarkRepository bookmarks,
        SettingsService settings,
        HistoryRepository history,
        DownloadManager? downloads = null,
        ExtensionService? extensions = null)
    {
        _tabs = tabs;
        _bookmarks = bookmarks;
        _settings = settings;
        _history = history;
        _downloads = downloads;
        _extensions = extensions;

        _tabs.ActiveTabChanged += (_, tab) => HandleActiveTabChanged(tab);

        if (_downloads is not null)
        {
            _downloads.Changed += (_, _) => RefreshDownloadIndicator();
            RefreshDownloadIndicator();
        }

        if (_extensions is not null)
        {
            _extensions.Changed += (_, _) => _ = RefreshExtensionsAsync();
        }

        // 书签数据变化（本窗口、内部页面、别的窗口）→ 刷新书签栏与星标状态。
        _bookmarks.Changed += (_, _) => _ = RefreshBookmarksAsync();
        _ = RefreshBookmarksAsync();

        // 设置变化（例如设置页切「始终显示书签栏」/「显示主页按钮」）→ 重算相关可见性。
        _settings.Changed += (_, _) =>
        {
            UpdateBookmarksBarVisibility();
            UpdateHomeButtonVisibility();
        };
        UpdateHomeButtonVisibility();
    }

    /// <summary>是否有正在下载的条目（工具栏下载指示器）。</summary>
    [ObservableProperty]
    private bool _hasActiveDownloads;

    /// <summary>正在下载的条目数。</summary>
    [ObservableProperty]
    private int _activeDownloadCount;

    /// <summary>进行中下载的综合进度 0-100（工具栏进度环）。</summary>
    [ObservableProperty]
    private double _downloadProgress;

    private void RefreshDownloadIndicator()
    {
        ActiveDownloadCount = _downloads?.ActiveCount ?? 0;
        HasActiveDownloads = ActiveDownloadCount > 0;
        DownloadProgress = _downloads?.ActiveProgress ?? 0;
    }

    /// <summary>已固定到工具栏的扩展按钮（顺序 = 固定顺序）。图标已解码成 WPF 可用的位图。</summary>
    public ObservableCollection<ExtensionButton> ExtensionButtons { get; } = [];

    /// <summary>已启用但未固定的扩展（放进工具栏右侧的「拼图」菜单）。</summary>
    public ObservableCollection<ExtensionButton> UnpinnedExtensions { get; } = [];

    /// <summary>是否有可显示的固定扩展按钮。</summary>
    [ObservableProperty]
    private bool _hasExtensions;

    /// <summary>是否有未固定的启用扩展（决定「拼图」菜单按钮显隐）。</summary>
    [ObservableProperty]
    private bool _hasUnpinnedExtensions;

    /// <summary>是否有任意已启用的扩展（拼图按钮在 Chrome 里只要有扩展就显示）。</summary>
    [ObservableProperty]
    private bool _hasAnyExtensions;

    /// <summary>工具栏是否显示主页按钮（自定义工具栏菜单 / 设置页外观可切换，持久化）。</summary>
    [ObservableProperty]
    private bool _isHomeButtonVisible = true;

    /// <summary>重新读取当前 profile 的扩展列表（启动后与扩展发生变化时调用）。</summary>
    public async Task RefreshExtensionsAsync()
    {
        if (_extensions is null)
        {
            return;
        }

        var list = await _extensions.ListAsync(_tabs.Profile).ConfigureAwait(true);

        ExtensionButtons.Clear();
        UnpinnedExtensions.Clear();
        foreach (var extension in list.Where(e => e.IsEnabled))
        {
            var button = new ExtensionButton(
                extension.Id,
                extension.Name,
                DecodeIcon(extension.IconDataUrl),
                extension.PopupPath,
                extension.OptionsPath);

            if (extension.IsPinned)
            {
                ExtensionButtons.Add(button);
            }
            else
            {
                UnpinnedExtensions.Add(button);
            }
        }

        HasExtensions = ExtensionButtons.Count > 0;
        HasUnpinnedExtensions = UnpinnedExtensions.Count > 0;
        HasAnyExtensions = HasExtensions || HasUnpinnedExtensions;
    }

    /// <summary>切换扩展的固定状态（拼图菜单图钉 / 自定义工具栏勾选）。</summary>
    public void ToggleExtensionPinned(ExtensionButton extension)
    {
        var pinned = ExtensionButtons.Any(b => string.Equals(b.Id, extension.Id, StringComparison.Ordinal));
        _extensions?.SetPinned(extension.Id, !pinned);
    }

    /// <summary>切换主页按钮显隐（自定义工具栏菜单，Chrome 同款开关）并落盘。</summary>
    public void ToggleHomeButton()
    {
        _settings.Update(s => s.ShowHomeButton = !s.ShowHomeButton);
        UpdateHomeButtonVisibility();
    }

    public void UpdateHomeButtonVisibility() => IsHomeButtonVisible = _settings.Current.ShowHomeButton;

    private static System.Windows.Media.ImageSource? DecodeIcon(string? dataUrl)
    {
        if (string.IsNullOrEmpty(dataUrl))
        {
            return null;
        }

        // WPF 的 BitmapImage 解不了 SVG；这类图标在扩展页 <img> 里能显示，但工具栏退回通用字形。
        if (dataUrl.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var comma = dataUrl.IndexOf(',');
        if (comma < 0)
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new System.IO.MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            // 图标坏了不至于让工具栏渲染失败。
            return null;
        }
    }

    /// <summary>地址栏下拉的候选行。</summary>
    public ObservableCollection<SuggestionItem> Suggestions { get; } = [];

    private int _selectedSuggestion = -1;

    /// <summary>当前键盘高亮的候选；没有则为 <c>null</c>。</summary>
    public SuggestionItem? SelectedSuggestion =>
        _selectedSuggestion >= 0 && _selectedSuggestion < Suggestions.Count
            ? Suggestions[_selectedSuggestion]
            : null;

    /// <summary>标签条的数据源（与 <see cref="TabManager.Tabs"/> 同一集合实例）。</summary>
    public ObservableCollection<BrowserTab> Tabs => _tabs.Tabs;

    /// <summary>本窗口是否无痕（驱动标签条上的「无痕」徽标与窗口标题）。</summary>
    public bool IsIncognito => _tabs.IsIncognito;

    /// <summary>当前激活标签。</summary>
    [ObservableProperty]
    private BrowserTab? _activeTab;

    /// <summary>地址栏文本。</summary>
    [ObservableProperty]
    private string _addressBarText = string.Empty;

    /// <summary>地址栏是否处于编辑态；编辑时不要用页面地址覆盖用户输入。</summary>
    [ObservableProperty]
    private bool _isAddressBarEditing;

    /// <summary>当前页面是否已加入书签（驱动工具栏星标状态）。</summary>
    [ObservableProperty]
    private bool _isActiveTabBookmarked;

    /// <summary>窗口标题（跟随激活标签；无痕窗口带前缀以示区分）。</summary>
    public string WindowTitle
    {
        get
        {
            var title = ActiveTab is null ? "ScBrowser" : $"{ActiveTab.Title} — ScBrowser";
            return IsIncognito ? "无痕：" + title : title;
        }
    }

    /// <summary>主页地址（取自设置）。</summary>
    public string HomePageUrl => _settings.Current.HomePage;

    /// <summary>工具栏上的一个扩展按钮。</summary>
    public sealed record ExtensionButton(
        string Id,
        string Name,
        System.Windows.Media.ImageSource? Icon,
        string? PopupPath,
        string? OptionsPath)
    {
        /// <summary>弹窗地址（<c>chrome-extension://</c>）；没有弹窗时为 <c>null</c>。</summary>
        public string? PopupUrl => string.IsNullOrEmpty(PopupPath) ? null : $"chrome-extension://{Id}/{PopupPath}";

        /// <summary>选项页地址；没有选项页时为 <c>null</c>。</summary>
        public string? OptionsUrl => string.IsNullOrEmpty(OptionsPath) ? null : $"chrome-extension://{Id}/{OptionsPath}";
    }

    /// <summary>下拉候选的版本号：连续输入时旧的异步查询结果必须作废。</summary>
    private int _suggestionVersion;

    /// <summary>
    /// 按输入内容重算地址栏下拉（本地历史 + 「使用 XX 搜索」行）。
    /// 历史查询在后台线程执行；每次输入都会递增版本号，旧结果直接丢弃。
    /// </summary>
    public async Task UpdateSuggestionsAsync(string? query)
    {
        var text = query ?? string.Empty;

        // 「↓ 选中候选后回填地址」同样会走到这里（输入框文本变化）。
        // 那种情况下新文本正好等于当前高亮项的地址，此时必须保持列表与高亮不动——
        // 否则会形成「回填 → 重建列表 → 清空高亮」的回路，表现为「↓ 只能按一次」。
        if (SelectedSuggestion is { } current
            && string.Equals(current.Url, text, StringComparison.Ordinal))
        {
            return;
        }

        var version = ++_suggestionVersion;

        // 历史查询交给 SQL 过滤（url/title LIKE），这里多取一些供排序挑选。
        var history = await _history.QueryAsync(
            string.IsNullOrWhiteSpace(text) ? null : text,
            OmniboxSuggestions.MaxItems * 4).ConfigureAwait(true);

        if (version != _suggestionVersion)
        {
            return;
        }

        Suggestions.Clear();
        foreach (var item in OmniboxSuggestions.Build(text, history, _settings.Current.SearchTemplate))
        {
            Suggestions.Add(item);
        }

        SetSelectedSuggestion(-1);
    }

    /// <summary>上下键移动高亮；同时把地址栏文本换成该项地址（Chrome 的行为）。</summary>
    public void MoveSuggestionSelection(int delta)
    {
        if (Suggestions.Count == 0)
        {
            return;
        }

        var next = _selectedSuggestion + delta;

        // 从「未选中」按上键 → 落到最后一项；按下键 → 落到第一项。
        if (_selectedSuggestion < 0)
        {
            next = delta > 0 ? 0 : Suggestions.Count - 1;
        }

        if (next < 0 || next >= Suggestions.Count)
        {
            SetSelectedSuggestion(-1);
            AddressBarText = ActiveTab?.DisplayUrl ?? string.Empty;
            IsAddressBarEditing = false;
            return;
        }

        SetSelectedSuggestion(next);
        AddressBarText = Suggestions[next].Url;
        // 让「地址栏跟随页面地址」的逻辑别把候选文本冲掉。
        IsAddressBarEditing = true;
    }

    /// <summary>清空下拉（导航或失焦时）。</summary>
    public void ClearSuggestions()
    {
        Suggestions.Clear();
        SetSelectedSuggestion(-1);
    }

    /// <summary>
    /// 回车：有高亮候选就打开它，否则按地址栏内容照常导航（地址/搜索词判定在
    /// <see cref="BrowserTab.NavigateFromAddressBar"/> 里）。
    /// </summary>
    public void NavigateOrCommitSuggestion()
    {
        if (SelectedSuggestion is { } item)
        {
            NavigateToSuggestion(item);
            return;
        }

        GoCommand.Execute(null);
    }

    /// <summary>打开某一项候选（回车或鼠标点击）。</summary>
    public void NavigateToSuggestion(SuggestionItem item)
    {
        IsAddressBarEditing = false;
        AddressBarText = item.Url;
        ActiveTab?.NavigateFromAddressBar(item.Url);
        ClearSuggestions();
    }

    private void SetSelectedSuggestion(int index)
    {
        if (_selectedSuggestion >= 0 && _selectedSuggestion < Suggestions.Count)
        {
            Suggestions[_selectedSuggestion].IsSelected = false;
        }

        _selectedSuggestion = index;

        if (index >= 0 && index < Suggestions.Count)
        {
            Suggestions[index].IsSelected = true;
        }
    }

    // --------------------------------------------------------------------- //
    // 标签页命令
    // --------------------------------------------------------------------- //

    /// <summary>
    /// 用户主动开了新标签（Ctrl+T / 菜单 / 工具栏 + 按钮）——外壳据此把焦点交给地址栏。
    /// 非主动创建（target=_blank、中间点击链接等）不走 <see cref="NewTabAsync"/>，不会触发。
    /// </summary>
    public event EventHandler? NewTabOpened;

    [RelayCommand]
    private async Task NewTabAsync()
    {
        await _tabs.CreateAsync(InternalPageRegistry.NewTabUrl, activate: true).ConfigureAwait(true);
        NewTabOpened?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ActivateTab(BrowserTab? tab)
    {
        if (tab is not null)
        {
            _tabs.Activate(tab);
        }
    }

    [RelayCommand]
    private void CloseTab(BrowserTab? tab) => _tabs.Close(tab ?? ActiveTab!);

    /// <summary>重开最近关闭的标签页（Ctrl+Shift+T）。</summary>
    [RelayCommand]
    private async Task ReopenClosedTabAsync()
    {
        if (await _tabs.ReopenLastClosedAsync().ConfigureAwait(true) is null)
        {
            // 没有可还原的记录时退回「开新标签」——与 Chrome 在空栈时的观感一致：按了总有反应。
            await NewTabAsync().ConfigureAwait(true);
        }
    }

    /// <summary>在该标签右侧新增标签页（标签右键菜单）。</summary>
    [RelayCommand]
    private Task NewTabToRightAsync(BrowserTab? tab)
    {
        if (tab is null || !Tabs.Contains(tab))
        {
            return NewTabAsync();
        }

        return _tabs.CreateAsync(InternalPageRegistry.NewTabUrl, activate: true, insertAt: Tabs.IndexOf(tab) + 1);
    }

    /// <summary>重新加载指定标签页（标签右键菜单 / 错误条按钮）。引擎丢失时重建。</summary>
    [RelayCommand]
    private void ReloadTab(BrowserTab? tab) => _tabs.ReloadTab(tab ?? ActiveTab);

    /// <summary>静音 / 取消静音指定标签页。</summary>
    [RelayCommand]
    private void ToggleMute(BrowserTab? tab) => (tab ?? ActiveTab)?.ToggleMute();

    /// <summary>
    /// 在右侧新建当前页面的拷贝页（标签右键菜单的「复制」）。
    /// 与 Chrome 的「复制标签页」同义：地址照搬，但页面状态是新的。
    /// </summary>
    [RelayCommand]
    private Task DuplicateTabAsync(BrowserTab? tab)
    {
        if (tab is null || !Tabs.Contains(tab))
        {
            return Task.CompletedTask;
        }

        var url = string.IsNullOrWhiteSpace(tab.DisplayUrl) ? InternalPageRegistry.NewTabUrl : tab.DisplayUrl;
        return _tabs.CreateAsync(url, activate: true, insertAt: Tabs.IndexOf(tab) + 1);
    }

    /// <summary>关闭除该标签外的其它标签（标签右键菜单）。</summary>
    [RelayCommand]
    private void CloseOtherTabs(BrowserTab? tab)
    {
        if (tab is null)
        {
            return;
        }

        foreach (var other in Tabs.Where(t => !ReferenceEquals(t, tab)).ToList())
        {
            _tabs.Close(other);
        }

        _tabs.Activate(tab);
    }

    /// <summary>关闭该标签右侧的所有标签（标签右键菜单）。</summary>
    [RelayCommand]
    private void CloseTabsToRight(BrowserTab? tab)
    {
        if (tab is null)
        {
            return;
        }

        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        foreach (var other in Tabs.Skip(index + 1).ToList())
        {
            _tabs.Close(other);
        }
    }

    [RelayCommand]
    private Task ReopenInNewTabAsync(string? url)
    {
        var target = string.IsNullOrWhiteSpace(url) ? InternalPageRegistry.NewTabUrl : url;
        return _tabs.CreateAsync(target, activate: true);
    }

    // --------------------------------------------------------------------- //
    // 导航命令
    // --------------------------------------------------------------------- //

    [RelayCommand]
    private void Go()
    {
        if (ActiveTab is null)
        {
            return;
        }

        ActiveTab.NavigateFromAddressBar(AddressBarText);
        IsAddressBarEditing = false;
    }

    [RelayCommand]
    private void Back() => ActiveTab?.GoBack();

    [RelayCommand]
    private void Forward() => ActiveTab?.GoForward();

    /// <summary>刷新；若正在加载则等价于「停止」（与刷新按钮的双态一致）。引擎丢失时重建。</summary>
    [RelayCommand]
    private void Reload() => _tabs.ReloadTab(ActiveTab);

    [RelayCommand]
    private void Stop() => ActiveTab?.Stop();

    [RelayCommand]
    private void Home() => ActiveTab?.Navigate(HomePageUrl);

    // --------------------------------------------------------------------- //
    // 书签
    // --------------------------------------------------------------------- //

    /// <summary>书签栏数据：根目录（即「书签栏」）下的书签与文件夹，顺序按库里的 sort_order。</summary>
    public ObservableCollection<BookmarkEntry> BarBookmarks { get; } = [];

    /// <summary>书签栏是否可见 = 设置「始终显示」或当前是新标签页（Chrome 默认行为）。</summary>
    [ObservableProperty]
    private bool _isBookmarksBarVisible;

    /// <summary>当前页能否收藏（内部页面与空地址不能，星标按钮据此置灰）。</summary>
    [ObservableProperty]
    private bool _canBookmarkActiveTab;

    /// <summary>全部书签的缓存（书签栏/星标菜单用；任何变更时整批刷新）。</summary>
    private IReadOnlyList<BookmarkEntry> _allBookmarks = [];

    /// <summary>星标菜单用的文件夹列表（平铺，含「书签栏」根）。</summary>
    public IReadOnlyList<BookmarkEntry> BookmarkFolders =>
        _allBookmarks.Where(e => e.IsFolder).OrderBy(e => e.SortOrder).ToList();

    /// <summary>全部书签的缓存（书签栏右键菜单递归用）。</summary>
    public IReadOnlyList<BookmarkEntry> AllBookmarks => _allBookmarks;

    /// <summary>书签栏文件夹菜单里的「打开文件夹内全部书签」。</summary>
    public async Task OpenFolderAllAsync(long folderId)
    {
        var urls = await _bookmarks.GetFolderUrlsAsync(folderId).ConfigureAwait(true);
        var first = true;
        foreach (var url in urls)
        {
            await _tabs.CreateAsync(url, activate: first).ConfigureAwait(true);
            first = false;
        }
    }

    /// <summary>当前页对应的书签节点（未收藏则为 <c>null</c>）。</summary>
    public BookmarkEntry? BookmarkOfActiveTab
    {
        get
        {
            var url = ActiveTab?.DisplayUrl;
            return string.IsNullOrWhiteSpace(url)
                ? null
                : _allBookmarks.FirstOrDefault(
                    e => !e.IsFolder && string.Equals(e.Url, url, StringComparison.Ordinal));
        }
    }

    /// <summary>拉全量书签并刷新书签栏、可见性与星标状态（后台线程读库）。</summary>
    public async Task RefreshBookmarksAsync()
    {
        _allBookmarks = await _bookmarks.GetAllAsync().ConfigureAwait(true);

        BarBookmarks.Clear();
        foreach (var entry in _allBookmarks.Where(e => e.ParentId == 0))
        {
            BarBookmarks.Add(entry);
        }

        UpdateBookmarksBarVisibility();
        RefreshBookmarkState();
    }

    /// <summary>Ctrl+Shift+B：切换书签栏「始终显示」并落盘（Chrome 同款快捷键）。</summary>
    public void ToggleBookmarksBar()
    {
        _settings.Update(s => s.ShowBookmarksBar = !s.ShowBookmarksBar);
        UpdateBookmarksBarVisibility();
    }

    public void UpdateBookmarksBarVisibility()
    {
        var onNewTab = string.Equals(
            ActiveTab?.DisplayUrl,
            InternalPageRegistry.NewTabUrl,
            StringComparison.OrdinalIgnoreCase);
        IsBookmarksBarVisible = _settings.Current.ShowBookmarksBar || onNewTab;
    }

    /// <summary>星标菜单「完成」：新增书签（可指定文件夹）。</summary>
    public Task AddBookmarkAsync(string url, string title, long parentId) =>
        _bookmarks.AddAsync(url, title, parentId);

    /// <summary>书签栏右键菜单「新建文件夹」。</summary>
    public Task AddFolderAsync(string title, long parentId) =>
        _bookmarks.AddFolderAsync(title, parentId);

    /// <summary>星标菜单「完成」：编辑已有书签的名称/地址并移动文件夹。</summary>
    public async Task EditBookmarkAsync(long id, string title, string url, long parentId)
    {
        await _bookmarks.EditAsync(id, title, url).ConfigureAwait(true);
        await _bookmarks.MoveAsync(id, parentId).ConfigureAwait(true);
    }

    /// <summary>星标菜单「移除」：按 id 删除书签。</summary>
    public Task RemoveBookmarkAsync(long id) => _bookmarks.RemoveByIdAsync(id);

    /// <summary>清除浏览数据对话框用：按范围（null = 全部）清除历史。</summary>
    public Task ClearHistoryAsync(DateTimeOffset? since) =>
        since is { } value ? _history.ClearSinceAsync(value) : _history.ClearAsync();

    /// <summary>当前标签的 profile（清除浏览数据对话框用；引擎未就绪时为 <c>null</c>）。</summary>
    public Microsoft.Web.WebView2.Core.CoreWebView2Profile? ActiveProfile => ActiveTab?.Core?.Profile;

    // --------------------------------------------------------------------- //
    // 内部页面快捷入口
    //
    // 一律**开新标签页**而不是覆盖当前页——与 Chrome 的 Ctrl+J / Ctrl+H / 菜单项一致：
    // 用户按快捷键的意图是「顺手看一眼」，把正在读的页面顶掉是很讨厌的行为。
    // --------------------------------------------------------------------- //

    [RelayCommand]
    private Task OpenHistoryAsync() => OpenInternalPageAsync("browser://history");

    [RelayCommand]
    private Task OpenBookmarksAsync() => OpenInternalPageAsync("browser://bookmarks");

    [RelayCommand]
    private Task OpenSettingsAsync() => OpenInternalPageAsync("browser://settings");

    [RelayCommand]
    private Task OpenExtensionsAsync() => OpenInternalPageAsync("browser://extensions");

    [RelayCommand]
    private Task OpenDownloadsAsync() => OpenInternalPageAsync("browser://downloads");

    /// <summary>打开一个内部页面；已开着的同一个内部页面直接激活，不再堆叠重复标签。</summary>
    private Task OpenInternalPageAsync(string url)
    {
        var existing = _tabs.Tabs.FirstOrDefault(
            t => string.Equals(t.DisplayUrl, url, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            _tabs.Activate(existing);
            return Task.CompletedTask;
        }

        return _tabs.CreateAsync(url, activate: true);
    }

    // --------------------------------------------------------------------- //

    /// <summary>
    /// 启动时建立初始标签页。传入 <paramref name="urls"/> 则用于会话恢复。
    /// </summary>
    public async Task StartAsync(
        IReadOnlyList<string>? urls = null,
        int activeIndex = 0,
        IReadOnlyList<SessionTabGroup?>? groups = null,
        IReadOnlyList<SessionTabSplit?>? splits = null)
    {
        if (urls is null || urls.Count == 0)
        {
            await _tabs.CreateAsync(HomePageUrl, activate: true);
            return;
        }

        // 会话惰性恢复：只有激活的那个标签立刻创建引擎，其余标签先只持有地址，
        // 等用户点开时再加载（标签多时启动快得多，内存也不被 N 个 WebView2 占着）。
        activeIndex = Math.Clamp(activeIndex, 0, urls.Count - 1);
        BrowserTab? toActivate = null;
        for (var i = 0; i < urls.Count; i++)
        {
            var isActive = i == activeIndex;
            var tab = await _tabs.CreateAsync(urls[i], activate: false, deferLoad: !isActive);

            if (groups is not null && i < groups.Count && groups[i] is { } group)
            {
                tab.GroupName = group.Name;
                tab.GroupColor = group.Color;
            }

            if (isActive)
            {
                toActivate = tab;
            }
        }

        // 恢复拆分视图：按 Split Id 把两个标签配成一对（保存时同一对共享 Id/方向/比例）。
        if (splits is not null && splits.Count > 0)
        {
            var bySplit = new Dictionary<string, (List<BrowserTab> Tabs, SessionTabSplit Info)>(StringComparer.Ordinal);
            for (var i = 0; i < _tabs.Tabs.Count && i < splits.Count; i++)
            {
                if (splits[i] is not { } split)
                {
                    continue;
                }

                if (!bySplit.TryGetValue(split.Id, out var entry))
                {
                    entry = ([], split);
                    bySplit[split.Id] = entry;
                }

                entry.Tabs.Add(_tabs.Tabs[i]);
            }

            foreach (var (_, (members, info)) in bySplit)
            {
                if (members.Count == 2)
                {
                    _tabs.RestoreSplit(
                        members[0],
                        members[1],
                        SplitViews.ParseLayout(info.Layout),
                        info.Ratio);
                }
            }
        }

        _tabs.Activate(toActivate ?? _tabs.Tabs[0]);
    }

    /// <summary>
    /// 激活标签变化：转移 PropertyChanged 订阅，并刷新地址栏、标题与书签状态。
    /// 方法名刻意不叫 OnActiveTabChanged——那是 MVVM 源生成器为
    /// [ObservableProperty] _activeTab 生成的部分方法钩子，重名会冲突。
    /// </summary>
    private void HandleActiveTabChanged(BrowserTab? tab)
    {
        if (ActiveTab is not null)
        {
            ActiveTab.PropertyChanged -= OnActiveTabPropertyChanged;
        }

        ActiveTab = tab;

        if (ActiveTab is not null)
        {
            ActiveTab.PropertyChanged += OnActiveTabPropertyChanged;
        }

        OnPropertyChanged(nameof(WindowTitle));
        SyncAddressBarFromActiveTab();
        RefreshBookmarkState();
    }

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowserTab.DisplayUrl):
                SyncAddressBarFromActiveTab();
                RefreshBookmarkState();
                break;
            case nameof(BrowserTab.Title):
                OnPropertyChanged(nameof(WindowTitle));
                break;
            default:
                break;
        }
    }

    /// <summary>把激活标签的展示地址写回地址栏；用户正在编辑时不打扰。</summary>
    private void SyncAddressBarFromActiveTab()
    {
        if (IsAddressBarEditing)
        {
            return;
        }

        AddressBarText = ActiveTab?.DisplayUrl ?? string.Empty;
    }

    private void RefreshBookmarkState()
    {
        var url = ActiveTab?.DisplayUrl;
        CanBookmarkActiveTab = !string.IsNullOrWhiteSpace(url) && !InternalPageRegistry.IsInternalPage(url);
        UpdateBookmarksBarVisibility();

        if (string.IsNullOrWhiteSpace(url) || InternalPageRegistry.IsInternalPage(url))
        {
            IsActiveTabBookmarked = false;
            return;
        }

        _ = RefreshBookmarkStateAsync(url);
    }

    private async Task RefreshBookmarkStateAsync(string url)
    {
        var exists = await _bookmarks.ExistsAsync(url).ConfigureAwait(true);

        // 查询期间切了标签就别再写回状态。
        if (string.Equals(ActiveTab?.DisplayUrl, url, StringComparison.Ordinal))
        {
            IsActiveTabBookmarked = exists;
        }
    }
}
