# 第三方组件

泊屿 Dock 源码采用 MIT 许可证。Windows x64 自包含试用包附带 Microsoft .NET 及 Windows Desktop Runtime。对应版本的软件许可与第三方声明随压缩包置于 `licenses/`。运行时版本可以在 `IsleDock.deps.json` 中查看。

应用在本机向 Windows Shell 请求文件图标、文件关联和已知位置。个人快捷方式和自行选择的图标保存在各自电脑上。

## Windows 任务栏渲染

官方 Windows 发布包中的 `taskbar-native/ExplorerTAP.dll` 来自 TranslucentTB 2026.4 的 x64 便携版，二进制保持原样。该组件的版权属于 TranslucentTB 贡献者，采用 GPL-3.0，完整许可证随包置于 `licenses/TranslucentTB-2026.4-GPL-3.0.md`。泊屿 Dock 自有源码保留 MIT 许可，随包提供的 GPL 组件及受其覆盖的分发内容适用 GPL-3.0。

对应的上游源码及构建文件随[泊屿 Dock 0.2.1 发布](https://github.com/QeeYu/IsleDock/releases/tag/v0.2.1)提供，文件名为 `TranslucentTB-2026.4-source.zip`。泊屿 Dock 的构建源码也可从同一发布页下载。

[上游原始发布](https://github.com/TranslucentTB/TranslucentTB/releases/tag/2026.4) · [对应源码提交](https://github.com/TranslucentTB/TranslucentTB/tree/05bbdf57c8a185bfbb44e5f11457e45365994e82)
