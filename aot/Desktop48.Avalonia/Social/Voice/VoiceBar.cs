using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desktop48.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Keep non-audio rows cheap. The visual tree is only built when a voice note is realized.
    private void VoiceChanged(object? sender, EventArgs e)
    {
        if (sender is not Border host) return;
        host.Child = host.DataContext is RoomLine { Message.Voice: { } note } row
            ? new VoiceBar(row, note) : null;
        host.IsVisible = host.Child != null;
    }
}

internal sealed class VoiceBar : Border
{
    private static readonly IBrush Purple = Brush.Parse("#6445C7");
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private readonly VoiceNote note;
    private readonly Button toggle;
    private readonly ProgressBar progress;
    private readonly TextBlock status;
    private readonly FluentIcons.Avalonia.FluentIcon toggleIcon;
    private VoiceState? shown;
    private bool dragging;

    internal VoiceBar(RoomLine row, VoiceNote voice)
    {
        note = voice;
        var message = row.Message;
        var light = row.Ink == Brushes.White;
        toggleIcon = Symbol(Glyph.Play, 16, light ? Purple : Brushes.White, true);
        toggle = new Button
        {
            Name = "VoiceToggle", Classes = { "cover" }, Width = 30, Height = 30,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new Border
            {
                Background = light ? Brushes.White : Purple, Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                Child = toggleIcon
            }
        };
        toggle.Click += (_, _) => VoicePlayback.Toggle(note);
        status = Label("", 12, row.Ink, true);
        status.Name = "VoiceStatus";
        progress = new ProgressBar
        {
            // Fluent's default minimum width is wider than the entire voice bubble.
            Name = "VoiceProgress", Minimum = 0, Maximum = 1, MinWidth = 0, MinHeight = 0,
            Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(light ? Colors.White : Color.Parse("#6249C6"), .22),
            Foreground = light ? Brushes.White : Purple
        };
        var center = new StackPanel
        {
            Spacing = 4, Background = Brushes.Transparent, Cursor = Hand, ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center, Children = { status, progress }
        };
        center.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(center).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(progress);
            if (note.CanSeek && point.Y >= -5 && progress.Bounds.Width > 0)
            {
                e.Pointer.Capture(center);
                dragging = true;
                progress.Value = Math.Clamp(point.X / progress.Bounds.Width, 0, 1);
            }
            else VoicePlayback.Toggle(note);
            e.Handled = true;
        };
        center.PointerMoved += (_, e) =>
        {
            if (dragging && progress.Bounds.Width > 0)
                progress.Value = Math.Clamp(e.GetPosition(progress).X / progress.Bounds.Width, 0, 1);
        };
        center.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            VoicePlayback.Seek(note, progress.Value);
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        center.PointerCaptureLost += (_, _) => { dragging = false; Refresh(); };
        var save = new Button
        {
            Name = "VoiceDownload", Width = 28, Height = 30, Classes = { "cover" },
            Content = Symbol(Glyph.ArrowDownload, 18, row.Ink), VerticalAlignment = VerticalAlignment.Center
        };
        Describe(save, Appearance.English ? "Download voice note" : "下载语音");
        save.Click += (_, _) =>
        {
            if (!StartupProbe.Active)
                MediaHub.Download($"{message.Sender} · {message.TimeLabel}", note.Url);
        };
        Child = Row("30,*,28", toggle, center, save);
        Width = 194;
        Height = 32;
        AttachedToVisualTree += (_, _) => { note.Changed += Refresh; Refresh(); };
        DetachedFromVisualTree += (_, _) => note.Changed -= Refresh;
        Refresh();
    }

    private static void Describe(Button button, string text)
    {
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, text);
    }

    private void Refresh()
    {
        if (shown != note.State)
        {
            shown = note.State;
            var (icon, tip) = note.State switch
            {
                VoiceState.Loading => (Glyph.Dismiss, Appearance.English ? "Cancel loading" : "取消加载"),
                VoiceState.Playing => (Glyph.Pause, Appearance.English ? "Pause voice note" : "暂停语音"),
                VoiceState.Paused => (Glyph.Play, Appearance.English ? "Resume voice note" : "继续播放语音"),
                VoiceState.Failed or VoiceState.Unavailable => (Glyph.ArrowClockwise, Appearance.English ? "Retry voice note" : "重试播放语音"),
                _ => (Glyph.Play, Ui.L("播放语音"))
            };
            toggleIcon.Icon = icon;
            Describe(toggle, tip);
            progress.IsIndeterminate = note.State == VoiceState.Loading;
        }
        if (!dragging) progress.Value = note.Duration > 0 ? Math.Clamp((double)note.Elapsed / note.Duration, 0, 1) : 0;
        static string Time(long ms) => $"{ms / 60_000}:{ms / 1000 % 60:00}";
        string duration = note.Duration > 0 ? Time(note.Duration) : "--:--";
        status.Text = note.State switch
        {
            VoiceState.Loading => Appearance.English ? "Loading…" : "正在加载…",
            VoiceState.Unavailable => Appearance.English ? "Audio unavailable" : "请检查音频组件",
            VoiceState.Failed => Appearance.English ? "Failed · Retry" : "播放失败，点击重试",
            VoiceState.Idle => (Appearance.English ? "Voice · " : "语音 · ") + duration,
            _ => $"{Time(note.Elapsed)} / {duration}"
        };
    }
}
