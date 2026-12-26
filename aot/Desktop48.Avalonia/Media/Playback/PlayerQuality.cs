using Avalonia.Controls;
using Avalonia.Interactivity;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private bool _adaptive;
    private long _nextPictureCheck;

    private void SetResolution(uint width, uint height)
    {
        _pixelWidth = width;
        _pixelHeight = height;
        string label = width > 0 && height > 0 ? $"{width}×{height}" : "";
        Resolution.Text = label;
        string? tip = label.Length == 0 ? null : (Appearance.English ? "Decoded video  ·  " : "解码分辨率  ·  ") + label;
        ToolTip.SetTip(Resolution, tip);
        ToolTip.SetTip(Clock, tip);
        ToolTip.SetTip(Heading, tip == null ? Source.Title : $"{Source.Title}\n{tip}");
        FitQuality(Stage.Bounds.Width);
    }

    private void FitQuality(double available)
    {
        // At phone widths keep every existing control. The title and clock also carry
        // the exact decoder dimensions. Never infer a resolution from the window size.
        bool show = _ready && !_audio && _pixelWidth > 0 && _pixelHeight > 0;
        bool modes = Source.HasQualityModes;
        Resolution.IsVisible = show && available >= (modes ? 940 : 880);
        Quality.IsVisible = modes && !_audio && available >= 880;
    }

    private void ShowQualityMode()
    {
        if (!Source.HasQualityModes) return;
        Quality.Content = _adaptive ? (Appearance.English ? "Auto" : "自动") : (Appearance.English ? "Best" : "画质优先");
        Caption.Describe(Quality, _adaptive
            ? (Appearance.English ? "Prefer highest available quality   F8" : "优先使用最高可用画质   F8")
            : (Appearance.English ? "Adapt quality to connection speed   F8" : "根据网速自动调节画质   F8"));
    }

    private async void QualityClick(object? sender, RoutedEventArgs e)
    {
        if (!Source.HasQualityModes || _busy || _closed || _audio || _player == null) return;
        await ChangeQuality(!_adaptive);
    }

    private async Task ChangeQuality(bool adaptive)
    {
        if (_player is not { } current || _busy || _closed || _adaptive == adaptive) return;
        if (!Source.Live && _ready && _timelineLength > 0)
        {
            var time = GlobalTime(current.Time);
            long position = current.IsSeekable && time >= 0 ? time : _lastPosition;
            _jump = (_jump ?? _pausedDestination ?? new ReplayJump(position,_timelineLength,_paused)).Reopen();
            _pausedDestination = null;
        }
        _adaptive = adaptive;
        ShowQualityMode();
        await RestartPlayer();
    }

    private bool NeedsAdaptiveFallback(VLCState state, long elapsed)
    {
        if (!Source.HasQualityModes || _adaptive || _seeking || _jump != null || _paused) return false;
        return state == VLCState.Error || !_ready && elapsed >= 15000;
    }
}
