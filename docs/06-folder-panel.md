# 06 · 文件夹面板

轻舟 Dock 0.1.0 的文件夹面板由 `src/QingzhouDock/FolderPanel` 实现。正常入口由 `AppModules.CreateFolderPanel` 注册，目录、图标、启动和菜单分别使用 04 的生产服务。顶层项选择“在资源管理器中打开”时，由 05 直接走统一启动入口。

## 交互

- 从 Dock 悬停进入临时预览。点击 Dock 上的同一目录或在面板内点击后切换为保持，继续使用同一读取会话。指针进入面板仅保持预览，不切换键盘前台。05 按面板回传的 `Activity`、`IsPointerInside` 和 `IsMenuOpen` 控制悬停收起与顶层切换。
- 应用目录用等宽图标格及两行名称，文档目录用列表。自动布局对当前层完成排序后应用，在本级保持稳定。文件全名可通过辅助技术读取。第一层子文件夹可在旁边展开，父面板保留位置和滚动。点击父面板空白处或再次点击已展开的文件夹会收起下级。切换同级文件夹会复用子面板，更深的目录在子面板内进退。点击整组清单外部会收起各层。
- 使用方向键、Page Up/Down、Home/End 选项。键入名称可直接筛选，Ctrl+F 聚焦筛选框。Enter、单击启动并立即收起，Ctrl+Enter、Ctrl+单击启动后保留。无权限、失效或空目录有各自状态，工具栏提供“在资源管理器中打开”。
- 左箭头按钮、Alt+左和鼠标后退键返回上级。深层目录的标题可以打开面板内的上级路径列表。返回恢复筛选、选中项及滚动锚点。从 Dock 重开回到根目录。Windows 报告目录别名指向祖先时直接回到来源层并给出提示。
- 右击、Shift+F10、菜单键使用实际源文件的标识与物理坐标。当前生产 Shell 宿主返回现代菜单不可用时，面板提供内联菜单，操作使用 Windows Shell 的打开、剪切、复制、仅回收及属性入口。`.lnk` 文件的文件操作作用于源快捷方式。Esc 依次退出菜单、清筛选、回上级和关闭根面板。

面板尺寸按显示器物理工作区及 DPI 换算，使用 8 DIP 边距。子面板优先在空间较多的一侧展开，横向空间过窄时在当前窗口内进入子目录。普通控件使用 4 DIP 圆角，面板和内联浮层使用 8 DIP。空的搜索框在小目录默认收起，可点击搜索图标、按 Ctrl+F 或直接键入唤出。

面板图标单独使用 `FolderPanelIconSize`，默认 32 DIP，可调 12–96 DIP。`FolderPanelIconSpacing` 独立控制槽位的间距，默认 8 DIP，可调 0–24 DIP。预览和撤销保留选中项及滚动锚点。悬停预览位于 Explorer 桌面层，普通应用可覆盖。点击同一目录会把原面板切换到前台。从关闭状态打开时，面板从靠近 Dock 的一侧展开，约需 210 毫秒。子面板从靠近父面板的一侧展开，约需 170 毫秒。两种展开均遵循应用和 Windows 的减少动画设置。 [Windows 动画设置](https://learn.microsoft.com/en-us/dotnet/api/system.windows.systemparameters.clientareaanimation?view=windowsdesktop-10.0)

## 读取与集成

05 以 `DockFolderRequest(Item, Anchor, Activity, Generation, OwnerHwnd)` 打开，`DockAnchor` 的矩形使用物理像素。`Open` 可在相同 Dock 代次内把预览转为保持。切换项目及关闭后重用需新代次，`UpdateAnchor` 与 `Close` 只接受当前代次。面板内部用独立读取代次过滤切层及重开后的旧批次，Shell 菜单关闭也按请求代次对应。迟到的启动结果不会关闭新面板。

面板分批读取当前层名称并显示进度。完成名称排序后一次性分配可操作槽位，避免迟到的条目换位。图标回填在原有槽位完成。按可见行及上下各一行预取图标，04 缓存实际 Shell 图标。容器用尽后回收，列表可滚到 10,000 项末尾。名称历史对上级缓存有上限，必要时按保留的筛选和锚点重新读取。

## 可复现命令

在项目根目录运行。样本只使用临时合成文件，Tool 与 Temp 的名字和类型来自 `fixtures/02/directory-samples.json`。

```powershell
dotnet run --project tests/FolderPanelChecks/FolderPanelChecks.csproj -c Release
dotnet run --project tests/FolderPanelChecks/FolderPanelChecks.csproj -c Release -- --demo Tool
dotnet run --project tests/FolderPanelChecks/FolderPanelChecks.csproj -c Release -- --demo Temp
dotnet run --project tests/FolderPanelChecks/FolderPanelChecks.csproj -c Release -- --desktop
dotnet run --project tests/FolderPanelChecks/FolderPanelChecks.csproj -c Release -- --render local/folder06-side-evidence
dotnet run --project tests/FolderPanelChecks/FolderPanelChecks.csproj -c Release -- --file-actions
```

默认探针使用真实 WPF 窗口和 04 生产读目录、图标及启动服务。真实 Shell 打开使用一次性 `.lnk` 启动标记进程核对。`--file-actions` 在合成 `.lnk` 上核对回收及列表刷新，系统剪贴板为空时也核对复制与剪切发布的文件身份。延迟启动与打开中的菜单会话使用测试源检查代次、取消和焦点回退。

## 验证与测量

Windows 11 x64 26H2（26300.9974），.NET SDK 10.0.203，实际工作区 1920 × 1032、100% 缩放。窄屏、贴角与 150% 缩放使用物理矩形的几何断言。首项时延从发起目录请求至首个条目控件可用，枚举完成时间记录终止批次。进程峰值为本轮累计工作集，表格为单次采样。

| 样本 | 首项可用（ms） | 枚举完成（ms） | 滚动前图标请求 | 峰值容器 | 峰值工作集（MiB） |
| --- | ---: | ---: | ---: | ---: | ---: |
| 0 项 | — | 47.7 | 0 | 0 | 118.0 |
| 1 项 | 56.8 | 56.8 | 1 | 1 | 122.9 |
| 2 项 | 64.0 | 64.0 | 2 | 2 | 134.5 |
| 4 项 | 42.5 | 42.5 | 4 | 4 | 136.5 |
| 恰好一屏（30） | 103.7 | 103.7 | 30 | 30 | 145.0 |
| 多一项（31） | 61.6 | 61.6 | 31 | 31 | 146.2 |
| Tool（27） | 122.8 | 122.8 | 27 | 27 | 156.8 |
| 300 项 | 70.3 | 95.0 | 36 | 36 | 158.3 |
| 3,000 项 | 63.1 | 221.2 | 36 | 36 | 162.7 |
| 10,000 项 | 71.5 | 622.2 | 36 | 36 | 162.7 |

Temp 的 15 项自动使用名称列表。恰满屏无滚动条，多一项可滚动，10,000 项末项可视并保持容器上限。1、3、10 层导航、按序退出模拟菜单和筛选、返回原滚动锚点、目录缺失、真实快捷方式启动、慢启动后立刻重开、快速切换旧读取取消及 Ctrl 保留均通过。

实机现代首层菜单、Esc 后真实 Shell 焦点与剪切或回收操作仍受 01 的宿主前置结论约束。真实 150% 显示器与 20 次样本的 P95、窄屏触控手势留待 08 验收。
