# 轻舟 Dock

轻舟 Dock 是 Windows 11 x64 上的桌面启动栏。把常用应用、快捷方式和目录放在桌面边缘，点文件夹就能浏览其中的工具和文档。初次启动时，系统位置和下载目录组成一条透明 Dock。

## 下载试用

1. 到 [GitHub Releases](https://github.com/QeeYu/QingzhouDock/releases) 下载名称含 `win-x64` 的 ZIP。
2. 将整个 ZIP 解压到准备长期使用的文件夹，双击 `QingzhouDock.exe`。运行所需的 .NET 已包含在内。
3. 把应用、快捷方式或目录直接拖到 Dock 即可固定。在「项目与图标」也可以添加和编辑。托盘中的小帆船可以重新显示 Dock、打开设置或退出。

「外观与位置」可解锁并移动 Dock，调整沿边位置和离边偏移。通过「外观与位置」和「文件夹面板」可以分别调整图标大小与间距。将 Dock **背景不透明度** 调到 0% 可只显示图标。外观修改支持预览与撤销。将文件拖到 Dock 的回收站图标可移入系统回收站。

单击 Dock 应用图标可启动应用，或切换到已辨识的窗口。默认使用 Ctrl + 单击请求新开窗口，也可在「点击与动画」改为鼠标中键。实际能否新开由应用决定，可在项目详情填写新开窗口参数。单实例、仅在托盘运行以及由应用自身管理的窗口遵循其自身行为。

## 浏览文件夹

- 鼠标停在顶层文件夹上可预览，单击将面板保持打开。设置中可关闭悬停预览。
- 可按当前层文件名筛选。单击文件按系统关联打开，Ctrl + 单击可连续启动多个工具。
- 搜索可用 Ctrl+F 或直接键入。子目录优先在旁边打开，空间不足时在原面板内进入。返回上层时恢复原有选择和滚动位置。
- 子清单右键可打开、剪切、复制、移入回收站或查看属性。需要第三方 Shell 扩展时，从面板的文件夹按钮打开资源管理器。

配置位于 `%LOCALAPPDATA%\QingzhouDock`。在「常规与备份」可以恢复上一份有效配置或关闭登录启动。退出可使用托盘菜单，移除程序时可以保留配置。

## 从源码构建

在 Windows x64 安装带 Windows Desktop 工作负载支持的 .NET 10 SDK。在项目根目录执行：

```powershell
dotnet build QingzhouDock.slnx -c Release
dotnet run --project src/QingzhouDock -c Release
```

生成与发行页同结构的自包含 ZIP、运行时许可和 SHA-256 校验文件：

```powershell
pwsh -File tools/Publish-Trial.ps1
```

分模块测试入口在 `tests/`，交互及 Shell 验证记录在 `docs/`。源码及原创帆船图标采用 [MIT 许可证](LICENSE)。运行时分发信息见[第三方声明](THIRD-PARTY.md)。
