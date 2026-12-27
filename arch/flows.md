# 重点链路详解（ARCHITECTURE.md 分册）

> 本文件是 [`../ARCHITECTURE.md`](../ARCHITECTURE.md) 的分册：主文件只留总览、任务作用域路由、
> 文件职责总表与易踩的坑；「高频改动区到底怎么连」这类纵深内容拆到这里，避免主文件变成 token 黑洞。
> 编号沿用主文件（§3.x），交叉引用不会因此失效。

---

## 3. 重点链路详解（高频改动区 / 容易写错的地方）

### 3.1 内部页面消息链路（WebUI ↔ 宿主）

- **需求语义**：内部页面（HTML/JS）要能读写历史、书签、扩展、设置等宿主能力。
- **页面怎么来的**：`browser://<页面>/` 是环境创建时注册的自定义 scheme（`BrowserEnvironmentProvider.CreateAsync`），
  由 `BrowserTab.ServeInternalPages` 拦 `WebResourceRequested`、按 `InternalPageRegistry.ResolveResourcePath`
  从 `Assets/ui/` 读文件回应。页面里的 `../common/x` 会被浏览器规整成 `browser://<页面>/common/x`，所以无需改引用。
- **关键坑**：
  1. 页面不能用 `fetch` 调宿主；必须走 WebView2 消息桥。请求/响应要能配对，否则页面无法 `await` 结果。
  2. **消息桥对所有网页开放**（WebView2 给每个顶层文档都注入 `chrome.webview`），所以宿主必须按来源鉴权，
     见下方第 2 步；网页也不得自行跳到 `browser://`（`BrowserTab.ShouldBlockInternalNavigation`）。
- **正确实现**：
  1. 页面 `sc.send(type, payload)` → `window.chrome.webview.postMessage({type, requestId, payload})`
  2. 宿主 `TabManager.WebMessageReceived` → `WebMessageRouter.HandleAsync`：
     `args.Source` 不是内部页面 → 丢弃不回执；是内部页面但不在白名单（`InternalPageRegistry.IsMessageAllowed`）→ 回错误
  3. 通过鉴权 → `DispatchAsync` → `WebMessageRouter.Reply` 回 `{type:"response", requestId, ok, result|error}`
  4. 页面侧按 `requestId` 配对 resolve/reject（含 15s 超时兜底）
- **调用链**：`Assets/ui/*.js` → `browser-api.js` → WebView2 bridge → `TabManager.WebMessageReceived`
  → `WebMessageRouter.HandleAsync`（鉴权）→ `DispatchAsync` → `Storage/*` 或 `Services/*`

### 3.2 扩展加载与运行

- **需求语义**：能加载解包扩展与 `.crx`，启停/卸载，且在页面上真正生效。
- **关键坑**（三条，缺一不可）：
  1. `CoreWebView2EnvironmentOptions.AreBrowserExtensionsEnabled` 必须为 `true`，
     否则 `AddBrowserExtensionAsync` 返回 `ERROR_NOT_SUPPORTED`。**此选项只在环境创建期生效，改动需重启**。
  2. 扩展按 **profile** 维度管理，而 profile 只能从已初始化的 `CoreWebView2` 上取
     → 因此要求至少有一个标签页已就绪（见 `TabManager.Profile`）。
  3. 扩展内容**不会**被复制到用户数据目录；安装后改动扩展目录内的文件会导致它被自动卸载。
- **正确实现**：`ExtensionService.InstallFromFolderAsync`（目录）/ `InstallFromCrxAsync`（先 `CrxPackage.ExtractTo` 再走目录安装）
- **调用链**：`Assets/ui/extensions/extensions.js` → `WebMessageRouter` `extensions.*`
  → `ExtensionService` → `CoreWebView2Profile.AddBrowserExtensionAsync`

### 3.3 键盘快捷键在网页聚焦时仍然生效

- **需求语义**：焦点在网页里时，Ctrl+T / Ctrl+W / F5 等仍应由外壳处理。
- **关键坑**：WebView2 是基于 HWND 的控件，键盘事件本不会回到 WPF 输入系统；
  且若 `AreBrowserAcceleratorKeysEnabled` 为 `true`，WebView2 会先把这些键当浏览器快捷键吃掉。
- **正确实现**：`BrowserTab.ConfigureSettings` 关闭 `AreBrowserAcceleratorKeysEnabled`；
  WPF 版 WebView2 内部会把 `CoreWebView2Controller.AcceleratorKeyPressed` 转发成
  WPF 的 `PreviewKeyDown` / `KeyDown` 重新抛出，因此**只需在 `MainWindow.OnPreviewKeyDown` 处理**，无需反射。
- **调用链**：按键 → `CoreWebView2Controller_AcceleratorKeyPressed`（WPF 控件内部）
  → `PreviewKeyDownEvent` → `MainWindow.OnPreviewKeyDown` → `TryHandleShortcut`

### 3.4 主题贯穿：应用主题 → 外壳 → 网页内容

- **需求语义**：设置里选深色，外壳与网页内容都要变深（此前深色只影响外壳颜色与窗口边框）。
- **唯一入口**：`ThemeService.Apply(theme)`——换颜色字典、通知 DWM、并触发 `Applied` 事件。
- **调用链**：
  1. 启动：`App.OnStartup` → `Apply(settings.Theme)`（必须在主窗口显示前，否则会先亮后暗闪一下）。
  2. 运行中：WebUI 设置页 → `settings.update` / `settings.setTheme` → `WebMessageRouter` → `Apply`。
  3. `Applied` →（组合根 `App` 订阅）→ `TabManager.ApplyWebTheme(theme)` → 逐个标签设
     `CoreWebView2.Profile.PreferredColorScheme = WebTheme.Resolve(theme)`。
  4. 新标签：`TabManager.CreateAsync` 在 `InitializeAsync` 之后补设一次（见 §7 的 profile 说明）。
- **为什么订阅放在 `App`**：`ThemeService` 属服务层，不该反向依赖标签层；放在组合根同时保证
  「只要走 `Apply`，网页就一定同步」，将来新增第三个调用点也不会漏。
- **`System` 语义**：映射为 `Auto` 交给 WebView2 跟随系统，而不是在切换那一刻固化成当时的深浅。

### 3.5 多窗口与无痕（一份 vs 共享）

- **按窗口一份**：`TabManager` / `MainViewModel` / `MainWindow`。它们**不注册到 DI 容器**，
  由 `BrowserWindowManager.CreateWindow` 手工 new——容器表达不了「按会话类型构造」，
  而且单例服务若持有某个窗口实例，多窗口下必然出错。
- **全应用共享**：`BrowserEnvironmentProvider`（唯一环境）、`SettingsService`、`ThemeService`、
  三个仓储、`BrowserWindowManager`、`DownloadManager`、`WebMessageRouter`。
- **无痕怎么做的**：仍然是**同一个环境**，只把 `CoreWebView2ControllerOptions.IsInPrivateModeEnabled`
  打开（见 `Browser/BrowserSession.cs`）。**不要**为无痕再开一个环境——那会破坏「单环境」铁律，
  扩展安装态、Cookie 分区也跟着乱。
- **订阅顺序**：`DownloadManager` / `WebMessageRouter` 都订阅
  `BrowserWindowManager.TabManagerCreated`，所以它们**必须在第一个窗口创建之前**构造完毕
  （见 `App.OnStartup` 的注释），否则会漏掉首个窗口的标签页。
- **无痕的边界**：不写历史（`TabManager.RecordHistory` 直接返回）、不保存会话、下载不入库
  （`DownloadManager.OnDownloadStarting` 交给 WebView2 默认提示条）；会话保存只取第一个非无痕窗口。
- **窗口关闭**：`BrowserWindowManager.Forget` 同步摘掉该窗口的 TabManager，
  否则跨窗口服务会一直持有已死的标签。

### 3.6 地址栏下拉（omnibox 建议）

- **为什么是独立顶层窗口**：WebView2 是 HWND 控件，WPF 元素盖不到它上面（airspace），
  下拉要悬在网页上就只能开窗口 —— `Views/AddressBarPopup.xaml`。
- **不抢焦点**：弹出层 `ShowActivated=False`，内容 `Focusable=False`；
  ↑/↓/Enter/Esc 全部由 `MainWindow.HandleSuggestionKeys` 处理，焦点始终留在地址栏。
- **触发规则**（`MainWindow`）：鼠标点进地址栏或 Ctrl+L → 列出最近访问；
  键盘输入（`IsAddressBarEditing` 为真）→ 按输入过滤；
  页面导航完成后回填地址**不弹**（那种文本变化不经过键盘事件）。
- **回路坑**：↓ 选中候选会把地址回填到输入框 → 触发 `TextChanged` → 若照常重建列表，
  高亮会被清掉，表现为「↓ 只能按一次」。解法在 `MainViewModel.UpdateSuggestions`：
  新文本等于当前高亮项地址时直接返回（见 §7）。
- **内容来源**：只查本地历史（`HistoryRepository.Query`）+ 一行「使用 XX 搜索 / 直接打开」
  （`Services/OmniboxSuggestions.cs`，纯函数、可单测）。**不外发输入内容**（没有网络搜索建议）。

### 3.7 标签惰性恢复（状态与引擎分离）

- **为什么**：恢复 N 个标签时若立刻建 N 个 WebView2，启动慢、内存被占满。现在标签是「状态 + 按需引擎」：
  `BrowserTab` 先持有地址/标题/缩放，`View` 为空；被激活时才 `EnsureInitializedAsync` 创建 WebView2。
- **链路**：`MainViewModel.StartAsync`（只有 activeIndex 那个 `deferLoad:false`）
  → `TabManager.CreateAsync(..., deferLoad)`（`SetInitialLocation` 写好状态、`WireTabEvents` 接 tab 级事件）
  → 用户点开标签 → `TabManager.Activate` → `TryEnsureEngineAsync` → `BrowserTab.EnsureInitializedAsync`
  → `EngineAttached`（宿主 `AttachTab` 挂树）→ `EnsureCoreWebView2Async` → 补 `_pendingUrl` 导航 / `_pendingZoom`。
- **注意**：
  1. `View` / `Core` 都可能为 `null`，所有读写它们的地方要空安全；缩放与导航在引擎未就绪时记成待处理。
  2. `TabCreated` 现在在引擎创建**之前**触发（tab 级事件订阅者不受影响）。
  3. 激活时初始化失败不抛到 UI 线程，而是把原因挂到该标签的错误条（`ShowEngineError`）。
  4. 惰性标签不会在启动时导航，因此不会重复写历史。
  5. **引擎就绪 ≠ 可以刷新**：`_core` 在 `EnsureCoreWebView2Async` 返回后就赋值，但首个导航要等
     `EnableSecurityEventsAsync`（DevTools `Security.enable`）之后的初始化收尾才发出。这个窗口里调
     `Reload()` 会被运行时拒绝（`ERROR_INVALID_STATE`，SDK 误报成「控件已释放」）——
     `BrowserTab.Reload` 在 `_pendingUrl != null` 时直接忽略；F5 / Ctrl+R 走
     `TabManager.ReloadTab(tab, stopWhenLoading: false)`（详见 §7）。
- **同一套机制支撑的三个能力**：
  - **引擎退出后重建**：内核进程没了 → `BrowserTab.LoseEngine`（保留状态、丢弃控件）→ 用户点「重新加载」
    或再次激活 → `TryEnsureEngineAsync` 重新创建并回到原地址。
  - **后台休眠**：`TabManager.SuspendIdleTabs` 每分钟检查，30 分钟没被激活且没在放声音的标签
    `TrySuspendAsync`；`Activate` / `Navigate` 会先 `Resume`。
  - **拖出成新窗口**：`TabManager.ReleaseTab`（不写「最近关闭」、不 Dispose）→ `Adopt` 到新窗口。
    标签事件处理器一律经 `tab.Owner` 路由，所以迁移后不会把事件送回旧窗口；
    无痕标签只会迁移到无痕窗口。

### 3.8 输入接管与页内查找（滚轮 / JSON / 虚拟滚动）

- **滚轮为什么必须用低层钩子**：Windows 把 `WM_MOUSEWHEEL` 投递给**焦点窗口**，不是指针下的窗口。
  页面聚焦时焦点在 WebView2（另一个进程的 `Chrome_WidgetWin_1`），WPF 的 `TabScroller` 根本收不到消息
  （系统「悬停非活动窗口时滚动」的默认值也不可靠）。解法：`MainWindow.Tabs.cs` 用 50ms 探针
  （`OnTabWheelProbeTick`）判断指针是否在本窗口标签条上，是则在 `NativeMethods` 装 `WH_MOUSE_LL`
  低层钩子（`TabStripWheelHook`）——它先于任何窗口拿到滚轮，换算成横向滚动后返回 1 吞掉事件。
  **只在悬停期间安装**，避免全局钩子常驻的输入开销。
- **不要改回 MouseEnter/MouseLeave 判悬停**：WPF ToolTip 是独立顶层窗口，指针停在标签上等提示弹出时
  会触发一次假的 `MouseLeave`；按事件摘钩子就会出现「悬停一会儿再滚滚轮没反应」。探针按
  `GetCursorPos` + 标签条几何判断，天然避开。
- **Edge JSON 查看器必须关掉**：`msEdgeJSONViewer`（`edge://jsonviewer/`）用 CodeMirror 虚拟滚动，
  离屏文本不在 DOM 里。页内查找的 `TreeWalker` 只找得到 `<div hidden>` 里的原始 JSON——计数有，
  但高亮和滚动都落在隐藏节点上（用户看到「1/3 但不跳转」）。环境创建参数
  `--disable-features=msEdgeJSONViewer` 让 JSON 退回普通 `<pre>`。
- **JS 兜底查找要按 Range 矩形滚动**：对匹配的父元素 `scrollIntoView` 在 JSON/日志这种
  「整页就是一个大文本节点」的页面里等于没滚（父元素顶部就是文档顶部）。`__scFindScrollToRange`
  用 `range.getBoundingClientRect()` 定位，先滚文档、再逐层修正 `overflow:auto` 祖先；
  `checkVisibility()` 为 false 的隐藏文本不计入匹配。
- **原生 Find 仍优先**：以上只影响旧运行时的 JS 兜底；运行时支持 `ICoreWebView2_28` 后自动走
  原生 `CoreWebView2.Find`，不要为「只留一条实现」删掉兜底（见 ARCHITECTURE §7）。
- **书签菜单关闭要幂等**：`Close()` 过程中的 `Deactivated` 回调若再 `Close()`，会触发 WPF
  `VerifyNotClosing`（「在窗口关闭期间…无法调用 Close」）；所有关闭入口统一走
  `BookmarkMenuWindow.CloseOnce()`。

### 3.9 拆分视图（对齐 Chromium split tabs）

- **模型**：同一拆分的两个标签共享 `BrowserTab.SplitId`；方向与分隔比例存在 `TabManager._splits`
  （`SplitViewState`，纯换算在 `Browser/SplitView.cs`）。**不变量：同一拆分的两个标签恰好两个且相邻**；
  新标签插进中间、普通标签拖进中间、跨窗口迁移都会自动解散（`NormalizeSplits` / `ReleaseTab`）。
- **创建/整理**：右键菜单 `TabMenu_SplitWith` → `TabManager.Split`（把两者挪到一起并加载两侧引擎）；
  当前标签自己触发时先新建一个标签再配对（Chromium `NewSplitTab` 语义）；`SwapIntoSplit` 与新标签
  互换标签条位置、被换出的标签变普通；整理子菜单提供 `Unsplit` / 关闭某一侧（`Close` 前自动解散）/
  `ToggleSplitLayout`（并排 ↔ 堆叠，比例重置 50%）。
- **拖拽**：`TabManager.Move` 对拆分对做整组移动（块起点按拖的是左/右标签换算），
  拖完后 `MainWindow.UpdateDragPosition` 必须重读 `Tabs.IndexOf(_dragTab)`（最终下标不一定等于落点下标）。
- **内容区**：`TabManager.RefreshView` 把 `(active, splitFirst, splitSecond, layout, ratio)` 交给
  `IBrowserTabHost.UpdateContent`。`BrowserContentHost` 用 Grid 两列/两行 + 独立列/行的 `GridSplitter`
  （airspace：分隔条绝不能压到 WebView2 上），`OnSplitterDragCompleted` 把星号列比例写回
  `TabManager.SetSplitRatio`；另一侧 WebView2 的 `GotFocus`（WebView2 WPF 控件由 controller 的 GotFocus
  转发）通知 `MainWindow` 激活该标签。
- **会话**：`SessionSnapshot.Splits` 与 `Urls` 等长（旧文件没有该字段时为 null 兼容）；
  `MainViewModel.StartAsync` 按 Id 配对恢复；若激活标签已在激活态导致 `Activate` 早退，
  `RestoreSplit` 会自行补齐激活对另一侧的引擎。

---
