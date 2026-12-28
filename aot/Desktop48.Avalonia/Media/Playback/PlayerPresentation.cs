using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private const int HideDelay = 2600;
    // Mouse events over video belong to the decoder's child HWND. Only sample the cursor
    // while this player is in the foreground. No global input hooks are installed.
    private readonly DispatcherTimer _edge = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private Point? _lastPointer;
    private long _hideAfter;
    private WindowState _priorState;
    private int _barInset;
    private bool _paused, _keyboardTools, _fullKeyDown, _volumeDrag;
    private bool CanAutoHide => _ready && !_audio && WindowState != WindowState.Minimized;

    [DllImport("user32")]
    private static extern bool GetCursorPos(out PixelPoint position);

    private void InstallPresentation()
    {
        _edge.Tick += UpdateControls;
        ControlsBar.SizeChanged += (_, _) => AlignOverlay();
        Video.SizeChanged += (_, _) => AlignOverlay();
        // Win32 clips the owner's paint to exclude child HWNDs. NativeControlHost moves
        // the viewport after Avalonia renders, so a bar painted before that move can be
        // discarded. Repaint the newly exposed strip once the final HWND bounds apply.
        Video.ViewportChanged += QueueBarRepaint;
        Activated += (_, _) =>
        {
            if (!CanAutoHide || _closed) return;
            RevealControls();
            SyncPointerTimer();
        };
        Deactivated += (_, _) =>
        {
            _edge.Stop();
            _lastPointer = null;
            _fullKeyDown = false;
            if (CanAutoHide && !_paused && !_seeking && !_volumeDrag && Options.Flyout?.IsOpen != true)
                ShowTransport(false);
        };
        PropertyChanged += (_, e) =>
        {
            if (_closed || e.Property != WindowStateProperty) return;
            if (WindowState != WindowState.Normal) _sizeChosen = true;
            if (_mini!=null && WindowState is WindowState.Maximized or WindowState.FullScreen)
                LeaveMini(restoreState:false);
            if (WindowState == WindowState.Minimized)
            {
                CloseLayer();
                _orbit.Stop();
                _edge.Stop();
                ControlsBar.IsVisible = false;
                return;
            }
            // Follow shell-initiated changes (restore, snap, switch displays) as well as F11.
            if (!_fullscreen && WindowState == WindowState.FullScreen && e.OldValue is WindowState previous &&
                previous is WindowState.Normal or WindowState.Maximized)
                _priorState = previous;
            SetPresentation(WindowState);
            QueueDraw();
            if (Spinner.IsVisible && _feed.Animate && !StartupProbe.Active) _orbit.Start();
            SyncPointerTimer();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F11)
            {
                if (_fullKeyDown) { e.Handled = true; return; }
                _fullKeyDown = true;
            }
            if (e.Key == Key.F6)
            {
                RevealControls();
                _keyboardTools = !ControlsBar.IsKeyboardFocusWithin;
                if (_keyboardTools) (StartStop.IsEnabled ? StartStop : Screen).Focus(NavigationMethod.Tab);
                else Stage.Focus();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab) _keyboardTools = true;
            // A mouse click on Record, Download or Full screen must not re-trigger
            // that action on the next Space. Tab/F6 still expose standard button keys.
            if (e.Key == Key.Space && !_keyboardTools && ControlsBar.IsKeyboardFocusWithin && StartStop.IsEnabled)
            {
                RevealControls();
                PlayClick(sender: this, e);
                e.Handled = true;
                return;
            }
            if (ChatHost.IsKeyboardFocusWithin && e.Key is not (Key.F11 or Key.Escape or Key.Tab)) return;
            RevealControls();
        }, RoutingStrategies.Tunnel, true);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.F11) _fullKeyDown = false; }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, (_, _) => { _keyboardTools = false; RevealControls(); },
            RoutingStrategies.Tunnel, true);
        Volume.AddHandler(PointerPressedEvent, (_, _) => _volumeDrag = true, RoutingStrategies.Tunnel, true);
        Volume.AddHandler(PointerReleasedEvent, (_, _) => _volumeDrag = false, RoutingStrategies.Bubble, true);
        Volume.PointerCaptureLost += (_, _) => _volumeDrag = false;
        Seek.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (JumpKey(e.Key)) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ControlsBar.AddHandler(PointerWheelChangedEvent, (_, _) => RevealControls(), RoutingStrategies.Tunnel, true);
        Caption.Describe(Speed, Ui.L("切换播放速度"));
        AutomationProperties.SetName(ControlsBar, Appearance.English ? "Playback controls, F6" : "播放控制栏，F6");
    }

    private static WindowState ReturnState(WindowState before) =>
        before == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;

    private void ScreenClick(object? sender, RoutedEventArgs e)
    {
        if (_closed || WindowState == WindowState.Minimized) return;
        if (_mini!=null) LeaveMini();
        if (!_fullscreen) _priorState = ReturnState(WindowState);
        // Let Avalonia restore the native placement, including the pre-maximize size and
        // monitor DPI. Writing Width/Height after the transition corrupts those bounds.
        WindowState = _fullscreen ? _priorState : WindowState.FullScreen;
        SetPresentation(WindowState);
    }

    private void SetPresentation(WindowState state)
    {
        bool full = state == WindowState.FullScreen;
        if (_fullscreen == full)
        {
            RevealControls();
            return;
        }
        _fullscreen = full;
        _lastPointer = null;
        _keyboardTools = false;
        TopBar.IsVisible = !full;
        ControlsBar.IsVisible = true;
        VisualButton(Screen, full ? Glyph.FullScreenMinimize : Glyph.FullScreenMaximize,
            full ? Ui.L("退出全屏   Esc") : Ui.L("全屏   F11"), full ? Ui.L("退出全屏") : null);
        if (ChatHost.IsVisible) Caption.Describe(ChatToggle, full ? Ui.L("收起互动") : Ui.L("收起互动   Esc"));
        RevealControls();
        Compact(Layout.Bounds.Width > 0 ? Layout.Bounds.Width : Bounds.Width);
        Fit();
        QueueBarRepaint();
    }

    private double PresentationWidth(double width)
    {
        double chat = ChatHost.IsVisible ? ChatHost.Width : 0;
        ControlsBar.Margin = new Thickness(0, 0, chat, 0);
        SyncPointerTimer();
        return Math.Max(0, width - chat);
    }

    private void SyncPointerTimer()
    {
        bool needed = CanAutoHide && !_paused && !_closed && IsActive && !StartupProbe.Active;
        if (needed && !_edge.IsEnabled) _edge.Start();
        else if (!needed) _edge.Stop();
    }

    private void SizeTransport(double available)
    {
        bool wide = _fullscreen && available >= 970;
        bool spacious = wide && available >= (Appearance.English ? 1270 : 1150);
        ControlsBar.Padding = wide ? new Thickness(Math.Clamp(available * .021, 20, 52), 9, Math.Clamp(available * .021, 20, 52), 12)
            : new Thickness(15, 8, 15, 10);
        Transport.Height = wide ? 50 : 39;
        TransportLeft.Spacing = wide ? 8 : 5;
        TransportRight.Spacing = wide ? 8 : 4;
        StartStop.Width = StartStop.Height = wide ? 46 : 36;
        StartStop.CornerRadius = new CornerRadius(wide ? 23 : 18);
        foreach (var button in new[] { Sound, Speed, CommentsButton, Options, ChatToggle, Save, Screen })
        {
            button.Height = wide ? 42 : 34;
            button.MinWidth = wide ? 42 : 34;
            if (Source.Live) button.Padding = new Thickness(button == Options ? 4 : button == Sound || button == Screen ? 5 : 9, 0);
        }
        Clock.FontSize = wide ? 16 : 14;
        Status.TextAlignment = wide ? TextAlignment.Center : TextAlignment.Left;
        FullInfo.IsVisible = spacious;
        VolumeNumber.IsVisible = wide && available >= 1120;
        if (Screen.Content is StackPanel tools) tools.Children[1].IsVisible = spacious;
        if (Source.Live) ArrangeLiveTools(available);
        FitQuality(available);
        AlignOverlay();
    }

    private void ArrangeLiveTools(double width)
    {
        bool narrow = width < 540;
        bool tiny = width < 324;
        bool mini=_mini!=null;
        bool smallTitle = !_fullscreen && (mini || width < 700);
        bool slim=Layout.Bounds.Width<390;
        Pin.IsVisible=!slim;
        foreach (var button in new[]{Snapshot,Mini,Pin})
        {
            button.MinWidth=slim ? 27 : smallTitle ? 30 : 34;
            button.Padding=default;
        }
        CompactMeta.IsVisible = smallTitle;
        Badge.IsVisible = !smallTitle;
        Audience.IsVisible = !smallTitle && !string.IsNullOrWhiteSpace(Popularity.Text);
        HostPortrait.IsVisible = !smallTitle || Layout.Bounds.Width >= 408;
        DragArea.ColumnSpacing = smallTitle ? 6 : 10;
        DragArea.Margin = new Thickness(smallTitle ? 9 : 14,0,0,0);
        Heading.FontSize = smallTitle ? 13 : 15;
        TopBar.Margin = new Thickness(0,0,smallTitle ? 4 : 8,0);
        CaptionHost.Margin = new Thickness(smallTitle ? 2 : 7,0,0,0);
        CaptionHost.Padding = new Thickness(smallTitle ? 2 : 5,0,0,0);
        if (CaptionHost.Child is StackPanel caption)
            foreach (var child in caption.Children) child.Width = slim ? 26 : smallTitle ? 30 : 38;
        if (mini)
        {
            HostPortrait.IsVisible=false;
            Transport.Height=32;
            ControlsBar.Padding=new Thickness(5,4);
            StartStop.Width=StartStop.Height=30;
            TransportLeft.Spacing=TransportRight.Spacing=1;
            foreach (var button in new[]{Sound,CommentsButton,Options,ChatToggle,Save,Screen})
            {
                button.Height=30;
                button.MinWidth=29;
                button.Padding=new Thickness(2,0);
            }
            StatusDot.IsVisible=Clock.IsVisible=Volume.IsVisible=TransportDivider.IsVisible=false;
            Transport.ColumnSpacing=0;
            return;
        }

        // One stable row even in a phone-shaped window. Keep the same buttons,
        // keyboard actions and flyouts. Move live metadata to the title area.
        StatusDot.IsVisible = Clock.IsVisible = !smallTitle && !narrow;
        TransportDivider.IsVisible = !narrow;
        Volume.IsVisible = !tiny;
        Transport.ColumnSpacing = narrow ? 0 : 8;
        if (!narrow) return;
        ControlsBar.Padding = new Thickness(tiny ? 4 : 9, 8, tiny ? 4 : 9, 10);
        TransportLeft.Spacing = TransportRight.Spacing = tiny ? 1 : 3;
        StartStop.Width = StartStop.Height = tiny ? 32 : 36;
        Volume.Width = Math.Clamp(width - 305, 44, 96);
        foreach (var button in new[] { Sound, CommentsButton, Options, ChatToggle, Save, Screen })
        {
            button.MinWidth = tiny ? 31 : 34;
            button.Padding = new Thickness(3,0);
        }
    }

    private void RevealControls()
    {
        if (WindowState == WindowState.Minimized) return;
        _hideAfter = Environment.TickCount64 + HideDelay;
        ShowTransport(true);
    }

    private void ShowTransport(bool visible)
    {
        visible = WindowState != WindowState.Minimized && (visible || !CanAutoHide);
        if (ControlsBar.IsVisible == visible) return;
        if (!visible && ControlsBar.IsKeyboardFocusWithin) Stage.Focus();
        ControlsBar.IsVisible = visible;
        AlignOverlay();
        if (visible) QueueBarRepaint();
    }

    private bool _barPaintPending;
    private void QueueBarRepaint()
    {
        if (_closed || _barPaintPending || !ControlsBar.IsVisible || !IsVisible) return;
        _barPaintPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _barPaintPending = false;
            if (_closed || !IsVisible || !ControlsBar.IsEffectivelyVisible || WindowState == WindowState.Minimized) return;
            ControlsBar.InvalidateVisual();
            if (this.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == 0 ||
                ControlsBar.TranslatePoint(default, this) is not { } origin) return;
            var dirty = new BarRectangle
            {
                Left = (int)Math.Floor(origin.X * RenderScaling), Top = (int)Math.Floor(origin.Y * RenderScaling),
                Right = (int)Math.Ceiling((origin.X + ControlsBar.Bounds.Width) * RenderScaling),
                Bottom = (int)Math.Ceiling((origin.Y + ControlsBar.Bounds.Height) * RenderScaling)
            };
            // RDW_INVALIDATE | RDW_NOERASE | RDW_NOCHILDREN. No recursive video paints.
            RedrawWindow(hwnd, ref dirty, 0, 0x0001 | 0x0020 | 0x0040);
        }, DispatcherPriority.Loaded);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BarRectangle { internal int Left, Top, Right, Bottom; }

    [DllImport("user32")]
    private static extern bool RedrawWindow(nint hwnd, ref BarRectangle area, nint region, uint flags);

    private void UpdateControls(object? sender, EventArgs e)
    {
        if (_closed || !CanAutoHide || !IsActive || WindowState == WindowState.Minimized)
        {
            _edge.Stop();
            return;
        }
        Point? pointer = GetCursorPos(out var mouse) ? this.PointToClient(mouse) : null;
        UpdateVisibility(Environment.TickCount64, pointer);
    }

    private void UpdateVisibility(long now, Point? pointer)
    {
        if (!CanAutoHide) { ShowTransport(true); return; }
        double right = Layout.Bounds.Width - ControlsBar.Margin.Right;
        bool inside = pointer is { X: >= 0, Y: >= 0 } p && p.X <= right && p.Y <= Layout.Bounds.Height;
        if (!inside) pointer = null;
        bool moved = pointer is { } point && (_lastPointer is not { } previous ||
            Math.Abs(point.X - previous.X) + Math.Abs(point.Y - previous.Y) > 2);
        if (moved || pointer == null) _lastPointer = pointer;
        bool hover = pointer is { } current && current.Y >= Layout.Bounds.Height -
            (ControlsBar.IsVisible ? ControlsBar.Bounds.Height : 12);
        if (!_ready || _paused || _audio || _seeking || _jump != null || _volumeDrag || Options.Flyout?.IsOpen == true ||
            _keyboardTools && ControlsBar.IsKeyboardFocusWithin || moved || hover)
            _hideAfter = now + HideDelay;
        ShowTransport(now < _hideAfter);
    }

    private void AlignOverlay()
    {
        if (_closed || Stage.Bounds.Width <= 0 || Stage.Bounds.Height <= 0) return;
        double zoom = _mini!=null ? .87 : !_fullscreen ? 1 : Math.Clamp(Math.Min(Stage.Bounds.Width / 1050, Stage.Bounds.Height / 660), 1, 1.42);
        double obstruction = ControlsBar.IsVisible ? ControlsBar.Bounds.Height : 0;
        double width = _ready && !_audio ? Video.Width : Stage.Bounds.Width;
        double height = _ready && !_audio ? Video.Height : Stage.Bounds.Height;
        double letterbox = Math.Max(0, (Stage.Bounds.Height - height) / 2);
        double inset = Math.Max(0, obstruction - letterbox);
        _barInset = (int)Math.Ceiling(inset * RenderScaling);
        Video.InsetPixels = _ready && !_audio ? _barInset : 0;
        Canvas.Magnification = zoom;
        _feed.Portrait=height>width;
        if (_autoRows)
        {
            _feed.Rows=_mini!=null ? 2 : _feed.Portrait ? 3 : 4;
            if (_rowSlider!=null) _rowSlider.Value=_feed.Rows;
        }
        bool top=_feed.Top;
        Canvas.VerticalAlignment=top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Canvas.MaxWidth = top ? width : 430 * zoom;
        Canvas.MaxHeight = (top ? _feed.BandHeight : 285) * zoom;
        Canvas.Width = Math.Min(Canvas.MaxWidth, width);
        Canvas.Height = Math.Min(Canvas.MaxHeight, top ? height*.32 : Math.Max(0,height-inset)*.49);
        Canvas.Margin = new Thickness(Math.Max(0,(Stage.Bounds.Width-width)/2),top ? letterbox : 0,0,top ? 0 : letterbox+inset);
        Canvas.InvalidateVisual();
        QueueDraw();
    }
}
