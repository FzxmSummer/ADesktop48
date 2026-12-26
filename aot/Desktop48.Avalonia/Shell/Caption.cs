using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal static class Caption
{
    internal static Button Button(Glyph icon, string label, Action click, bool dark = false, bool close = false)
    {
        var glyph = new FluentIcon { Icon = icon, FontSize = 16 };
        var b = new Button
        {
            Width = 38, Height = 32, Content = glyph, Padding = new Thickness(0), CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = dark ? Brushes.White : Skin.Muted
        };
        b.Resources["ButtonBackgroundPointerOver"] = close || dark ? Brush.Parse(close ? "#E13F5C" : "#363548") : Skin.Hover;
        b.Resources["ButtonForegroundPointerOver"] = close || dark ? Brushes.White : Skin.SelectedInk;
        b.Resources["ButtonBackgroundPressed"] = close || dark ? Brush.Parse(close ? "#BD2C49" : "#434057") : Skin.Soft;
        b.Resources["ButtonForegroundPressed"] = b.Resources["ButtonForegroundPointerOver"];
        b.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        b.Resources["ButtonForegroundDisabled"] = Brush.Parse(dark ? "#88849B" : "#B8B4CE");
        Describe(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    internal static void Describe(Button button, string title)
    {
        AutomationProperties.SetName(button, title);
        ToolTip.SetTip(button, title);
    }

    // Button presses are handled by buttons. The rest of the title area behaves as a drag handle.
    internal static StackPanel Install(Window window, Control area, bool dark = false)
    {
        window.WindowDecorations = WindowDecorations.BorderOnly;
        void Toggle() => window.WindowState = window.WindowState == WindowState.Maximized
            ? WindowState.Normal : WindowState.Maximized;
        var min = Button(Glyph.Subtract, Ui.L("最小化"), () => window.WindowState = WindowState.Minimized, dark);
        var max = Button(Glyph.Square, Ui.L("最大化"), Toggle, dark);
        var close = Button(Glyph.Dismiss, Ui.L("关闭"), () => window.Close(), dark, true);
        void Sync()
        {
            bool full = window.WindowState == WindowState.Maximized;
            ((FluentIcon)max.Content!).Icon = full ? Glyph.SquareMultiple : Glyph.Square;
            Describe(max, full ? Ui.L("还原") : Ui.L("最大化"));
        }
        Sync();
        window.PropertyChanged += (_, e) => { if (e.Property == Window.WindowStateProperty) Sync(); };
        area.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(area).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            if (e.ClickCount == 2) Toggle();
            else window.BeginMoveDrag(e);
            e.Handled = true;
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { min, max, close } };
    }
}
