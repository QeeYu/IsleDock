# 08 独立验收

2026-11-30，轻舟 Dock 0.1.0。Windows 11 Pro 26H2 x64 构建 26300.9974，.NET SDK 10.0.203，Windows Desktop Runtime 10.0.7。实测单屏 1920×1080，164 Hz，100% 缩放，高性能电源方案，12 个逻辑处理器。运行使用虚构配置和测试自行创建的文件。

## 27 项与空闲测量

展开测量从产品 Dock 的按钮点击路由开始。文件夹使用正式窗口、Windows 目录和图标服务，包含 25 个真实快捷方式、1 个 EXE 和 1 个 URL 快捷方式。首屏完成以 27 个样本按钮可见、可用且完成布局为准，名称读完取目录服务完成批到达时间。冷开每次启动新进程，热开在同一进程预热两次后开始采样。操作系统文件缓存保持原状态。P95 取排序后第 19 个样本。

空闲测量运行产品应用的独立空配置实例，预热 5 秒。整机口径为进程 CPU 时间增量除以采样时长和逻辑处理器数。内存记录每 10 秒采样的峰值私有工作集和总工作集。GPU 记录进程各引擎利用率的采样峰值。

`0.1.0-preview.1` 对自包含试用包做了一次 60.79 秒的默认配置空闲抽检。平均 CPU 为整机 0.0578%，峰值私有工作集 28.28 MiB，总工作集 118.12 MiB。6 次 GPU 采样的进程引擎峰值为 0%。解压后的程序成功从同目录加载 .NET 运行时，打开设置，重复实例正常退出。

## 主流程和发布门槛

| 项目 | 验收 |
| --- | --- |
| 正常打开 | 真实 Tool 网格、Temp 列表、预览保持前台、同根点击保持、切换目录增代、再次点击关闭和筛选交互已通过。 |
| 桌面层 | 已实测 Explorer 桌面父级、两扇普通窗口独立覆盖 Dock 与面板、托盘等价显示、项目热键、隐藏与恢复，以及测试 HWND 失效时的重建。 |
| Shell 启动与文件身份 | 已验证 Windows 启动程序、快捷方式、关联文档、目录、此电脑与回收站。无外部联网的真实 URL 快捷方式已触发默认浏览器请求。临时快捷方式原生回收及还原、原生 Shell MOVE 数据对象移动来源文件、取消拖放时保留来源均通过。 |
| 剪贴板互动 | 本机剪贴板有现有内容，保留其内容。Explorer 粘贴、桌面实际粘贴、同名冲突与覆盖剪贴板后重试仍待实测。 |
| 子清单文件菜单 | 预览版使用自有菜单并调用 Windows Shell 命令。新版已验证打开、Esc 恢复输入和源快捷方式回收。系统属性窗口及跨应用粘贴仍待实测。原生现代首层的两条宿主尝试见 [实测记录](design/01-shell-menu-evidence.md)。 |
| 显示与系统 | 100% 实机。Win+D 实测进入桌面后，指针在图标锚点命中 Dock。150% 已验证几何换算。实体多屏、Explorer 重启、实际 UAC 取消及禁用回收站后的行为待测。 |
| 干净系统 | 无 .NET 桌面运行时的第二台 Windows 11 或干净虚拟机待复测。 |

## 复测

```powershell
dotnet build .\tests\ReleaseChecks -c Release -m:1 -p:UseSharedCompilation=false
& .\tests\ReleaseChecks\bin\Release\net10.0-windows\ReleaseChecks.exe
& .\tests\ReleaseChecks\Measure-Idle.ps1 -App .\src\QingzhouDock\bin\Release\net10.0-windows\QingzhouDock.exe
```

桌面测试进程使用生产项目的 Windows DPI 清单，运行于有 Explorer 桌面宿主的交互会话。[配置验收](02-engine-and-configuration.md) [Shell 复测](04-windows-shell.md) [Dock 回归](05-dock-surface.md) [面板回归](06-folder-panel.md)
