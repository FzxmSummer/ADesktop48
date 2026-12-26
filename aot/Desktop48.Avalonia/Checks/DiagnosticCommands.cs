using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace Desktop48;

internal static class DiagnosticCommands
{
    internal static int? TryRun(string[] args)
    {
        if (args is ["--benchmark-home"])
        {
            // Real anonymous startup, without forwarding to a running user's window.
            AppState.UseTestFolder(Directory.CreateTempSubdirectory("ADesktop48-bench-").FullName);
            _ = Task.Run(Members.MemberFlags.Preload);
            return Program.Configure().StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
        }
        if (args is ["--check-recording"]) return Media.PlayerWindow.CheckRecording();
        if (args is ["--check-downloads"]) return Media.DownloadChecks.Run();
        if (args is ["--check-downloads-en"]) return Media.DownloadChecks.Run(true);
        if (args is ["--check-ui"]) return UiChecks.Run();
        if (args is ["--check-ui-en"]) return UiChecks.Run(true);
        if (args is ["--check-audio"]) return UiChecks.Audio();
        if (args is ["--check-ffmpeg"]) return Media.FfmpegTools.CheckInstalled();
        if (args is ["--check-bili-chat",var roomNumber] && long.TryParse(roomNumber,out var chatRoom) && chatRoom>0)
            return Media.BiliDanmaku.Probe(chatRoom).GetAwaiter().GetResult();
        if (args is ["--check-bili-player",var roomId] && long.TryParse(roomId,out var testRoom) && testRoom>0)
            return Media.PlayerWindow.CheckOnline("bili",testRoom);
        if (args is ["--check-bili-rooms"]) return Media.BiliView.CheckPublicRooms();
        if (args is ["--check-periods", var broadcastId, var positions])
            return Media.PlayerWindow.CheckPeriods(broadcastId,positions);
        if (args is ["--check-online", var signal] && signal is "live" or "replay" or "hls" or "radio" or "radio-audio" or "mic" or "mic-input")
            return Media.PlayerWindow.CheckOnline(signal);
        if (args is ["--check-player"]) return Media.PlayerWindow.CheckPlayer();
        if (args is ["--check-player-en"]) return Media.PlayerWindow.CheckPlayer(true);
        if (args is ["--check-seek"]) return Media.PlayerWindow.CheckSeeking();
        if (args is ["--check-room-video", var clipPort])
            return ushort.TryParse(clipPort,out var roomPort) && roomPort > 1024
                ? Media.PlayerWindow.CheckRoomVideo(roomPort) : 2;
        if (args is [var probe, var port] && probe is "--check-seek-hls" or "--check-seek-hls-long" or "--check-seek-mp4-long"
            or "--check-seek-hls-expire" or "--check-seek-hls-stall" or "--check-seek-hls-missing"
            or "--check-seek-hls-late" or "--check-seek-hls-retarget")
            return ushort.TryParse(port, out var number) && number > 1024
                ? Media.PlayerWindow.CheckSeeking(number, probe) : 2;
        if (args is ["--measure-startup"]) return StartupProbe.Run();
        if (args is ["--measure-profile"]) return StartupProbe.Run(profile: true);
        if (args is ["--preview-shows"]) return StartupProbe.Run(true, shows: true);
        if (args is ["--preview-shows-replay"]) return StartupProbe.Run(true, shows: true, replay: true);
        if (args is ["--preview-members"]) return StartupProbe.Run(true,members:true);
        if (args is ["--preview-feed"]) return StartupProbe.Run(true);
        if (args is ["--check-shows"]) return FeedView.CheckPublicShows();
        if (args is ["--check-api"]) return StartupProbe.CheckApi();
        return null;
    }
}
