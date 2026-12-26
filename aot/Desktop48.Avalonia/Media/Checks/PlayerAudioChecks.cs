using Avalonia.Interactivity;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // Real audio output, but only zero-valued PCM in an isolated test profile.
    // No changes to the default output device or to system volume.
    private static void CheckAudioState(StreamWriter log)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        var path = Path.Combine(AppState.DataFolder,"silent-output.wav");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            const int rate = 48000, size = rate * 2 * 12;
            writer.Write("RIFF"u8); writer.Write(36+size); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(rate); writer.Write(rate*2); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(size); writer.Write(new byte[size]);
        }
        var saved = PlayerSettings.Current;
        var engine = MediaHub.GetEngineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        var source = new StreamSource("Offline audio",new Uri(path),false);
        var w = new PlayerWindow(source);
        try
        {
            var player = w._player = new MediaPlayer(engine);
            var media = w._media = source.Open(engine);
            using var otherMedia = source.Open(engine);
            using var other = new MediaPlayer(engine);
            player.Media = media;
            w.Volume.Value = 31;
            w._landingHidden = true;
            w.AttachAudio(player);
            if (!player.Play() || !other.Play(otherMedia)) throw new InvalidOperationException("Cannot start local audio");
            other.Volume = 64;
            void Until(Func<bool> done,string name)
            {
                WaitFor(() =>
                {
                    if (player.State == VLCState.Playing) w.CheckAudioOutput(player,Environment.TickCount64);
                    return done();
                },name);
            }
            Until(()=>media.Statistics.PlayedAudioBuffers>1 && otherMedia.Statistics.PlayedAudioBuffers>1 &&
                player.Mute && !other.Mute && other.Volume==64,"independent audio outputs");
            w._landingHidden = false;
            w.RestoreAudio(player);
            Until(()=>!player.Mute && player.Volume==31 && !other.Mute && other.Volume==64,"audio after reopen");
            log.WriteLine("PASS Temporary mute on reopen is local to the target player and clears on landing");

            w.MuteClick(null,new RoutedEventArgs());
            w._landingHidden = true;
            w.RestoreAudio(player);
            w._landingHidden = false;
            w.RestoreAudio(player);
            if (!w._muted || !player.Mute || other.Mute) throw new InvalidOperationException("Manual mute lost on landing");
            w.Volume.Value = 47;
            w.Volume.Value = 0;
            w.MuteClick(null,new RoutedEventArgs());
            Until(()=>!player.Mute && player.Volume==47 && w.Volume.Value==47,"recover last non-zero volume");
            log.WriteLine("PASS Manual mute survives a seek and unmuting a zero slider restores the previous level");

            if (!player.SetAudioTrack(-1)) throw new InvalidOperationException("Cannot simulate track loss");
            Until(()=>player.AudioTrack<0,"lost audio track");
            long before = media.Statistics.PlayedAudioBuffers;
            Until(()=>player.AudioTrack>=0 && media.Statistics.PlayedAudioBuffers>before && !player.Mute && player.Volume==47,
                "recover an unselected audio stream");
            log.WriteLine("PASS LibVLC selected a valid audio track after ES loss and resumed rendering PCM");

            w.RestoreAudio(other);
            if (other.Volume!=64 || other.Mute) throw new InvalidOperationException("Stale decoder event reached another player");
            log.WriteLine("PASS Late audio requests ignore expired decoder identities");
        }
        finally
        {
            PlayerSettings.Current = saved;
            w.OnClosed(null,EventArgs.Empty);
            WaitFor(()=>w._release.IsCompleted && Disposals.Count==0,"silent player cleanup");
            File.Delete(path);
        }
    }
}
