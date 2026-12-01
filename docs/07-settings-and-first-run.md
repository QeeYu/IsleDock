# 07 设置与首次使用

## 操作入口

- 首次启动显示透明 Dock。可直接拖入文件或目录，或从托盘打开设置。设置关闭或撤销时回到已保存配置，保存失败保留当前编辑以便重试。
- 「Dock 外观」可即时预览图标尺寸、间距、放大比例、背景不透明度和明暗主题。新配置默认 Dock 图标 36 DIP、背景全透明。背景透明度调整保留图标和命中区，高对比模式使用系统窗口颜色。
- 「位置与显示」集中显示器、停靠位置、位置锁定和显示规则。「文件夹面板」单独设置清单图标、间距、面板距离、悬停预览与离开后的关闭延迟。
- 「操作与快捷键」可设置另开窗口手势、减少动画与唤出 Dock 的快捷键。全局快捷键在应用启动时由 `RegisterHotKey` 注册，保存新设置时按项目显示冲突并可换键或清除。
- 「固定项目」可拖入、排序、改名、修正源路径、更换图标，以及为单项设置图标大小。解除固定只改变 Dock 配置。文件夹可切换自动、网格、列表或直接打开资源管理器。
- 「启动与备份」集中登录启动和配置恢复。登录启动只在明确切换或修正路径并保存时写入当前用户的 `Run` 项，界面回读真实注册状态。使用 `QINGZHOU_DOCK_PROFILE_DIRECTORY` 的隔离配置关闭登录启动写入。

设置页参考 Windows 11 的 Segoe UI Variable、4 DIP 控件圆角、8 DIP 容器圆角和内容间距。项目选中行使用低对比背景与强调色指示条，键盘焦点使用独立边框。项目组、顺序和来源信息有明确的视觉层级。 [Windows 几何](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/geometry) · [Windows 字体](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/typography) · [Windows 布局间距](https://learn.microsoft.com/en-us/windows/apps/design/layout/alignment-margin-padding)

## 构建和验证

```powershell
dotnet build .\src\QingzhouDock -c Release -m:1 -p:UseSharedCompilation=false
dotnet run --project .\tests\SettingsChecks -c Release -- .\local\settings-checks
dotnet run --project .\tests\ConfigurationChecks -c Release -- --smoke-app .\src\QingzhouDock\bin\Release\net10.0-windows\QingzhouDock.exe
```

Windows 11 Pro 26H2 `26300.9974`、.NET SDK `10.0.203`。设置检查覆盖空白添加、排序、解除固定、两套主题下的真实项目图标渲染、两种图标大小、0% 不透明度和间距的暂存及撤销、存盘重读、备份还原和保存失败。`ConfigurationChecks --smoke-app` 使用独立配置验证正式主程序的首次设置和保存、关闭设置不退出、重复实例退出以及恢复页面和修复保存。

Windows 原生热键注册在受限测试会话返回错误 5。冲突、启动时注册和清除顺序用隔离注册器检查，自家窗口的 `WM_HOTKEY` 分发已实际检查。登录启动使用内存替身验证读取、更新和写盘失败的回滚。实测未修改当前用户的登录启动注册表，也未占用已有系统组合。 [RegisterHotKey](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey) · [Windows 登录 Run 项](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys)

`local/settings-checks/` 中的每次检查保存实际 WPF 渲染图。`02-items-light.png` 和 `02-items-dark.png` 对照项目布局，另有首启、外观与常规设置，图中均为合成数据。
