using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private const double MiniSide=264, MiniHeader=42;
    private sealed record NormalPlacement(PixelPoint Position,Size Size,Size Minimum,WindowState State,
        bool Pinned,bool Chat,double AddedWidth);
    private NormalPlacement? _mini;

    private void MiniButton()
    {
        var active=_mini!=null;
        Mini.Classes.Set("on",active);
        VisualButton(Mini,active ? Glyph.ArrowExpand : Glyph.PictureInPicture,
            active ? Appearance.English ? "Restore window   F9" : "恢复窗口   F9" :
                     Appearance.English ? "Mini player   F9" : "小窗模式   F9");
    }

    private void MiniClick(object? sender,RoutedEventArgs e)
    {
        if (_closed || !Source.Live || WindowState==WindowState.Minimized || _mini==null && !_ready) return;
        if (_mini!=null) { LeaveMini(); return; }
        if (Placement() is not { } screen) return;
        var previous=_fullscreen ? _priorState : WindowState;
        if (WindowState!=WindowState.Normal) WindowState=WindowState.Normal;
        _mini=new(Position,new Size(Width,Height),new Size(MinWidth,MinHeight),previous,
            Topmost,ChatHost.IsVisible,_addedChatWidth);
        _sizeChosen=true;
        TopBar.Height=MiniHeader;
        if (!Topmost) PinClick(null,new RoutedEventArgs());
        if (ChatHost.Child is LiveChatPanel chat)
        {
            chat.SetCompact(true);
            SetChatOpen(true);
        }
        MinHeight=246;
        MinWidth=NarrowestLive+(ChatHost.IsVisible ? MiniSide : 0);
        var size=MiniSize(_ratio,screen.Available,ChatHost.IsVisible);
        Width=size.Width;
        Height=size.Height;
        MiniButton();
        Compact(size.Width);
        RevealControls();
        Position=MiniCorner(screen.Area,screen.Trim,screen.Scale,size);
    }

    private static Size MiniSize(double ratio,Size room,bool chat)
    {
        if (ratio<=0) ratio=16d/9;
        double side=chat ? MiniSide : 0;
        double h=Math.Min(ratio<1 ? 440 : 270,room.Height-MiniHeader);
        double w=Math.Max(NarrowestLive,Math.Min(Math.Min(440,room.Width-side),Math.Round(h*ratio)));
        return new(w+side,Math.Max(chat ? 300 : 246,MiniHeader+Math.Min(h,Math.Round(w/ratio))));
    }

    private static PixelPoint MiniCorner(PixelRect area,Size trim,double scale,Size size) =>
        new(Math.Max(area.X,area.Right-(int)Math.Ceiling((size.Width+trim.Width+16)*scale)),
            Math.Max(area.Y,area.Bottom-(int)Math.Ceiling((size.Height+trim.Height+16)*scale)));

    private void LeaveMini(bool restoreState=true)
    {
        if (_mini is not { } previous) return;
        if (ChatHost.Child is LiveChatPanel chat) chat.SetCompact(false);
        SetChatOpen(previous.Chat && ChatHost.Child!=null);
        _mini=null;
        Mini.IsEnabled=_ready;
        TopBar.Height=56;
        MinWidth=previous.Minimum.Width;
        MinHeight=previous.Minimum.Height;
        _addedChatWidth=previous.AddedWidth;
        if (previous.Pinned!=Topmost) PinClick(null,new RoutedEventArgs());
        Width=previous.Size.Width;
        Height=previous.Size.Height;
        Position=previous.Position;
        MiniButton();
        Compact(Width);
        RevealControls();
        if (restoreState) WindowState=previous.State;
    }

    private void MiniSidebar(bool open)
    {
        if (open==ChatHost.IsVisible) return;
        double delta=open ? MiniSide : -MiniSide;
        MinWidth=NarrowestLive+(open ? MiniSide : 0);
        if (Placement() is not { } screen) return;
        Width=Math.Max(MinWidth,Math.Min(screen.Available.Width,Width+delta));
        Position=new PixelPoint(Math.Max(screen.Area.X,Position.X-(int)Math.Round(delta*screen.Scale)),Position.Y);
    }
}
