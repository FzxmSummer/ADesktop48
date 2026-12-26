# ADesktop48 · 组件与来源 / Third-party notices

## 原版与致谢 / Project credits

**Desktop48.app 0.3.6 — Copyright (c) 2026 Zack. MIT License.**

本 Windows 版以 [FzxmSummer/Desktop48.app 的 d87dd960](https://github.com/FzxmSummer/Desktop48.app/tree/d87dd960127ea8ee2646e3103f56f0c97f4159dc) 为参考，沿用部分资料。本版使用独立绘制的 48 图标，矢量源文件位于源码包的 aot/Brand 目录。原版的 [package.json](https://github.com/FzxmSummer/Desktop48.app/blob/d87dd960127ea8ee2646e3103f56f0c97f4159dc/package.json) 与关于页列出 [mirtu-ko/Desktop48.app](https://github.com/mirtu-ko/Desktop48.app)。原版完整声明位于源码的 `LICENSE`，以及发布目录根部的 `LICENSE.txt`。

关于页的微博、哔哩哔哩、YouTube、GitHub 矢量路径、SNH 和 Live 文字磁贴参考原版 `src/renderer/src/data/setting-links.ts`。原版 Desktop48 标识来自 `src/renderer/src/assets/icon.png`。口袋48 和塞纳河48 图标取自原版引用的 [口袋48 标识](https://h5.48.cn/pocket48/image/logo.png) 和 [塞纳河48 站点图标](https://www.ckg48.cn/favicon.ico)。这些标识仅用于识别对应项目，各品牌商标和图形权利归原权利人所有。

公演的官方直播间映射及标题匹配参考 Desktop48.app 的 `bilibili-rooms.ts` 与 `bilibili-room.ts`。访客弹幕连接与数据帧处理参考其 `danmaku-session.ts`、`wbi.ts` 与 `danmaku-protocol.ts`。直播页及播放器使用的哔哩哔哩标识与关于页同源。

The Windows edition is based on the revision above. The original project's MIT notice is retained in `LICENSE.txt` next to the executable.

| 致谢 / Credit | 参考内容 / Contribution |
| --- | --- |
| [Jarvay/desktop48](https://github.com/Jarvay/desktop48) | 原版所基于的 Vue 2 项目 / Original Vue 2 project |
| [yk1z/yaya_msg](https://github.com/yk1z/yaya_msg) | 房间消息结构与协议解析参考 / Room message structures and protocol parsing |
| [Xenia0922/yaya_msg_mobile](https://github.com/Xenia0922/yaya_msg_mobile/tree/5cdb921ccdc396a64446195556759e8be3c60d03) | 房间上麦接口行为参考 / Room audio status reference |
| [JamesnetGroup/navigationbar](https://github.com/JamesnetGroup/navigationbar) | 导航动效设计参考 / Navigation interaction reference |
| [48archive](https://48archive.top/) | 上游总选数据的[注明来源](https://github.com/FzxmSummer/Desktop48.app/blob/d87dd960127ea8ee2646e3103f56f0c97f4159dc/src/renderer/src/data/elections.ts) / Election data credited by the upstream project |

## Windows x64 组件 / Components

下表列出本次构建所用的主要包和随附文件。Avalonia 版在 `licenses` 目录提供这些文件。不同平台和编译工具的还原依赖详见各项目的 `obj/project.assets.json`。

The table lists principal packages and local notices included with this Avalonia build. Other platforms and build-time dependencies can appear in the NuGet restore manifest.

| 组件 / Component | 版本 / Version | 包声明与随附文件 / Terms and local files |
| --- | --- | --- |
| [.NET Runtime](https://github.com/dotnet/runtime) | 10.0.16 | MIT · `dotnet.txt`, `dotnet-NOTICE.txt` |
| [Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent](https://github.com/AvaloniaUI/Avalonia) | 12.2.2 | MIT · Copyright 2013-2026 © The AvaloniaUI Project |
| [Avalonia.Angle.Windows.Natives](https://github.com/AvaloniaUI/angle) | 2.1.27548.20260419 | Copyright 2018 The ANGLE Project Authors · `ANGLE.txt` |
| [FluentIcons.Avalonia, Common, Resources.Avalonia](https://github.com/davidxuang/FluentIcons) | 2.1.348 | MIT · davidxuang · [Microsoft Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) |
| [MicroCom.Runtime](https://github.com/kekekeks/MicroCom) | 0.11.7 | MIT · Copyright 2021 © Nikita Tsukanov |
| [SkiaSharp, HarfBuzzSharp](https://github.com/mono/SkiaSharp) · Win32 native assets | 3.119.4, 8.3.1.3 | 托管包 / Managed wrappers MIT · `SkiaSharp-HarfBuzzSharp.txt`, `SkiaSharp-HarfBuzzSharp-NOTICE.txt` |
| [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) | 3.10.2 | LGPL-2.1-or-later · `LGPL-2.1.txt` |
| [VideoLAN.LibVLC.Windows](https://code.videolan.org/videolan/libvlc-nuget) | 3.0.24 | LGPL-2.1-or-later · `LGPL-2.1.txt` · [VLC source](https://download.videolan.org/pub/videolan/vlc/3.0.24/) |
| [QRCoder](https://github.com/Shane32/QRCoder) | 1.10.0 | MIT · `QRCoder.txt` |
| [Microsoft.Web.WebView2 SDK](https://aka.ms/webview) | 1.0.4443.33 | 仅用于丝瓜网页授权 / Optional Sigua web authorization · `WebView2.txt`, `WebView2-NOTICE.txt` |

SkiaSharp 与 HarfBuzzSharp 的两个 Win32 包所附的许可和第三方声明逐字节相同，分别保留一份。WebView2 运行时另受 Microsoft 的运行时条款约束。

The SkiaSharp and HarfBuzzSharp Win32 packages ship identical license and notice files. One copy of each is included. The WebView2 Runtime has separate Microsoft terms.

## 独立工具 / External tools

安装包和免安装版内置 [Gyan 的 FFmpeg 9.1 Essentials](https://github.com/GyanD/codexffmpeg/releases/tag/9.1) 中未经修改的 ffmpeg.exe 和 ffprobe.exe，均为独立的 GPL v3 命令行程序。许可和构建说明见安装目录 ffmpeg/9.1 中的 LICENSE.txt 和 README.txt。随附 licenses/FFmpeg-source.txt 列出构建版本、项目源代码与签名位置。[FFmpeg 项目源码](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz)不涵盖其所有外部依赖。分发二进制时须核对该构建的完整对应源码、构建脚本与第三方许可。

The installer and portable build include unmodified standalone ffmpeg.exe and ffprobe.exe from Gyan's FFmpeg 9.1 Essentials distribution under GPL v3. See ffmpeg/9.1 for the license and upstream build configuration and licenses/FFmpeg-source.txt for source references. The FFmpeg source archive covers the main project. Check the corresponding sources of all external libraries before redistribution.

## 权利说明 / Rights

LibVLC 动态库与插件保留在独立的 `libvlc` 目录。上表许可取自包元数据或随附声明，部分插件和原生依赖有单独条款。重新分发前请复核实际包含的模块、所需声明、对应源代码和重新链接等义务。

LibVLC libraries and plugins remain in the separate `libvlc` directory. Individual plugins and native dependencies can have their own terms. Review the actual modules, notices, corresponding source and relinking requirements before redistribution.

媒体、商标、肖像和资料的权利归 SNH48 Group 及相关权利人所有。请按授权范围和平台条款使用、保存与分享内容。

Media, trademarks, likenesses and data belong to SNH48 Group and their respective rights holders. Observe applicable permissions and platform terms.

## MIT License

The following terms apply to components identified as MIT above. See also the individual copyright notices and license files.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
