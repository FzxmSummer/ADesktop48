# ADesktop48 · 源码结构

`1.0.0-preview.38` 使用单个 [Avalonia 项目](Desktop48.Avalonia/Desktop48.Avalonia.csproj)，目标为 `net10.0-windows`、`win-x64`。下表路径相对于 `aot/Desktop48.Avalonia/`。大窗口按职责拆成多个 `partial class` 文件，文件夹用于组织代码，命名空间仍共享 `Desktop48`、`Desktop48.Media`、`Desktop48.Social` 或 `Desktop48.Members`。

## 入口和目录

[Program.cs](Desktop48.Avalonia/Program.cs) 负责进程入口，诊断参数交给 [DiagnosticCommands.cs](Desktop48.Avalonia/Checks/DiagnosticCommands.cs)。正常启动时检查单实例，重复启动会通知已有窗口恢复。[App.axaml.cs](Desktop48.Avalonia/App.axaml.cs) 在框架初始化后创建 [MainWindow](Desktop48.Avalonia/Shell/MainWindow.cs)。

| 目录 | 职责和主要入口 |
| --- | --- |
| [Shell](Desktop48.Avalonia/Shell) | `MainWindow.cs` 管理页面和快捷键，`MainWindow.Tray.cs` 管理托盘，`MainWindow.Theme.cs` 管理标题栏日夜按钮与短时透明度遮罩，`ActivityGlyph.cs` 绘制任务和录制状态。`NavDock`、`PageDeck` 处理导航和切页，`Appearance`、`Skin`、`Ui` 处理外观、资源和翻译。 |
| [Settings](Desktop48.Avalonia/Settings) | `SettingsView.cs` 管理偏好界面，`SettingsView.About.cs` 提供许可与致谢。 |
| [Core](Desktop48.Avalonia/Core) | `AppState.cs` 管理数据目录和设置，`Pocket.cs` 封装网络访问，[Images](Desktop48.Avalonia/Core/Images) 管理图片请求及缓存。`Feed.cs` 定义场次、列表和详情查询，`FeedSession.cs` 管理分页、去重和取消。 |
| [Feed](Desktop48.Avalonia/Feed) | `FeedView.cs` 组织直播、回放和公演列表。卡片、页签及等待开播界面分别在 `FeedCard.cs`、`FeedTabs.cs` 和 `FeedView.LiveIdle.cs`。 |
| [Media](Desktop48.Avalonia/Media) | `MediaHub.cs` 管理共享 LibVLC 引擎、播放窗口与任务。`StreamSource.cs` 描述媒体地址、质量偏好和续址回调。子目录 `Playback`、`Bilibili`、`Interaction`、`Transfers`、`Tools` 分别处理播放、B 站、互动、下载录制和 FFmpeg。下载界面为 `Transfers/TasksPanel.axaml`，与账号浮层共享主窗口内的定位和关闭逻辑。 |
| [Social](Desktop48.Avalonia/Social) | `Account` 管理口袋登录及账号页。`Messages` 处理协议和消息模型，`Rooms` 管理房间与消息中心，`Voice` 管理气泡播放和临时缓存。 |
| [Members](Desktop48.Avalonia/Members) | `Directory` 管理成员和名单，`MemberSpotlight.cs` 绘制悬停效果，`MembersView.Profile.cs` 管理名片和写真切换。`Elections` 读取总选档案。总选数据位于 `Members/elections.json`。 |
| [Resources](Desktop48.Avalonia/Resources) | `ResourcesView.cs` 管理本地媒体，`ResourceLayout.cs` 组织分类、筛选与排序，`DownloadIndex.cs` 维护索引。`VideoCovers.cs` 按需调用内置 FFmpeg，从可见视频中提取封面，复用图片缓存清理策略。预览和移入回收站分别由 `LocalPhotos.cs` 和 `ResourceRecycle.cs` 等处理。 |
| [Authorization](Desktop48.Avalonia/Authorization) | `build.cmd` 构建两个 C++ 辅助程序。`Sigua.cpp` 提供 WebView2 网页授权，`Voice.cpp` 及相关头文件提供 Windows 语音解码和音频输出。 |

## 缩略图与未读状态

- `Core/Images/Images.cs` 在 UI 线程管理绑定、订阅者和最近使用的位图。`Images.Disk.cs` 负责查找、写入、过期和清理。`Images.Loading.cs` 串联读取、下载、解码和分发。磁盘读取有两个槽位，未命中后释放槽位才等待四路网络下载。两条路径共用两个解码槽，直到 UI 接收位图才归还对应的读取或下载槽位。
- `Social/Rooms/RoomReadState.cs` 在加载历史标记和写入时统一应用未读规则。袋王只推进最新消息位置。`SocialUnread.Rooms.cs` 维护聚合计数，托盘复用只读快照，房间名、计数、排序时间或账号变化时失效。
- 回归检查分别见 [ImageCacheChecks.cs](Desktop48.Avalonia/Checks/ImageCacheChecks.cs) 和 [UnreadChecks.cs](Desktop48.Avalonia/Social/Checks/UnreadChecks.cs)。

## 从点击播放到重连

1. 口袋场次通过 `FeedQuery` 取得详情和播放地址。`Media/Interaction/LivePlayback.cs` 为同一场次提供刷新地址的回调。B 站使用独立的房间解析和线路选择逻辑。两者最终都由 `MediaHub` 创建或激活播放窗口。
2. 在 [Media/Playback](Desktop48.Avalonia/Media/Playback) 中，`PlayerWindow.axaml` 定义界面，`PlayerLifetime.cs` 连接原生窗口并初始化解码器。`VideoHost.cs` 和 `VideoLayer.cs` 分别承载画面与覆盖层。`DashWindow.cs` 仅对符合条件的 HTTPS DASH 编号分段并行读取音视频，用有限的内存缓存和本机回环地址交给 LibVLC。`HlsTimeline.cs` 仅对口袋成员回放中的多段、明文、单档 TS 点播清单按 `EXT-X-DISCONTINUITY` 划分时间段。每段使用独立的 LibVLC 时间，进度条、重试和弹幕使用整场时间。本机随机路径只提供当前清单，媒体由 LibVLC 直接从 CDN 读取。其他清单直接交给播放器。
3. `PlayerTimeline.cs` 呈现悬停、拖动和等待状态。`PlayerSeek.cs` 管理跳转请求，`ReplayJump.cs` 跟踪最后一次目标、暂停意图和超时。播放器等目标附近的时间及输出继续推进后确认跳转。暂停定位在恢复时再次核对。
4. `PlayerProgress.cs` 定时采样，`PlaybackHealth.cs` 结合实际输出、时钟和读取进度识别停滞。`PlayerRecovery.cs` 分开处理直播重连与回放恢复。回放跳转失败时保留选中的目标，正常播放途中中断时保留上次确认的时间。
5. `PlayerRestart.cs` 并行刷新地址、释放旧解码器。`PlayerRelease.cs` 将阻塞式停止操作放到工作线程，并跟踪尚未结束的释放任务。`PlayerAudio.cs` 为每个播放器单独接收音轨、设备和播放状态事件，原生回调只标记变化，由界面线程应用音量与静音意图。

## 直播实时数据

[LiveChatPanel.Stats.cs](Desktop48.Avalonia/Media/Interaction/LiveChatPanel.Stats.cs) 复用当前互动连接。每 15 秒取一次聊天室在线成员数，同时从 LIVEUPDATE 接收本场礼物累计值和贡献榜。接收线程只保留最新快照，界面线程更新可见的榜单行。断线、下播或切换账号时清空数据并取消定时器，不写入历史统计文件。

## 弹幕绘制

`Media/Interaction/BulletFeed.cs` 缓存昵称和正文布局，按整组消息高度计算入场位移。`GiftBanner.cs` 在已有消息去重后合并同一用户的连续礼物，图标与现有图片缓存共享。客户端仅使用平台提供的礼物元数据，不调用购买接口。
    
`FlyingComments.cs` 负责 B 站顶部滚动。文字布局仅在入场时创建，离开时释放。所有行按相同速度推进，根据文字宽度和 36 个逻辑像素间隔分配位置。等待队列最多 5 条，等待上限 1.8 秒。原生叠层 `VideoLayer.cs` 复用绘图表面，分别按左下角或视频顶部裁剪。`Media/Checks/OverlayChecks.cs` 在在线直播检查中测试布局，示例消息与公开直播间数据隔离。

## 聊天图片方向

`Core/OrientedBitmap.cs` 在采样后应用 EXIF 方向和镜像。聊天缩略图按校正后的像素保存，150、480 和 1440 像素的键使用新前缀。旧缓存由原有容量和过期机制回收。`Social/Rooms/PhotoDirections.cs` 在本机 `photo-directions.txt` 保存最多 1024 条消息标识摘要及人工旋转角度。聊天和相册使用渲染变换，大图在同一角度基础上缩放和平移。下载的原文件保持不变。

## B 站会话与播放

[Media/Bilibili](Desktop48.Avalonia/Media/Bilibili) 内的 `BiliView`、`BiliRooms.cs` 与 `BiliTile.cs` 管理扫码界面、列表和卡片。`BiliAccount.cs` 负责扫码、关注查询和登录状态复核。`BiliSession.cs` 筛选并更新 Cookie。记住登录时通过当前 Windows 用户的 DPAPI 加密，先写临时文件再替换 `bili.session`。临时会话只在内存保留。

`ShowComments.cs` 负责按团体、队伍和标题匹配公演的官方同步直播。`BiliDanmaku.cs` 管理访客 WebSocket、心跳和解压上限。`Media/Interaction/PlayerBiliChat.cs` 在首帧后连接，最多排队 5 条消息，每 300 毫秒最多投递一条至视频叠层，切换弹幕开关和关闭播放器时取消会话。

`BiliPlayback.cs` 中的 `BiliLiveApi` 先取真实房间号和状态，再为开播房间取线路。`BiliPlayback` 按当前会话选择可用的 HLS 或 FLV 线路，换账号后旧线路失效。账号 Cookie 仅用于指定的官方 HTTPS 接口，不交给 LibVLC、图片服务或媒体 CDN。覆盖会话行为的测试位于 `Media/Checks/BiliSessionChecks.cs`。

## 房间消息与直播入口

右侧面板开关使用 `Preferences.ShowRoomDetails`。房间、成员直播、翻牌输入框与消息中心共用 `Social/Messages/EmojiPicker.cs`，仅展开浮层时创建表情按钮。更名后仍沿用原数据目录和单实例标识。

[Social/Messages/ChatMessage.cs](Desktop48.Avalonia/Social/Messages/ChatMessage.cs) 解析正文、引用、媒体及分享信息。`PocketEmoji.cs` 转换显示文本，由 `Social/Rooms/RoomRows.cs` 缓存结果。发送、引用协议与消息标识继续使用原文。

[Social/Rooms](Desktop48.Avalonia/Social/Rooms) 中，`RoomsView.Session.cs` 管理当前会话。`RoomsView.Sidebar.cs`、`RoomsView.History.cs`、`RoomsView.Realtime.cs` 和 `RoomsView.Composer.cs` 分别处理左栏、历史、实时推送与输入。`RoomsView.Retention.cs` 只短暂保留当前登录的近期主房间消息，`RoomsView.Scroll.cs` 维护阅读位置。

`RoomLiveState.cs` 根据开播列表缓存场次和成员。`RoomLiveIndicator.cs` 在可见头像外绘制红圈。标题栏入口通过 `RoomsView.Live.cs` 按成员查找当前场次，消息卡片通过 `RoomBroadcast.cs` 按分享编号查询对应场次。打开时重新核对详情，不直接执行消息中的跳转链接。

## 检查与发布

- `Checks/` 存放全局界面、启动和页面检查，`Media/Checks`、`Social/Checks`、`Members/Checks` 及 `Resources/ResourceChecks.cs` 存放各模块检查。排查网络播放时先看[在线复测说明](README.md#在线复测)、[PlayerOnlineChecks.cs](Desktop48.Avalonia/Media/Checks/PlayerOnlineChecks.cs) 和 [BiliChecks.cs](Desktop48.Avalonia/Media/Checks/BiliChecks.cs)。项目外的 `aot/Checks/Hls` 和 `aot/Checks/Mp4` 为本机故障注入工具。
- [Publish-Avalonia.ps1](Publish-Avalonia.ps1) 负责 Native AOT 发布。[Stage-FFmpeg.ps1](vendor/Stage-FFmpeg.ps1) 仅在构建时补齐并校验缺失的 FFmpeg 压缩包。发布保留根目录许可及第三方声明。详见[性能复测](../docs/PERFORMANCE.md)。

## 房间上麦

`Social/Rooms/RoomMic.cs` 从房间语音接口读取在麦成员与音频地址。`RoomsView.Mic.cs` 管理当前频道和可见成员的状态缓存。`Social/Rooms/MicListener.cs` 独立维护全局唯一的收听会话，房间页离开时只解除订阅，登出或退出时释放。圈组的 `TEAM_VOICE`、`VOICE_OPERATE` 通知触发重新核对，播放地址只取自接口响应。

`Media/Playback/RoomAudio.cs` 用异步租约复用 LibVLC，串行切换音频解码器，关闭视频轨。RTMP 房间上麦由 `RoomAudioPipe` 调用随附的 FFmpeg，限制探测时长，选取首条音轨，经匿名管道向 LibVLC 传递 44.1 kHz 双声道 PCM。先关闭管道再停止播放器，避免阻塞读取。上麦音量独立保存在 player.json 的 MicVolume 字段。`Social/Checks/RoomMicChecks.cs` 提供界面和在线检查。
