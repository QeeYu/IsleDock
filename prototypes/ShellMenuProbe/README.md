# ShellMenuProbe

Windows 11 x64/.NET 10 桌面原型。两个视图读取同一个合成快捷方式。左侧右键由嵌入的 Shell 视图处理，右侧右键由源快捷方式公开对象菜单处理。初次进入原型不会启动目标应用。

## 构建运行

从此目录在 PowerShell 执行：

```powershell
$fixture = .\New-ProbeFixture.ps1
dotnet build .\ShellMenuProbe.csproj
dotnet run --no-build --project .\ShellMenuProbe.csproj -- $fixture.Source
```

也可在默认 `.fixture` 下生成样本后直接双击 `bin\Debug\net10.0-windows\ShellMenuProbe.exe`。此时原型用最近生成的样本目录。保留一个快捷方式和空目的目录，名字以唯一实验标识区分。不要把个人文件放入这两个目录。日志记录菜单事件和焦点，菜单初始化只作取样定位。

## 对照步骤

1. 点击“检查 IShellView”，查看返回结果并记录原型的 DPI。点击“在 Explorer 打开临时源目录”。在 Explorer 右键该 `.lnk`，拍摄稳定首层，记录指针锚点、剪切和删除的形态、扩展顺序及“显示更多选项”。按 Esc，确认仍选中同一项，并通过一次键盘导航确认实际焦点。
2. 回到原型，分别在左右两个视图右键同一个样本。按相同口径拍摄首层和 Esc 后。通过 Shift+F10 再开右格菜单，确认焦点和锚点。收集每种文件类型和路径的首开及热开样本时，仅使用真实菜单可操作帧与再次输入反馈，分别报 20 次的 P95 和最大值。
3. 从待测菜单中剪切快捷方式，先确认源项仍存在。用外部 Explorer 打开同一实验中的 `Destination`，粘贴，确认源消失、目的出现且目标程序仍存在。剪切回源目录。再用紧邻桌面的专用测试文件名重试，确认后把该唯一测试快捷方式剪切回源目录。
4. 重新剪切，取消或用无隐私的实验文本覆盖剪贴板，确认快捷方式仍存在。使用系统删除命令后从回收站找到这个唯一命名的测试件并还原。核对恢复位置、源面板更新且目标程序仍可用。不要使用 Shift+Delete 或批量清空回收站。

文档：[原型实测](../../docs/design/01-shell-menu-evidence.md)、[接口](../../docs/design/01-shell-menu-contract.md)。

- [IExplorerBrowser](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iexplorerbrowser)
- [IShellFolder::GetUIObjectOf](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishellfolder-getuiobjectof)
- [IContextMenu3](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-icontextmenu3)
- [TrackPopupMenuEx](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-trackpopupmenuex)
- [Shell 剪贴板](https://learn.microsoft.com/en-us/windows/win32/shell/clipboard)
