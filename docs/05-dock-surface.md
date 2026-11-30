# 05 Dock 主窗口与输入

`RegisterDockSurface` 将正式 WPF Dock 接入应用启动、托盘「重新显示」和单实例唤回。首版 Dock 为当前屏边居中的单排图标。左右边采用单列。超出工作区时可用滚轮浏览，同一时间只出现一排图标。空 Dock 显示设置入口，非空 Dock 继续通过托盘打开设置。

主窗口启用 `WS_EX_NOACTIVATE`，并作为 Explorer 桌面图标宿主的原生子窗口。普通应用覆盖 Dock 与面板。托盘重新显示和项目热键保留桌面层及当前前台窗口。Dock 的标签、提示与文件夹面板共用该层。宿主缺失时先隐藏，需要重建的 Dock 窗口由桌面检测器恢复，检测间隔 850 毫秒。 [Win32 窗口父级](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setparent)

Dock 通过当前窗口 DPI 将 DIP 转成物理像素定位。Windows 任务栏的保留区取自当前显示器工作区，偏好允许切回整个显示区。DPI 和显示设置变化会重新定位。配置里的显示器暂不可用时使用主屏。普通窗口遮挡和全屏回避各自生效。自动隐藏时由屏边 3 DIP 感应条唤回，Dock 内外与面板共享离开宽限。 [Win32 窗口事件](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook)

悬停放大按指针在固定槽位之间的连续位置计算。可见按钮跟随图标位移，保持相邻间距，面板锚点仍取固定槽位和 Dock 外框。点击的抬升动画会自动回落，减少动画会关闭图标位移和放大。配置预览、保存和撤销直接驱动窗口。图标按动画达到的最大物理大小加载，代次失效后丢弃。真实程序启动请求保留项目的 `.lnk` 或 `.url` 源路径，每次点击派发一项，错误在 Dock 附近给出提示。若出现新面板或系统菜单，则通过托盘反馈迟到的错误。 [WPF 系统强调色](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/whats-new/net90)

## 状态和接线

| 当前状态与输入 | 结果 |
| --- | --- |
| 关闭，指针在顶层文件夹稳定停留 | 按行为配置等待，默认 350 ms 后以 `Preview` 打开。离开当前按钮即取消等待。唤出本身不改变前台窗。 |
| `Preview`，点击同一根目录 | 以同一代次向 06 发 `Held`，复用目录和页面状态。 |
| `Preview`，06 内部点击或键盘交互 | 06 同代回报 `FolderPanelState.Activity = Held`。05 立即停止离开关闭计时。 |
| `Preview`，指针离开 Dock | 默认计时 300 ms。鼠标进入面板或返回 Dock 时取消，过渡间隙保留面板。 |
| `Held`，指针经过另一个顶层目录 | 保持当前面板。明确点击其他目录时关闭旧代并以新代打开。 |
| `Held`，再次点击同一根目录 | 关当前代面板。06 负责面板外焦点和输入关闭。 |
| `IsMenuOpen` | 该代菜单借用输入期间取消 Dock 离开/悬停计时，暂缓切换和隐藏。06 退出菜单后回报新状态并负责恢复源项焦点。 |

06 通过 `DockFolderRequest` 得到固定项、物理屏幕 `DockAnchor.Bounds`、Dock 贴边、打开原因、代次和 `OwnerHwnd`。滚动和重新定位时按同代调用 `UpdateAnchor`。若锚点滚出视口则关闭当前面板。07 通过 `ConfigurationSession.EffectiveChanged` 发布配置预览，无须直接控制 Dock。系统热键由 07 接入。

## 构建和验证

```powershell
dotnet build .\QingzhouDock.slnx -c Release -m:1 -p:UseSharedCompilation=false
dotnet run --project .\src\QingzhouDock -c Release --no-build
dotnet run --project .\tests\DockSurfaceChecks -c Release -- --check
dotnet run --project .\tests\DockSurfaceChecks -c Release -- --desktop-occlusion
```

05 检查运行同一个 WPF Dock 窗口。菜单冻结使用可控的 06 替身，正式系统菜单能力见 [01 实测](design/01-shell-menu-evidence.md)。`--integration <样本根目录> <证据输出目录>` 可接项目注册的实际 04／06 服务，样本根需要 `Tool` 和 `Temp` 两个子目录和虚构内容，证据目录建议放在被 Git 忽略的 `local/`。

实际 Windows 11 Pro 26H2 构建 `26300.9974`、.NET SDK `10.0.203`。Release 构建 0 警告、0 错误。21 项 05 检查通过。几何覆盖 96/144 DPI、不同方向、负屏幕坐标、工作区和全屏边界。WPF 覆盖工厂起窗、保持原前台、锚点、点击切换、菜单冻结和恢复、同代提升、快速重复派发、实时配置修改及恢复、托盘等价重新显示。检查的路由点击在测试进程内触发。

05→04／06 的 9 项集成检查通过。实际目录服务返回的合成条目可见，预览保持原前台，点击同项提升同一代次并保持已读内容，点击另一目录增代并显示正确的目录，面板内点击筛选后保持父面板。`local/dock05-evidence/` 内留有 `dock.png`、`folder-preview.png`、`folder-held.png`，由真实 WPF 窗口进程内渲染，含实际 Shell 图标和内容。

`--desktop-occlusion` 已在 Windows 11 26H2 上验证实际 Explorer 桌面父级、两扇普通窗口对 Dock 和面板的原生遮挡、非顶层窗口枚举、托盘等价重显、重复文件夹热键留下原前台、隐藏与恢复，以及测试 Dock HWND 销毁后的重建。测试只操作自己的临时窗口。

预览版 2 针对使用新版桌面合成方式的 Explorer 增加了兼容路径。Dock 和文件夹面板放在 Explorer 桌面层正上方，保持非置顶工具窗口样式，普通窗口可在上方遮挡。新增的 `--desktop-shell-pixels` 使用 Explorer 的最小化与复原操作读取屏幕像素。实测桌面露出时 Dock 的颜色与鼠标命中均正确，普通窗口恢复后两者均被遮挡。`--desktop-occlusion` 另验证普通窗口可分别遮挡 Dock 和文件夹面板。实体 150% 缩放、第二显示器拔插、独立全屏应用、Explorer 重启、资源管理器真实拖放和托盘实际点击待复测。
