using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using LibVLCSharp.Shared;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // A notification from a retired decoder can only touch its own flag.
    // LibVLC callbacks run on native threads: never call back into the player,
    // capture the window or synchronously dispatch to the UI from here.
    private sealed class AudioSession
    {
        private int _changed = 1;
        private long _confirmAt;
        private bool _selected;

        internal AudioSession(MediaPlayer player)
        {
            player.Playing += OutputChanged;
            player.AudioDevice += OutputChanged;
            player.ESAdded += (_,e) => { if (e.Type == TrackType.Audio) Request(); };
            player.ESSelected += (_,e) => { if (e.Type == TrackType.Audio) Request(); };
            // These handlers die with the MediaPlayer event manager on Dispose.
        }

        private void OutputChanged(object? sender, EventArgs e) => Request();
        internal void Request() => Interlocked.Exchange(ref _changed,1);

        internal void Poll(MediaPlayer player, long now, int volume, bool silent, bool allowSelection)
        {
            // Reapply on ready and once after the audio device has settled.
            // Steady-state playback does not poll any additional native APIs.
            bool changed = Interlocked.Exchange(ref _changed,0) != 0;
            if (!changed && (_confirmAt == 0 || now < _confirmAt)) return;
            _confirmAt = changed ? now + 650 : 0;
            Apply(player,volume,silent);
            if (changed || silent || !allowSelection) return;
            if (player.AudioTrack >= 0) { _selected = false; return; }
            // Give automatic track selection time to finish. The disabled
            // sentinel is -1; track IDs need not match dropdown indices.
            if (_selected || player.AudioTrackCount <= 0) return;
            foreach (var track in player.AudioTrackDescription)
            {
                if (track.Id < 0) continue;
                _selected = true;
                player.SetAudioTrack(track.Id);
                return;
            }
        }

        internal static void Apply(MediaPlayer player, int volume, bool silent)
        {
            // Configure gain before lifting a temporary mute. The user's
            // selection is always authoritative, including across a reopen.
            if (silent && !player.Mute) player.Mute = true;
            if (player.Volume != volume) player.Volume = volume;
            if (!silent && player.Mute) player.Mute = false;
        }
    }

    private AudioSession? _audioSession;
    private bool _muted;
    private int _lastAudibleVolume = 65;
    private int RequestedVolume => Volume.Value <= 0 ? 0 : Math.Clamp((int)Math.Round(Volume.Value),1,100);
    private bool UserSilent => _muted || RequestedVolume == 0;

    private void InstallAudioControls(double saved)
    {
        Volume.Value = saved;
        if (RequestedVolume > 0) _lastAudibleVolume = RequestedVolume;
        Volume.ValueChanged += VolumeChanged;
        SoundIcon();
    }

    private void AttachAudio(MediaPlayer player)
    {
        _audioSession = new AudioSession(player);
        RestoreAudio(player);
    }

    private void RestoreAudio(MediaPlayer player)
    {
        if (_closed || !ReferenceEquals(_player,player)) return;
        AudioSession.Apply(player,RequestedVolume,UserSilent || _landingHidden);
        _audioSession?.Request();
    }

    private void CheckAudioOutput(MediaPlayer player,long now) =>
        _audioSession?.Poll(player,now,RequestedVolume,UserSilent || _landingHidden,
            !_seeking && _jump == null);

    private void SoundIcon()
    {
        VolumeNumber.Text = UserSilent ? "0%" : $"{RequestedVolume}%";
        VisualButton(Sound, UserSilent ? Glyph.SpeakerMute :
            RequestedVolume < 50 ? Glyph.Speaker1 : Glyph.Speaker2, UserSilent ? Ui.L("取消静音   M") : Ui.L("静音   M"));
    }

    private void MuteClick(object? sender, RoutedEventArgs e)
    {
        if (RequestedVolume == 0)
        {
            Volume.Value = _lastAudibleVolume;
            return;
        }
        _muted = !_muted;
        if (_player is { } player) RestoreAudio(player);
        SoundIcon();
    }

    private void VolumeChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        int level = RequestedVolume;
        if (level > 0) { _lastAudibleVolume = level; _muted = false; }
        if (PlayerSettings.Current.Volume != level)
        {
            PlayerSettings.Current = PlayerSettings.Current with { Volume = level };
            PlayerSettings.SaveSoon();
        }
        if (_player is { } player) RestoreAudio(player);
        SoundIcon();
    }
}
