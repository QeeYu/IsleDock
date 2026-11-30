# 04 Windows 启动、目录、图标与文件操作

工程版本 0.1.0。应用的 Windows Shell 服务注册在 `src/QingzhouDock/Shell/AppModules.WindowsShell.cs`，生产实现位于同目录。自动生成的合成样本和检查程序位于 `tests/ShellChecks`，无需 Nexus 或个人配置。测试使用临时目录、独立的中英文名称、真正的 `.lnk` 和 `.url`、子目录、文本文档、空目录及 10,000 个样本条目。

## 05／06／07 调用边界

| 操作 | 接口与行为 |
| --- | --- |
| 映射来源 | `ShellIdentity.FromPath(path)` 与 `FromDockItem(item)` 构造运行时身份。使用目录回包的 `DirectoryEntry.Source` 作为子项源身份。 |
| 启动 | `IShellLaunchService.LaunchAsync` 复用 Shell 的程序、文件关联、目录和已知位置打开语义。`.lnk` 由 Shell 打开原始文件并保留内部参数及工作目录，本地失效目标在派发前报告。`.url` 由 Windows Internet Shortcut 对象调度默认处理程序。同一调用仅提交一次，返回原代次及状态。 |
| 枚举 | `IDirectoryService.ReadAsync` 在后台读取当前层，分批返回名称、类型和源身份，最多预读两批。普通批次最多 512 项，可供 06 使用较小的首屏批量。本地联接点和原目录会返回同一 `DirectoryBatch.DirectoryIdentity`，06 用它判断历史路径中的祖先循环。已切换或关闭时取消旧 token 并丢弃旧代次。 |
| 图标 | `IShellIconService.GetIconAsync` 接受屏幕物理像素尺寸，返回可跨线程使用的冻结图像。先请求可见项，预取在其后。服务有 192 项、估算 24 MiB 和四分钟失效的 LRU 缓存，按来源及尺寸索引并支持图标路径／资源索引。用户连续切换时按条目和代次过滤结果。 |
| 慢目录试验 | 在测试入口注入 `new DelayedDirectoryService(realDirectories, TimeSpan.FromMilliseconds(180))`，可以在首批前、批次间复现取消及切换。生产注册的目录服务直接读取。 |
| 文件动作 | `WindowsShellFileActions.CutAsync` 为源条目写入 Windows Shell 剪切数据对象，剪切结果为 `CutPrepared`。文件移动由外部粘贴完成，应重新枚举目录确认。`RecycleAsync` 使用文件操作进度回执确认回收站新条目，在可回收的本地固定卷上受理。二者依赖源文件路径，使用专用 OLE STA 和消息循环。 |
| 右键 | 生产的 `IShellMenuService.OpenAsync` 保持 `Unavailable`。现代菜单门槛及宿主实测见 01。独立文件动作入口用于可核对的临时样本。 [01 菜单实证](design/01-shell-menu-evidence.md) |

启动及图标各用独立的后台 STA 队列，Shell 的 COM 与 OLE 调用由其所属线程处理。启动结果表示 Shell 受理，外部应用首窗属于单独的观测时点。已进入的同步 Windows I/O 可能要由系统结束，取消目录读取会立即结束调用方的等待，也会取消枚举后续批次。目录批次携带不可变条目和源身份，UI 线程可按代次增量显示。 [ShellExecuteExW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shellexecuteexw) [Windows Internet Shortcut](https://learn.microsoft.com/en-us/windows/win32/lwef/internet-shortcuts) [Shell 图标提取](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishellitemimagefactory-getimage)

剪切数据对象提供 Shell 源条目及 `Preferred DropEffect=MOVE`。回收使用 `FOFX_RECYCLEONDELETE`，操作前核对回收标志，再依据 Windows 返回的回收站条目判定成功。禁用回收站、超过容量或路径限制时报告不可用。 [Shell 剪贴板格式](https://learn.microsoft.com/en-us/windows/win32/shell/clipboard) [IFileOperation 标志](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags) [回收结果回执](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-postdeleteitem)

## 构建与复测

```powershell
dotnet build .\tests\ShellChecks -c Release -m:1 -p:UseSharedCompilation=false
dotnet run --project .\tests\ShellChecks -c Release --no-build
dotnet run --project .\tests\ShellChecks -c Release --no-build -- --require-junction --recycle --open-fixtures
```

`--data-only` 跳过程序和快捷方式启动检查，适用于 Windows Shell 代理不可用的隔离运行。`--require-junction` 将无法创建测试联接点视为失败。`--recycle` 仅回收并还原程序独立创建的唯一测试快捷方式。`--native-drop` 让临时目录的原生 Shell 放置目标实际接收移动数据对象。`--open-fixtures` 打开合成关联文档、目录和 HTTP 网页，并请求打开此电脑及回收站。测试 HTTP 页面只绑定本机回环地址。

交互会话中可加 `--cut --data-only`，使用工具打开的 `QingzhouDock04-Paste` 临时 Explorer 目录粘贴。测试在剪贴板有现有内容时跳过。也可以用 `--cut --data-only --keep` 保留本次测试路径，逐次复核目的地同名冲突、取消和覆盖剪贴板后源文件是否存在。桌面复核使用另一次唯一测试路径，观察桌面粘贴、源目录刷新及目标程序保留。

## 本机验收

Windows 11 x64 26H2，构建 26300.9974，.NET SDK 10.0.203，Windows Desktop Runtime 10.0.7。02–04 隔离基线和 04 检查程序 Release 零警告和错误。

- 27 个显示项按请求批量分四次返回，隐藏条目未列出。10,000 项无截断，一次样本首批约 1.0 ms、完整读取约 9.3 ms。该数值是名称读取的单次样本。快速切换、可取消慢读、空目录、丢失目录和真实联接点身份通过。
- 含中文和空格路径的程序及 `.lnk` 都可派发。真实快捷方式嵌入的参数与工作目录由子进程回传验证。一次并发启动在约 92 ms 返回两个 Shell 受理结果，早于样本进程生成输出。失效快捷方式和派发前取消通过。
- Windows Shell 受理关联 `.txt` 文档、临时目录、此电脑和回收站的打开请求。真正的 `.url` 调起默认浏览器并成功请求合成 HTTP 页面。
- 系统快捷方式图标、资源索引覆盖、冻结、复用及旧代次返回通过。用 Shell 数据对象读出源 `.lnk` 的 `CF_HDROP` 与 `MOVE` 值，源及程序保留。
- 临时目录的原生 Shell 放置目标成功消费 MOVE 数据对象，移动源 `.lnk`，目标程序保留。取消原生拖放时快捷方式仍在源位置。
- 临时 `.lnk` 回收后在 Windows 回收站找到并由原生还原命令恢复。目标程序在回收、还原前后均存在。回收前取消及源失效通过。
- Explorer 实际粘贴本次遇到在用剪贴板，测试保留其内容。桌面粘贴、同名冲突、覆盖剪贴板后复测、UAC 实际取消、禁用回收站及 P95 样本由后续实机矩阵完成。
