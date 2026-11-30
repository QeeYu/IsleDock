# 02 工程与配置交接

工程版本 0.1.0，配置 schema 版本 2。生产代码集中在一个 C#／.NET 10 LTS／WPF 项目，面向 Windows 11 x64，启用 Per-Monitor V2 DPI 感知。应用自带中文字符串及托盘的「设置」「重新显示」「退出」。启动时按 Windows 用户、登录会话和配置目录建立互斥锁。重复启动在同一范围内通过 Windows 命名事件请求现有实例重新显示。

## 构建、运行与复现

在 Windows 11 x64 上安装 .NET 10 SDK，在仓库根目录运行：

```powershell
dotnet build .\QingzhouDock.slnx -c Release -m:1 -p:UseSharedCompilation=false
dotnet run --project .\src\QingzhouDock -c Release --no-build
dotnet run --project .\tests\ConfigurationChecks -c Release --no-build
```

可选的正式窗口检查需要可交互桌面，覆盖首次设置和重复启动：

```powershell
dotnet run --project .\tests\ConfigurationChecks -c Release --no-build -- --smoke-app .\src\QingzhouDock\bin\Release\net10.0-windows\QingzhouDock.exe
```

默认配置目录为 `%LOCALAPPDATA%\QingzhouDock`。需要手动试验时，可以在启动应用的 PowerShell 中设置 `QINGZHOU_DOCK_PROFILE_DIRECTORY` 指向一个独立空目录。可将 `fixtures/02/config.v2.json` 复制进去并命名为 `config.json`。该示例共有十个固定项，五个目录对应的 20／27／7／2／15 个合成名称位于 `directory-samples.json`。目录中的路径是示例值，文件打开测试使用 04 的实际合成文件。

## 配置格式和保存

| JSON 字段 | 约定 |
| --- | --- |
| `schemaVersion` | 必填，当前为 `2`。 |
| `items[]` | 数组索引就是显示顺序。重排或编辑保留条目的 `id`，新条目分配 UUID。 |
| `items[].kind` 和 `displayName` | 条目类型用 camelCase 枚举，名称可由用户编辑。 |
| `items[].source` | 文件系统路径、直接网址，或系统位置 `thisPc`／`recycleBin`。快捷方式保存 `.lnk`／`.url` 的文件路径。 |
| `items[].launch` | 启动策略、已知目标、可选参数和工作目录。快捷方式的启动行为由 Shell 服务结合源项和启动目标决定。 |
| `items[].icon` | 可选自定义图标路径及资源索引。 |
| `items[].folderOpenMode` | `automatic`、`grid`、`list`、`explorer`。 |
| `layout` | 贴边、显示器 ID、尺寸及间距（WPF DIP）、放大倍率、主题、是否尊重工作区。新配置默认 Dock 图标 36 DIP、面板图标 32 DIP、Dock 背景不透明度 100%。显式旧值保留。 |
| `behavior` 和 `items[].hotkey` | 自动隐藏、悬停时间（毫秒）、全屏回避、减少动效、开机启动，以及用户确认的热键。热键由修饰键和 Windows 虚拟键值组成，省略表示未分配。 |

`ConfigurationStore` 在同目录写入独占临时文件，刷盘后以移动或原子替换完成提交。替换有效主文件时保留 `config.json.bak`，保存恢复后的内容时保留原有有效备份。主文件损坏时先试备份，再提供空白恢复。托盘和 02 设置窗口展示恢复结果，下一次明确保存时修复主文件。新版本 schema 原样保留，应用显示提示。v1 示例的扁平源与目标字段升级为 v2 的独立对象，并保留原有 UUID 和顺序。

用户明确选择恢复时调用 `RestoreBackupAsync(edit, cancellationToken)`。还原前的有效主文件成为下一份可恢复备份。普通设置保存调用 `CommitAsync`。

## 接入位置和所有权

`src/QingzhouDock/App.xaml.cs` 建立单例服务并持有窗口生命周期。`AppModules.cs` 定义五个可选注册入口。每张卡增加自己的 `AppModules.<模块>.cs`，使用相同的 `QingzhouDock` 命名空间和同名 `static partial void` 方法。以下示例中的实现类由 03 提供。

```csharp
using QingzhouDock.Import;

namespace QingzhouDock;

public sealed partial class AppModules
{
    static partial void RegisterWindowsShell(AppModules modules)
    {
        modules.Launcher = new WindowsShellLaunchService();
    }
}
```

| 卡 | 注册入口 | 接入方式 |
| --- | --- | --- |
| 04 | `RegisterWindowsShell` | 赋值 `Launcher`、`Directories`、`Icons` 与 `Menus`，可共用底层 Shell 工作线程。应用关闭时对已注册的 `IDisposable` 服务按实例释放一次，晚于窗口释放。依赖 `Services/ShellContracts.cs`。 |
| 05 | `RegisterDockSurface` | 将 `modules.CreateDock` 设为接收 `DockSurfaceContext` 的工厂。应用启动、托盘重新显示或重复启动均调用 `IDockSurface.Show`。消费 `Configuration.Effective` 和 `EffectiveChanged`，通过 `FolderPanel` 驱动 06。 |
| 06 | `RegisterFolderPanel` | 将 `modules.CreateFolderPanel` 设为接收 `FolderPanelContext` 的工厂。工厂在应用启动时运行，窗口随 05 的请求显示，Shell 服务从上下文注入。 |
| 07 | `RegisterSettingsSurface` | 将 `modules.CreateSettings` 设为接收 `SettingsSurfaceContext` 的工厂。首次选择托盘设置或 05 的设置入口时创建，后续调用 `Show()`。 |

05–07 的视图依赖 `Services/PresentationContracts.cs`。工厂及窗口 API 在 WPF dispatcher 上执行。应用入口以 WPF Fluent 为共享的 Windows 11 控件主题，由 `ConfigurationSession.Effective.Layout.Theme` 切换跟随系统、浅色与深色，预览和撤销均即时应用。标准 WPF 控件继承应用主题，自定义窗口的颜色可使用动态系统资源。.NET 10 的主题 API 带实验标记，工程只在该调用处关闭 WPF0001 诊断。

02 维护工程、应用入口、托盘、`Configuration/`、`Services/` 公共契约及 `fixtures/02/`。需改共享签名时先与总控、02 和消费方同步。未提供注册实现时，应用使用空白窗口和设置入口，服务返回明确的不可用状态。

## 调用约定与返回示例

| 接口 | 成功 | 取消、迟到与失败示例 |
| --- | --- | --- |
| `IDirectoryService.ReadAsync` | 代次 12 逐批返回 `Items`，结束时发 `Completed`，空目录可直接完成。 | 切换或关闭要取消旧 token，处理 `Canceled` 或对应的 `OperationCanceledException`。面板当前为代次 13 时忽略代次 12 的任何批次。访问失败返回 `AccessDenied`。 |
| `IShellLaunchService.LaunchAsync` | 点击一次产生一次请求，Shell 接受时返回 `Dispatched`。 | 尚未派发可返回 `Canceled`，失效源或目标返回 `Missing`。迟到结果按打开代次归属，旧请求的完成不能控制新打开的面板。 |
| `IShellIconService.GetIconAsync` | 返回已冻结的 `ImageSource`、稳定源 ID 和原代次。 | 缓存未命中可继续提取或返回 `Missing`，取消返回 `Canceled`。旧代次或源 ID 不匹配的结果不绘制。 |
| `IShellMenuService.OpenAsync`／`CloseAsync` | 传入 owner HWND、源身份、屏幕物理点与会话代次，打开操作在菜单关闭时返回。用户选择命令后返回 `CommandDispatched`。 | Esc 返回 `Canceled`。系统能力缺失后返回 `Unavailable`。关菜单按代次请求，迟到的关闭只允许影响所属代次。操作文件时使用源 `.lnk`／`.url` 路径或源 PIDL。 |
| `IDockSurface.TryGetAnchor`、`IFolderPanel` | 锚点使用屏幕物理像素矩形和 Dock 位置。05 传入 `Preview` 或 `Held` 请求，06 通过 `StateChanged` 回报指针及菜单状态。 | 图标暂不可见时查锚点返回 `false`。06 忽略非当前面板代次的更新或关闭。右键期间设置 `IsMenuOpen`，05 冻结收起与切换，06 在返回同代次后恢复条目焦点。 |
| `ConfigurationSession` | 07 用 `BeginEdit` 建立草稿，`Preview` 更新 `Effective`，普通保存用 `CommitAsync`，用户选择恢复后用 `RestoreBackupAsync`。提交或恢复成功后更新 `Committed`。 | `CancelPreview` 回滚到已提交版本。旧修订返回 `Stale`，写入中的并发请求可返回 `Busy`，无有效备份返回 `BackupUnavailable`。保存失败时预览仍可撤销。 |

运行时 `ShellSourceIdentity.StableId` 由实际文件或 Shell 项给出，`AbsolutePidl` 可携带独立的绝对 PIDL 字节副本。菜单与目录枚举使用运行时源身份。持久化配置用稳定 UUID、路径或已知位置。Shell 服务可在后台运行，界面应在 dispatcher 上消费返回值并检查代次。

## 本卡实测

2026-11-29 在 Windows 11 x64 26H2，构建 26300.9974，使用 .NET SDK 10.0.203 和 Windows Desktop Runtime 10.0.7 对独立 02 基线构建，Release 为 0 错误和 0 警告。配置检查通过 23 项，覆盖空配置、首次保存、v1 迁移、保序、预览撤销、备份恢复、未来 schema 保护、临时写入残留及锁定导致的替换失败。

WPF 实例检查验证空配置启动、打开设置并首次写入、关闭窗口后保留进程、第二进程退出并唤回第一个窗口，以及损坏主配置后在设置显示中文恢复提示并修复保存。Explorer 托盘中的设置和退出点击、干净虚拟机及实际系统崩溃时的磁盘恢复留给 08 复核。
