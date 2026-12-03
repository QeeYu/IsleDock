<p align="center">
  <img src="src/QingzhouDock/Resources/IsleDock.svg" width="84" height="84" alt="泊屿 Dock 图标"/>
</p>

<h1 align="center">泊屿 Dock</h1>
<p align="center">IsleDock · Windows 11 桌面启动栏</p>
<p align="center">
  <a href="https://github.com/QeeYu/IsleDock/releases/download/v0.2.1/IsleDock-0.2.1-win-x64.zip"><strong>下载 Windows x64 便携版</strong></a>
  · <a href="#安装与升级">安装与升级</a>
  · <a href="https://github.com/QeeYu/IsleDock/releases/latest">版本说明与校验文件</a>
</p>

把常用应用、项目文件夹和回收站放在桌面边缘。按 <kbd>Win</kbd> + <kbd>D</kbd> 回到桌面，单击应用可打开或恢复窗口，单击文件夹即可在 Dock 旁浏览内容。

<p align="center">
  <img src="docs/media/dock-demo-warm.gif" width="860" alt="鼠标划过 Dock 时图标随位置放大，单击后展开已预热的文件夹"/>
</p>

## 安装与升级

1. 从[发布页](https://github.com/QeeYu/IsleDock/releases/latest)下载 `IsleDock-0.2.1-win-x64.zip`。适用 **Windows 11 x64**，压缩包已包含运行库。
2. 完整解压到长期使用的目录，例如 `D:\Apps\IsleDock`。双击 `IsleDock.exe`，按 <kbd>Win</kbd> + <kbd>D</kbd> 查看桌面栏。
3. 右键系统托盘里的泊屿图标即可打开设置或退出。也可以从桌面 Dock 的右键菜单进入设置。

升级时，先从托盘退出旧版，再运行新目录中的程序。原有的固定项目、自定义图标和布局会继续使用。如果之前开启了登录启动，在「设置 → 系统 → 启动与备份」点击「更新启动位置」，然后保存。

<details>
<summary>校验下载</summary>

在 ZIP 所在的目录打开 PowerShell，运行下面的命令。将输出的哈希与发布页的 `.sha256` 文件比对。

```powershell
Get-FileHash .\IsleDock-0.2.1-win-x64.zip -Algorithm SHA256
```

</details>

## 使用 Dock

| 想做什么 | 怎么操作 |
| --- | --- |
| 固定常用项目 | 将 EXE、快捷方式、文件或文件夹拖到 Dock 的空位。也可在「固定项目」添加项目、换图标或单独调大小。 |
| 恢复或最小化应用 | 普通单击会优先切换已有窗口。微信和 QQ 收进系统托盘后，也可单击 Dock 图标恢复原窗口。 |
| 另开窗口 | 默认按住 <kbd>Ctrl</kbd> 单击，可改为中键。应用是否允许多开取决于它本身。 |
| 浏览文件夹 | 单击展开，输入名称可筛选。点面板顶部的文件夹名称，可从下拉菜单回到上级。 |
| 调整文件夹内的顺序 | 在面板的排序菜单选「编辑顺序…」，拖动图标后点「完成」。顺序保存在 Dock，资源管理器仍按自己的设置显示。 |
| 整理或回收文件 | 将文件拖到 Dock 上的文件夹或回收站。也可在文件夹面板内右键操作。 |
| 调节外观和动画 | 「桌面 Dock」下可设置位置、透明度、图标大小和面板尺寸。「交互 → 动画偏好」可分别减少 Dock 动画和文件夹打开动画。 |

<p align="center">
  <img src="docs/media/settings.png" width="840" alt="文件夹面板设置，调整宽度或最大高度时可以查看完整面板预览"/>
</p>

## Windows 任务栏外观

打开「设置 → 系统 → 任务栏外观」，点击「启用或重试」。透明、模糊、亚克力和不透明等效果可按桌面、窗口最大化、开始菜单等场景分别设置。要恢复系统样式，可暂停任务栏接管。

此功能适用于 Windows 11 x64 22H2（22621）及以上，初次使用需手动启用。泊屿通过随包提供的 ExplorerTAP 渲染组件应用效果，日常使用无需另外运行 TranslucentTB。已安装 TranslucentTB 或其他会修改任务栏外观的工具时，先退出它们，再启用泊屿的接管。

## 配置与源码

配置保存在 `%LOCALAPPDATA%\QingzhouDock`。「启动与备份」可以恢复上一份有效的 Dock 配置。移除程序时，关闭登录启动、退出 Dock，然后删除解压目录。

从源码构建需要 .NET 10 SDK。普通源码构建可运行 Dock，任务栏接管所需的渲染组件由 Windows 发布包提供。

```powershell
dotnet build QingzhouDock.slnx -c Release
dotnet run --project src/QingzhouDock -c Release
```

[项目许可证](LICENSE) · [第三方许可与对应源码](THIRD-PARTY.md) · [反馈问题](https://github.com/QeeYu/IsleDock/issues)
