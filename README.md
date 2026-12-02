<p align="center">
  <img src="src/QingzhouDock/Resources/IsleDock.svg" width="84" height="84" alt="泊屿 Dock 图标"/>
</p>

<h1 align="center">泊屿 Dock</h1>
<p align="center">IsleDock · Windows 11 桌面启动栏</p>
<p align="center">
  <a href="https://github.com/QeeYu/IsleDock/releases/latest/download/IsleDock-0.2.0-win-x64.zip"><strong>下载 Windows x64 版</strong></a>
  · <a href="#安装与升级">安装与升级</a>
  · <a href="https://github.com/QeeYu/IsleDock/releases/latest">版本说明与 SHA-256</a>
</p>

把常用应用、项目目录和回收站停靠在桌面边缘。按 <kbd>Win</kbd> + <kbd>D</kbd> 回到桌面就能使用，文件夹可以直接在 Dock 旁展开。

<p align="center">
  <img src="docs/media/dock-demo.gif" width="860" alt="鼠标扫过泊屿 Dock 图标时连续放大，单击创作工作台后展开带文件图标的文件夹面板"/>
</p>

## 安装与升级

1. 从 [最新发布页](https://github.com/QeeYu/IsleDock/releases/latest) 下载 `IsleDock-0.2.0-win-x64.zip`。适用系统为 **Windows 11 x64**，运行库已包含在压缩包中。
2. 将整个 ZIP 解压到一个长期使用的目录，例如 `D:\Apps\IsleDock`。双击 `IsleDock.exe`，回到桌面即可使用。
3. 在系统托盘中右键泊屿图标可打开「设置」或退出。也可以右键桌面上的 Dock 进入设置。

从轻舟 Dock 升级时，先从托盘退出旧版，再打开新目录里的 `IsleDock.exe`。已有固定项目、自定义图标和布局会随原有配置读取。如果已开启登录启动，在「启动与备份」点「更新启动位置」并保存。

如需核对下载，使用 PowerShell 运行下方命令，将输出与发布页的 `.sha256` 文件比对。

```powershell
Get-FileHash .\IsleDock-0.2.0-win-x64.zip -Algorithm SHA256
```

## 日常使用

| 操作 | 用法 |
| --- | --- |
| 固定应用或文件夹 | 将 EXE、快捷方式、文件或目录拖到 Dock 的空位。也可以在「固定项目」里添加、排序和更换图标。 |
| 查看文件夹 | 单击文件夹可展开子清单。面板内可以筛选条目、进入子目录或在资源管理器中打开。也可把文件拖到 Dock 上的文件夹。 |
| 恢复应用 | 普通单击可以在打开、最小化与恢复之间切换。微信和 QQ 收进托盘后，也可单击唤醒已有窗口。 |
| 另开窗口 | 默认按住 <kbd>Ctrl</kbd> 单击。可在「操作与快捷键」改为鼠标中键。 |
| 处理文件 | 将文件拖到 Dock 上的回收站可回收。文件夹面板内的条目支持右键操作。 |
| 调整停靠 | 在「位置与显示」选择屏幕、边缘和偏移。可解锁 Dock 后拖动来微调摆放。 |

## 外观与交互

「外观」里可调图标大小、间距、透明度和悬停放大。「操作与快捷键」里可调动画速度，也可以减少动画。「固定项目」可给单个图标设定尺寸，「文件夹面板」则提供面板大小、距离及鼠标移开后的关闭时间。

<p align="center">
  <img src="docs/media/settings.png" width="900" alt="泊屿 Dock 设置界面，左侧分类导航，右侧为外观、图标尺寸和面板样式控件"/>
</p>

## 配置与源码

配置存放在 `%LOCALAPPDATA%\QingzhouDock`，可以在「启动与备份」恢复上一份有效配置。移除程序时，可先关闭登录启动、退出 Dock，再删除解压目录。

从源码构建需要 .NET 10 SDK。

```powershell
dotnet build QingzhouDock.slnx -c Release
dotnet run --project src/QingzhouDock -c Release
```

应用图标以 [SVG 源稿](src/QingzhouDock/Resources/IsleDock.svg) 为准。运行 [图标生成脚本](tools/Update-AppIcon.ps1) 可重新生成 Windows 使用的多尺寸图标。

[MIT 许可证](LICENSE) · [第三方许可](THIRD-PARTY.md) · [反馈问题](https://github.com/QeeYu/IsleDock/issues)
