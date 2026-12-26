using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Desktop48.Members;

// Use the same themed buttons and routed events as the app on the isolated UI fixture.
internal static class SheetChecks
{
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void KeyPress(Control c, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        c.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static Button FirstRanking(Control page) => page.GetVisualDescendants()
        .OfType<ListBoxItem>().First().GetVisualDescendants().OfType<Button>().First();

    internal static void Run(UserControl view, Action<bool, string> check, Action layout, Action<string> save)
    {
        var host = (SheetPage)view.Content!;
        var page = host.Children[0];
        var layer = host.Children[1];
        var initialNavigation = KeyboardNavigation.GetTabNavigation(page);
        Button Tool(string label) => page.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == Ui.L(label));
        void Exercise(Button source, string name, bool clickOutside)
        {
            var bounds = source.Bounds;
            source.Focus();
            Click(source);
            save(name);
            var outside = layer.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SheetDismiss");
            var card = layer.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SheetCard");
            var close = card.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) is { } text &&
                (text == Ui.L("关闭  Esc") || text == Ui.L("关闭")));
            check(host.IsOpen && source.IsEffectivelyEnabled && page.IsEffectivelyEnabled && source.Bounds == bounds &&
                outside.Background is ISolidColorBrush { Color.A: 0 } && card.Background is ISolidColorBrush { Color.A: 255 },
                name+" keeps the page enabled, undimmed and stationary behind an opaque card");
            KeyPress(close, Key.F, KeyModifiers.Control);
            check(!page.IsHitTestVisible && outside.IsHitTestVisible && outside.Bounds.Size == page.Bounds.Size &&
                KeyboardNavigation.GetTabNavigation(layer) == KeyboardNavigationMode.Cycle &&
                KeyboardNavigation.GetTabNavigation(page) == KeyboardNavigationMode.None && !page.IsKeyboardFocusWithin,
                name+" isolates pointer, search shortcut and keyboard navigation");
            if (clickOutside)
            {
                using var pointer = new Pointer(42, PointerType.Mouse, true);
                var press = new PointerPressedEventArgs(outside, pointer, host, new Point(18, 24), 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
                outside.RaiseEvent(press);
                check(press.Handled, name+" consumes outside press without replaying it on the page");
            }
            else KeyPress(close, Key.Escape);
            layout();
            check(!host.IsOpen && page.IsHitTestVisible && KeyboardNavigation.GetTabNavigation(page) == initialNavigation &&
                layer.GetVisualChildren().Count() == 0 && source.Bounds == bounds,
                name+" dismisses and restores the same page and tab order");
        }

        if (view is MembersView)
        {
            Exercise(page.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("memberTile")), "People-profile", true);
            Exercise(Tool("本地名单"), "People-local", false);
            Exercise(Tool("数据看板"), "People-stats", true);
        }
        else if (view is ElectionsView)
        {
            Exercise(FirstRanking(page), "Ranks-history", false);
            var year = page.GetVisualDescendants().OfType<ComboBox>().Single();
            int original = year.SelectedIndex;
            Click(FirstRanking(page));
            layout();
            var other = layer.GetVisualDescendants().OfType<Button>()
                .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                    int.TryParse(t.Text, out int value) && value is >= 2014 and < 2100 && t.Text != year.SelectedItem?.ToString()));
            Click(other);
            layout();
            check(!host.IsOpen && year.SelectedIndex != original && page.IsHitTestVisible,
                "A previous election remains reachable from the history sheet");
            year.SelectedIndex = original;
            layout();
        }
    }

    internal static void Fullscreen(MainWindow window, Action<bool, string> check, Action layout)
    {
        var host = (SheetPage)window.ActivePage!.Content!;
        Click(FirstRanking(host));
        layout();
        bool opened = host.IsOpen;
        KeyPress(window, Key.Escape);
        layout();
        check(opened && !host.IsOpen && window.WindowState == WindowState.FullScreen,
            "Escape closes the visible history sheet before leaving fullscreen");
        Click(FirstRanking(host));
        layout();
        window.DismissOutside(host.Children[1]);
        bool kept = host.IsOpen;
        window.DismissOutside(window.ActivePage);
        check(kept && !host.IsOpen && host.Bounds.Width < window.ActivePage.Bounds.Width,
            "Blank margins beyond the centered content close the sheet on wide screens");
    }
}
