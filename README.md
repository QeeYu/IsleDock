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

把常用应用、文件夹和回收站放在桌面边缘，回到桌面就能随手打开。

<p align="center">
  <img src="docs/media/isledock-demo.gif" width="860" alt="泊屿 Dock 的图标悬停动画和文件夹展开演示"/>
</p>

## 安装与升级

1. 从[发布页](https://github.com/QeeYu/IsleDock/releases/latest)下载 **Windows 11 x64** 便携 ZIP。
2. 完整解压后运行 `IsleDock.exe`，按 <kbd>Win</kbd> + <kbd>D</kbd> 查看桌面栏。
3. 右键系统托盘里的泊屿图标，可打开设置或退出。

升级前先从托盘退出旧版，再运行新版。已开启登录启动时，可在「启动与备份」更新启动位置。

<details>
<summary>校验下载</summary>

在 ZIP 所在的目录打开 PowerShell，运行下面的命令。将输出的哈希与发布页的 `.sha256` 文件比对。

```powershell
Get-FileHash .\IsleDock-0.2.1-win-x64.zip -Algorithm SHA256
```

</details>

## 使用 Dock

- 拖入常用应用、文件和文件夹，单击即可打开或切换窗口。
- 在 Dock 旁浏览多级文件夹，支持筛选和拖动排序。
- 按喜好调整停靠位置、透明度、图标尺寸和动画。

<p align="center">
  <img src="docs/media/settings.png" width="840" alt="文件夹面板设置，调整宽度或最大高度时可以查看完整面板预览"/>
</p>

## Windows 任务栏外观

在「设置 → 系统 → 任务栏外观」启用。可按桌面、窗口最大化等场景设置透明、模糊或亚克力效果，也可随时恢复系统外观。

## 配置与源码

「启动与备份」可恢复上一份 Dock 配置。从源码构建需要 .NET 10 SDK。

```powershell
dotnet build QingzhouDock.slnx -c Release
dotnet run --project src/QingzhouDock -c Release
```

[项目许可证](LICENSE) · [第三方许可与对应源码](THIRD-PARTY.md) · [反馈问题](https://github.com/QeeYu/IsleDock/issues)
