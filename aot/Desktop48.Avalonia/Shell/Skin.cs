using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Desktop48;

/// <summary>Code-drawn controls and XAML share the same mutable brushes. A palette change
/// invalidates paint in place, without rebuilding the current page or leaving a channel.</summary>
internal static class Skin
{
    private sealed record InkPair(string Key, string Day, string Night)
    {
        internal readonly SolidColorBrush Brush = new(Color.Parse(Day));
    }

    private static readonly InkPair[] Colors =
    [
        new("Ink","#242337","#F1F0FB"), new("Muted","#6C6A82","#B8B7D1"),
        new("Accent","#7053E7","#C1ABFF"), new("CanvasBrush","#F5F5FC","#13141F"),
        new("Surface","#FFFFFF","#202130"), new("Line","#E6E5F1","#35374C"),
        new("Soft","#F0ECFF","#393255"), new("Pressed","#E8E2FF","#483D71"),
        new("Hover","#F5F2FF","#30304B"), new("ControlFill","#F7F7FB","#191A28"),
        new("SelectedInk","#5846D8","#C6B8FF"), new("Quiet","#86849E","#A4A1BA"),
        new("Risk","#BE3956","#FF97B4"), new("RiskFill","#FFF1F3","#48283A"),
        new("QuoteFill","#EAEAF4","#303144"), new("CardLine","#E4E3F0","#414158"),
        new("ChatPeer","#EBEDF6","#2B2D40"), new("ChatHost","#D2F5EE","#173F40"),
        new("ChatLilac","#E8E1FF","#3B3057"), new("ChatPeach","#FFE8D9","#493341"),
        new("ChatSea","#DBEEFF","#263D59"), new("ChatRose","#F9E2EF","#452D46"),
        new("ChatMeta","#575973","#C2C4DD")
    ];
    internal static SolidColorBrush Ink => Colors[0].Brush;
    internal static SolidColorBrush Muted => Colors[1].Brush;
    internal static SolidColorBrush Accent => Colors[2].Brush;
    internal static SolidColorBrush Canvas => Colors[3].Brush;
    internal static SolidColorBrush Surface => Colors[4].Brush;
    internal static SolidColorBrush Line => Colors[5].Brush;
    internal static SolidColorBrush Soft => Colors[6].Brush;
    internal static SolidColorBrush Hover => Colors[8].Brush;
    internal static SolidColorBrush SelectedInk => Colors[10].Brush;
    internal static SolidColorBrush ControlFill => Colors[9].Brush;
    internal static SolidColorBrush RiskFill => Colors[13].Brush;
    internal static SolidColorBrush Risk => Colors[12].Brush;
    internal static SolidColorBrush CardLine => Colors[15].Brush;

    internal static SolidColorBrush ChatPeer => Colors[16].Brush;
    internal static SolidColorBrush ChatHost => Colors[17].Brush;
    internal static SolidColorBrush ChatSpecial(int style) => Colors[18+style%4].Brush;

    internal static void Install(Application app)
    {
        if (Appearance.English)
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture;
        }
        foreach (var color in Colors) app.Resources[color.Key] = color.Brush;
        FontFamily? activeFont = null;
        bool? activeDark = null;
        void Apply()
        {
            if (activeFont != Appearance.Font)
                app.Resources["UiFont"] = activeFont = Appearance.Font;
            var night = Appearance.Dark;
            if (activeDark == night) return;
            activeDark = night;
            foreach (var pair in Colors) pair.Brush.Color = Color.Parse(night ? pair.Night : pair.Day);
            app.Resources["HeaderStart"] = Color.Parse(night ? "#203339" : "#ECFBF4");
            app.Resources["HeaderMid"] = Color.Parse(night ? "#232B40" : "#F4F8FF");
            app.Resources["HeaderEnd"] = Color.Parse(night ? "#312C46" : "#F7F4FF");
            app.Resources["PlayerBarStart"] = Color.Parse(night ? "#24243A" : "#F8F8FE");
            app.Resources["PlayerBarEnd"] = Color.Parse(night ? "#151520" : "#FFFFFF");
            app.Resources["DetailFill"] = Color.Parse(night ? "#202130" : "#FFFFFF");
            app.RequestedThemeVariant = night ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        Apply();
        Appearance.Changed += Apply;
    }
}
