# 离线检查 HLS 回放跳播

在 Windows x64 上使用 64 位 Python 3.9 或更高版本。脚本只依赖 Python 标准库和 Desktop48 随附的 LibVLC 3。检查使用本机合成的静音视频，无需登录、联网或安装 FFmpeg。

## 快速运行

在仓库根目录打开 PowerShell。默认使用 `release/Avalonia-AOT-preview.32` 下的程序和 `libvlc/win-x64`。请先按[构建说明](../../../README.md)发布，或按下文指定已有程序。

```powershell
python .\aot\Checks\Hls\generate.py
python .\aot\Checks\Hls\serve.py --check
```

第一步在 `.build/hls-check` 生成两档约 60 秒的 MPEG-2 TS 点播样例。画面是每秒 25 帧的移动灰阶，分辨率为 160×90 和 320×180，每段约 2 秒。转换期间需要约 135 MB 的临时磁盘空间，完成后保留约 4.3 MB 的清单和分段。以后可以直接重复第二步。

第二步只监听 `127.0.0.1` 的随机端口，自动调用 `ADesktop48.exe --check-seek-hls <端口>`。播放器在屏幕外打开双档清单，验证连续快进、反向拖动、暂停定位后恢复、切换清晰度时保留目标，以及关闭窗口时释放解码器和计时器。脚本显示日志路径和检查结果，随后关闭服务。退出码 `0` 表示通过。若检查失败，请查看脚本输出的 `Desktop48-seek-进程号\seek.txt`。

## 检查 52 分 52 秒回放的 40 分 19 秒位置

```powershell
python .\aot\Checks\Hls\generate.py --long
python .\aot\Checks\Hls\serve.py --long --check
```

长用例默认写入 `.build/long14/data`，与短用例分开保存。脚本用 LibVLC 为每档画质编码一小段灰阶视频，再复用其中完整的 10 秒画面，逐段更新 MPEG-TS 时钟、显示时间戳、视频帧组时间码及传输包连续计数。两档画质合计约 108 MiB，本机首次生成约需 2 至 3 秒。服务按需读取单个分段。重复检查只需运行第二条命令。

每档清单有 317 段 10 秒视频和 1 段 2 秒结尾，共 3,172 秒、79,300 帧。每段只有开头一帧是关键帧。`40:19` 位于第 242 段（`40:10` 至 `40:20`）内第 9 秒，可以检查实际落点是否停留在段首。播放器可能在缓冲期间短暂报告旧时间，验收时还需观察画面和时钟能否继续推进。

`serve.py --long --check` 调用 `--check-seek-hls-long <端口>`，使用 `/vod.m3u8`。检查包括跳到 `40:19`、退回 `01:24`、暂停时跳到 `40:19` 再恢复播放，以及连续改动后停在最后选定的 `51:20`。

## 在 40 分 19 秒模拟网络故障

先生成一次长用例，再分别运行下面三条命令。

```powershell
python .\aot\Checks\Hls\serve.py --long --fault expire --check
python .\aot\Checks\Hls\serve.py --long --fault stall --check
python .\aot\Checks\Hls\serve.py --long --fault missing --check
```

本地服务只在第 242 段注入故障。播放器的测试入口用本机的另一条路径模拟详情接口更新后的地址，保留正常的解码、重连和时间轴操作。日志会打印触发故障的请求数以及新地址上成功请求目标分段的次数。

- `expire` 在旧地址延时 2 秒后返回 HTTP 403，检查是否能换地址并恢复原目标。
- `stall` 在旧地址等待 17 秒，检查原生解码器尚未退出时能否切换显示区域继续，再确认两套原生资源均已释放。
- `missing` 在新旧地址持续返回 HTTP 403，检查自动重连、手动重试后能否保留时间和可操作的进度条。随后模拟拖动到其他可用位置。日志目录中的 `Retry.png` 保存重试界面。

## 使用其他本地构建

将 `--libvlc-dir` 指向含 `libvlc.dll`、`libvlccore.dll` 和 `plugins` 的目录。将 `--check` 指向支持 `--check-seek-hls` 的可执行文件。以下命令演示使用 Release 构建产物和独立的素材目录。

```powershell
$app = '.\aot\Desktop48.Avalonia\bin\Release\net10.0-windows\win-x64'
$data = '.\.build\hls-local'
python .\aot\Checks\Hls\generate.py --libvlc-dir "$app\libvlc\win-x64" --output $data
python .\aot\Checks\Hls\serve.py --data $data --check "$app\ADesktop48.exe"
```

对长用例，在生成和服务命令中都加上 `--long`，将 `$data` 指向另一个目录，程序应支持 `--check-seek-hls-long`。

## 分开启动服务和播放器

在第一个终端运行 `python .\aot\Checks\Hls\serve.py`。首行输出单档地址 `http://127.0.0.1:<端口>/vod.m3u8`。同一端口的 `/low.m3u8` 为低清单档，`/master.m3u8` 为双档入口。服务只提供清单和清单列出的本地分段，支持 GET、HEAD 和单个字节范围请求。

在第二个 PowerShell 终端用首行中的端口号替换下面的示例值。

```powershell
$port = 51234
$exe = '.\release\Avalonia-AOT-preview.32\ADesktop48.exe'
$test = Start-Process -FilePath $exe -ArgumentList '--check-seek-hls', $port -WindowStyle Hidden -PassThru -Wait
$test.ExitCode
Get-Content -LiteralPath (Join-Path $env:TEMP "Desktop48-seek-$($test.Id)\seek.txt")
```

检查结束后在第一个终端按 Ctrl+C 关闭服务。若由其他进程管理服务，请保持标准输入打开，读出第一行 URL 后再启动检查，最后关闭标准输入并等待服务退出。

## 覆盖范围

该样例验证本机 HLS 播放、分段读取和跳播状态。它无法验证实际会员权限、线上源地址有效期、CDN 延迟、真实音视频同步和 H.264 硬件解码兼容性。单独运行播放器的 `--check-seek` 可以检查本地 HTTP 分段范围请求卡住后的恢复行为。
