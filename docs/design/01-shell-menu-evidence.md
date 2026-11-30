# 01 原生菜单实测与交接

**现代菜单发布门槛目前未通过。** 同一专用 `.lnk` 在两种受测宿主路径上都出现经典首层。Windows 操作会话在 Explorer 对照读取前结束。此结论适用于受测路径和系统构建。

## 实测环境

- Windows 11 Pro 26H2 x64，系统构建 `26300.9974`。构建修订号来自系统注册表。实验窗口记录为 `10.0.26300.0`，DPI 为 96，即 100%。Shell 显示中文。150% 和第二台实机待测。
- .NET SDK `10.0.203`。独立 WinForms 实验窗口运行在 STA，使用每监视器 DPI 感知。`dotnet build` 完成，0 警告、0 错误。
- `New-ProbeFixture.ps1` 创建的专用 `.lnk` 指向系统记事本。实验的 Shell 图标格与独立按钮引用同一 `.lnk`，文件动作应绑定源快捷方式。样本与捕获图像保存在 Git 忽略目录。

## 菜单观察

| 路径 | 判定 | 实际画面及输入 |
| --- | --- | --- |
| Explorer 单独打开临时源目录 | 待核对 | 已启动该临时目录窗口。读取项、首层菜单、现代图标条、“显示更多选项”及 Esc 复测尚未完成。会话报 `Computer Use turn ended before the request could continue`。 |
| `IExplorerBrowser::Initialize` → `BrowseToIDList` → 嵌入视图真实右键 | **现代首层失败**，显示 Shell 图标格通过 | Shell 视图显示原始快捷方式图标，`GetCurrentView(IID_IShellView)` 成功。右键后从近指针并因屏幕空间上移的位置出现较高的经典文本菜单，首项“打开”，中间有第三方扩展，底部区域含剪切、删除、属性等。无现代图标条，首层没有“显示更多选项”。Esc 关闭且原快捷方式保持选中，键盘焦点未独立判定。实机画面出现在验证工具回执。 |
| 自定义格 → `SHParseDisplayName`／`SHBindToParent` → `IShellFolder::GetUIObjectOf` 请求 `IContextMenu` → `QueryContextMenu` → `TrackPopupMenuEx` | **现代首层失败**，经典对象菜单与宿主原焦点通过 | 从指针附近出现经典文本菜单，命令包含“打开”、剪切、删除、属性和第三方扩展，没有现代图标条及“显示更多选项”。Esc 关闭，`Button.Focused` 确认回到原格。扩展的具体顺序和数量以本机为准。没有执行扩展命令。 |
| Explorer 风格图标与自定义网格并存 | 部分通过 | 实验窗口中两个视图并排，均可调用各自的经典首层。嵌入左侧由 Shell 布局和处理输入，样本名称超过两行并带列标题。自定义右格可以自行布局；公开对象菜单调用仍得到经典菜单。完整自定义网格、筛选和虚拟化与现代 Shell 菜单的组合待验证。 |

经典对象菜单单次实测从右键处理函数入口到 `WM_ENTERMENULOOP` 为 342.2 ms，到 `WM_INITMENUPOPUP` 为 353.4 ms。后者是弹出菜单初始化消息，并非首帧可操作时间。Esc 后可见退出菜单循环和恢复焦点。尚未测定真实可操作时点、关闭至再次输入的时间、冷/热样本分布或两种 Shell 路径的同口径对照。

自定义经典菜单的实机图存于 `prototypes/ShellMenuProbe/.fixture/evidence/03-custom-legacy.jpg`，已用 Git 验证为忽略项。依验收需求可在本机查看，公开仓库只保留调用代码和描述。

## 文件动作与后续复测

| 核对项 | 本次结果 |
| --- | --- |
| 用临时 `.lnk` 展示带剪切、删除的系统菜单 | 两种宿主均观察到命令。 |
| 截止时文件状态 | 临时 `.lnk` 仍在源目录。未执行删除或移动。 |
| 剪切到 Explorer、桌面，完成后源视图刷新 | 待实测。以专用 Destination、测试快捷方式源目录与桌面上唯一测试名分别比对存在性。 |
| 取消或剪贴板覆盖 | 待实测。验证源项持续存在。 |
| 移至回收站并从回收站恢复 | 待实测。仅操作专用 `.lnk`，界面删除步骤按 computer-use 确认规则执行。还原后核对原路径和目标程序。 |
| 原生菜单与 Esc 对照，慢启动、重复开关和 20 轮性能 | 待实测。按 [复现步骤](../../prototypes/ShellMenuProbe/README.md) 采样。 |

## 接入与选择

- 04 从源身份和菜单结果边界开始，保留公开的 Shell 文件身份与数据对象语义。固定项解除固定、源文件移动及删除分别处理。`IExplorerCommand` 文档说明如何给 Explorer 扩展命令，两个现有探针均无现代首层证据。后续若实现独立验证实验，保留系统构建、菜单实际宿主、视觉证据及操作结果。[Windows Explorer 现代菜单扩展](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/integrate-packaged-app-with-file-explorer)
- 05 继续实现 Dock 定位、唤出、焦点与菜单期间的自动收起冻结。06 继续实现自定义网格、列表和导航状态；接入时用菜单请求与完成事件保持代次、源身份和焦点。07 可用 [Fluent 规范](01-windows-11-fluent.md) 确定设置预览和高对比窗口的视觉。详见 [01 接口](01-shell-menu-contract.md) 与 [交互稿](01-baseline-and-wireframes.md)。
- 在保持现代首层验收的前提下，菜单承载继续标记未决。若用户同意首版调整要求，可选择 Dock 内公开经典菜单，或通过显式入口在 Explorer 定位源文件后由用户右键。前者保持自定义网格手感，后者保留 Explorer 的完整交互并跨窗；这两种方案均需重新约定验收点。
