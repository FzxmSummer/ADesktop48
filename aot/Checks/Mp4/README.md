# MP4 长回放与房间短视频检查

在仓库根目录使用 Windows x64、Python 3.9 或更高版本，以及支持相应检查参数的 Desktop48 构建。两项测试只使用程序合成的静音画面，不读取账号或线上媒体。生成的样本放在 `.build` 中，发布包无需包含它们。

## 生成长回放样本

本机已有带 `libx264` 的 FFmpeg 时直接运行以下命令。也可通过 `--ffmpeg 'D:\tools\ffmpeg.exe'` 指定程序路径。

```powershell
python .\aot\Checks\Mp4\generate.py
```

缺少 FFmpeg 时，可先把工具包安装在独立的构建目录，再运行生成脚本。安装这一步需要访问 PyPI。生成视频与运行跳播测试均可离线完成。

```powershell
python -m pip install --target .\.build\mp414\tools --only-binary=:all: --no-deps imageio-ffmpeg==0.6.0
python .\aot\Checks\Mp4\generate.py
```

生成器用 FFmpeg 内置的 `testsrc2` 动态画面写入 `.build/mp414/replay.mp4`。样本约 49 MB，时长 3,172 秒，320×180，H.264，20 帧/秒，共 63,440 帧，没有音轨。每 200 帧一个关键帧，40:19 位于前一个关键帧 40:10 之后 9 秒。MP4 索引放在文件开头。

## 运行长回放检查

将 `$exe` 指向支持 `--check-seek-mp4-long` 的构建。可以使用绝对路径，也可以使用相对当前目录的路径。

```powershell
$exe = '.\release\Avalonia-AOT-preview.32\ADesktop48.exe'
python .\aot\Checks\Mp4\serve.py --check $exe --trace
```

服务仅绑定 `127.0.0.1` 的随机端口，提供 `/replay.mp4`。脚本自动运行 `ADesktop48.exe --check-seek-mp4-long <端口>`，打印日志位置和检查结果。程序退出后，服务关闭并返回程序的退出码。检查覆盖跳到 40:19、退到 01:24、暂停跳至 40:19 后继续播放，以及连续选择多个播放位置。

- `--trace` 在标准错误流记录每次 GET 的字节范围，便于核对跳播是否触发新的请求。
- `--rate-kib` 限制单个连接的发送速度，默认每秒 512 KiB，传入 `0` 关闭限速。
- 省略 `--check` 可单独运行服务。标准输出第一行是完整的回环 URL。关闭标准输入或按 Ctrl+C 可停止服务。

## 运行房间短视频检查

将 `$exe` 指向支持 `--check-room-video` 的构建。此项可单独运行，无需生成长回放。首次运行会使用上述 FFmpeg 合成约 19.4 秒、320×180、20 帧/秒的静音 H.264 短片。索引 `moov` 位于视频数据 `mdat` 之后。后续运行会检查文件结构并复用 `.build/media15/tail.mp4`。可传入 `--ffmpeg 'D:\tools\ffmpeg.exe'` 指定程序。

```powershell
$exe = '.\release\Avalonia-AOT-preview.32\ADesktop48.exe'
python -B .\aot\Checks\Mp4\room.py --check $exe --trace
```

服务仅绑定 `127.0.0.1` 的随机端口，只接受路径和查询串完全匹配的 `/room/clip?sig=test%2B15`。该地址没有文件扩展名。服务以 `application/octet-stream` 返回完整文件，忽略 `Range` 并始终返回 HTTP 200。播放器读到文件末尾的索引后可能无法回读首帧，甚至直接报告播放结束。检查时应确认短片真正开始播放。

脚本自动执行 `ADesktop48.exe --check-room-video <端口>`，打印临时目录中 `Desktop48-roomvideo-<进程号>/roomvideo.txt` 的路径及已有内容。程序退出后服务关闭。若程序成功退出但从未请求短片，脚本也会报告失败。`--trace` 可查看各次请求的范围和响应状态。省略 `--check` 可以单独启动服务，关闭标准输入或按 Ctrl+C 停止。

这两项检查无法验证真实签名链接有效期、线上服务器行为、分段流、音画同步或实际设备性能。
