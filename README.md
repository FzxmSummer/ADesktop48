<p align="center">
  <img src="aot/Desktop48.Avalonia/Assets/icon.png" width="96" height="96" alt="ADesktop48">
</p>

<h1 align="center">ADesktop48</h1>

<p align="center">在 Windows 桌面看直播、逛成员房间、整理本地收藏。</p>
<p align="center">
  <strong>1.0.0-preview.38</strong> · Windows x64 · Avalonia 12.2.2 · .NET 10 Native AOT
</p>
<p align="center">
  <a href="#快速开始">快速开始</a> · <a href="docs/releases/v1.0.0-preview.38.md">本版更新</a> · <a href="aot/README.md">使用手册</a> · <a href="docs/PERFORMANCE.md">性能实测</a> · <a href="aot/ARCHITECTURE.md">源码导览</a> · <a href="#鸣谢">鸣谢</a>
</p>

ADesktop48 是一个非官方的口袋48桌面客户端，参考 [Desktop48.app](https://github.com/FzxmSummer/Desktop48.app) 的使用体验，以 C# 和 Avalonia 实现。目前提供 Windows x64 版本。语音输出、系统托盘和授权组件使用 Windows 接口。

[![直播首页，可按关注、团体或成员筛选直播](docs/images/live.png)](docs/images/live.png)

| 成员房间 | 本地资源与下载任务 |
| :---: | :---: |
| [![成员房间的置顶列表、聊天气泡和消息筛选](docs/images/room.png)](docs/images/room.png) | [![本地文件分类与下载、录制任务面板](docs/images/resources.png)](docs/images/resources.png) |

<p align="center"><sub>截图使用英文界面，可在设置中切换为中文。点击图片查看原图。</sub></p>

## 能做什么

| 入口 | 常用操作 |
| --- | --- |
| 直播 | 浏览成员直播、电台、回放、公演日程与回放、B 站直播。公演直播可优先使用同场官方 B 站源，播放器跟随日夜主题。 |
| 房间 | 置顶多人，回看历史，在气泡内听语音，按照片和表情筛选相册，打开直播分享。红圈表示直播，青绿色耳机表示上麦。打开上麦收听后可切换页面。 |
| 消息 | 查看翻牌问答与回答状态，选择表情，确认方式与费用后提问。 |
| 成员 | 浏览成员名录、当月生日、个人名片和历届总选。 |
| 直播互动 | 在口袋成员直播和电台查看聊天室在线人数、本场礼物流水和[实时贡献榜](aot/README.md#直播互动与贡献榜)。 |
| 资源与下载 | 查看媒体信息、重命名、批量归类或移至回收站，导出原文件、弹幕和 CSV 清单。 |
| 设置 | 切换日夜主题、字体与中英文，调整启动页、缓存和托盘行为。可独立开启关注提醒、提示音和弹幕保存。 |

公开内容可匿名浏览。房间、互动和部分播放源需要相应平台授权。袋王的消息仍会更新预览，不会出现未读红点或增加未读总数。其他成员和官方账号按原有规则提醒。

## 快速开始

### 安装与更新

[GitHub Releases](https://github.com/FzxmSummer/ADesktop48/releases) 中的 Windows x64 安装包可直接运行。若同一版本提供 EXE 和 MSI，选择一种即可。更新前先从托盘退出旧版，后续请沿用相同格式。两种安装包使用独立的安装目录和卸载项。MSI 的快捷方式名为「ADesktop48 (MSI)」。

### 使用免安装目录

1. 将整个发布目录放在本地。若已有旧版在运行，从其系统托盘菜单选择「退出」。
2. 双击 `ADesktop48.exe`。请保留同目录的 DLL、辅助程序、`libvlc`、`ffmpeg` 和 `licenses`。
3. 右下角头像打开账号面板。主窗口的关闭按钮默认收起到托盘，右键托盘图标可彻底退出。

发布目录自带运行所需的 .NET 组件、LibVLC、FFmpeg 和 FFprobe。仅使用丝瓜网页授权时需要 Microsoft Edge WebView2。源码压缩包需先构建。

### 从源码构建

在 Windows x64 上准备 [支持 .NET 10 的 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)、[PowerShell 7](https://github.com/PowerShell/PowerShell) 和 [Visual Studio Build Tools](https://visualstudio.microsoft.com/downloads/)。勾选「使用 C++ 的桌面开发」、MSVC x64 工具和 Windows SDK。系统 `tar.exe` 需支持 7z。

在项目根目录运行下列命令。发布脚本会还原依赖、编译原生辅助程序、生成 Native AOT 程序并执行离线界面检查。

```powershell
pwsh -NoProfile -File .\aot\Publish-Avalonia.ps1
.\release\Avalonia-AOT-preview.38\ADesktop48.exe
```

首次构建会从 NuGet 还原依赖，并在本地缺少压缩包时从 [GyanD](https://github.com/GyanD/codexffmpeg/releases/tag/9.1) 下载 FFmpeg 9.1 Essentials。网络受限时，可按[来源和 SHA-256](aot/vendor/FFmpeg-source.txt) 将原包预放在 `aot/vendor/ffmpeg-9.1-essentials_build.7z`。构建脚本验证压缩包和解压文件。应用启动时无需下载 FFmpeg。

开发时可打开 [Desktop48.sln](Desktop48.sln)，或使用 `dotnet build Desktop48.sln -c Release`。参见[模块职责](aot/ARCHITECTURE.md)、[复测指南](aot/README.md)和[测量方法及原始数据](docs/PERFORMANCE.md)。

安装包的构建命令和依赖见[本版更新](docs/releases/v1.0.0-preview.38.md#构建安装包)。

## 常用快捷键

| 操作 | 快捷键 |
| --- | --- |
| 搜索、刷新、下载任务、设置 | `Ctrl+F`、`F5`、`Ctrl+J`、`Ctrl+,` |
| 暂停或继续、前后跳转 10 秒 | `空格`、`←` / `→` |
| 音量、静音、弹幕 | `↑` / `↓`、`M`、`D` |
| 切换全屏、退出全屏或收起侧栏 | `F11`、`Esc` |

## 本地数据与反馈

设置、缓存、未读位置和可选的登录会话保存在 `%LOCALAPPDATA%\Desktop48.Avalonia`。下载默认保存到 Windows 视频库下的 `Desktop48`。请勿将会话文件、Cookie、签名播放地址、二维码、个人聊天记录或整个数据目录提交到仓库。

反馈问题时，请提供版本、Windows 版本、复现步骤、预期和实际表现。涉及画面问题时可附脱敏截图。提交代码前请执行发布脚本，涉及播放源时按[在线复测指南](aot/README.md#在线复测)选测。请勿为复现问题进行真实支付。

## 鸣谢

- **[FzxmSummer/Desktop48.app](https://github.com/FzxmSummer/Desktop48.app)** 和原作者 Zack。原版的界面、房间、直播和公演交互为本项目提供了主要参考。[本次参考版本](https://github.com/FzxmSummer/Desktop48.app/tree/d87dd960127ea8ee2646e3103f56f0c97f4159dc)及其 MIT 声明已保留。
- [Jarvay/desktop48](https://github.com/Jarvay/desktop48)、[yk1z/yaya_msg](https://github.com/yk1z/yaya_msg) 和 [Xenia0922/yaya_msg_mobile](https://github.com/Xenia0922/yaya_msg_mobile) 提供了早期桌面客户端、房间消息、上麦、直播聊天室人数与实时互动的参考。
- [48archive](https://48archive.top/) 提供上游注明的总选资料来源。[JamesnetGroup/navigationbar](https://github.com/JamesnetGroup/navigationbar) 提供导航动效设计参考。
- 感谢 [Avalonia](https://github.com/AvaloniaUI/Avalonia)、[.NET](https://github.com/dotnet/runtime)、[VideoLAN](https://www.videolan.org/)、[FFmpeg](https://ffmpeg.org/)、[FluentIcons](https://github.com/davidxuang/FluentIcons) 和 [QRCoder](https://github.com/Shane32/QRCoder) 等项目的维护者。

## 许可与使用范围

项目代码采用 [MIT License](LICENSE)，保留上游版权声明。第三方组件、标识、数据和平台媒体分别受其许可和权利限制。使用下载和录制功能前请确认已获授权。分发二进制版本前请阅读[组件许可及源码义务](THIRD-PARTY.md)，特别是 FFmpeg 和 LibVLC 的条款。
