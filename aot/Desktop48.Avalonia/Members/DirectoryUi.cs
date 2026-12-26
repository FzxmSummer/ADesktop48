using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Automation;
using Avalonia.VisualTree;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Members;

// Typed templates keep both lists virtualized without reflective bindings in Native AOT.
internal static class DirectoryUi
{
    internal static readonly IBrush Ink = Skin.Ink;
    internal static readonly IBrush Accent = Skin.Accent;
    internal static readonly IBrush Muted = Skin.Muted;
    internal static readonly IBrush Soft = Skin.Soft;
    internal static readonly IBrush DividerBrush = Skin.Line;

    internal static FluentIcon Symbol(Glyph icon, int size = 17, IBrush? color = null, bool filled = false) => new()
    {
        Icon = icon, IconVariant = filled ? IconVariant.Filled : IconVariant.Regular, FontSize = size,
        Foreground = color ?? Accent, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center
    };

    internal static Button Tool(Glyph icon, string title, Action action, bool caption = false, bool primary = false)
    {
        var button = ActionButton("", action);
        button.Classes.Add("iconTool");
        var image = Symbol(icon, 17, primary ? Brushes.White : Accent);
        if (primary) button.Classes.Add("primary");
        button.Content = caption ? Row("Auto,Auto", image, Label(title, 13, primary ? Brushes.White : Ink)) : image;
        button.Padding = new Thickness(caption ? 12 : 8, 7);
        ToolTip.SetTip(button, title);
        AutomationProperties.SetName(button, title);
        return button;
    }

    internal static Border MemberSwitch(bool ranks, Action toggle)
    {
        var tabs = new FeedTabs([(Appearance.English ? "Directory" : "成员名录",Glyph.PeopleTeam),
            (Appearance.English ? "Elections" : "历届总选",Glyph.Trophy)], i =>
            {
                if ((i == 1) != ranks) toggle();
            }) { Name = "MemberSections" };
        tabs.SetPadding(12);
        tabs.Select(ranks ? 1 : 0);
        return new Border { Background=Skin.Surface, BorderBrush=DividerBrush, BorderThickness=new Thickness(1),
            Padding=new Thickness(4), CornerRadius=new CornerRadius(24), Child=tabs, VerticalAlignment=VerticalAlignment.Center };
    }

    internal static Border PanelCard(Control child, double padding = 14) => new()
    {
        Classes = { "card" }, CornerRadius = new CornerRadius(14), Padding = new Thickness(padding), Child = child
    };

    internal static Border Roundel(Glyph symbol, int size = 36) => new()
    {
        Child = Symbol(symbol, size / 2), Width = size, Height = size,
        Background = Soft, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(size / 3.0)
    };

    internal static TextBox SearchField(string hint)
    {
        var text = new TextBox { Classes = { "search" }, PlaceholderText = hint, MaxLength = 80 };
        var icon = Symbol(Glyph.Search, 17, Muted);
        icon.Margin = new Thickness(12, 0, 0, 0);
        text.InnerLeftContent = icon;
        var clear = Tool(Glyph.Dismiss, Ui.L("清空搜索"), () => { text.Clear(); text.Focus(); });
        clear.Classes.Add("clearSearch");
        clear.Focusable = clear.IsVisible = false;
        clear.Padding = new Thickness(0);
        clear.Content = Symbol(Glyph.Dismiss, 14, Muted);
        text.InnerRightContent = clear;
        text.TextChanged += (_, _) => clear.IsVisible = !string.IsNullOrEmpty(text.Text);
        AutomationProperties.SetName(text, hint);
        ToolTip.SetTip(text, hint + "   Ctrl + F");
        return text;
    }

    internal static StackPanel EmptyState(Glyph symbol, string message, string? action = null, Action? click = null)
    {
        var icon = Roundel(symbol, 48);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = Column(icon, Label(message, 14, Muted));
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Spacing = 12;
        if (action != null && click != null)
        {
            var button = ActionButton(action, click);
            button.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(button);
        }
        return panel;
    }

    internal static TextBlock Label(string text, double size = 13, IBrush? color = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Ink,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    internal static TextBlock Paragraph(string text, IBrush? color = null) => new()
    {
        Text = text, FontSize = 14, Foreground = color ?? Ink, LineHeight = 25, TextWrapping = TextWrapping.Wrap
    };

    internal static Grid Row(string columns, params Control[] controls)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 9 };
        for (var i = 0; i < controls.Length; i++) { Grid.SetColumn(controls[i], i); row.Children.Add(controls[i]); }
        return row;
    }

    internal static Grid Rows(string heights, params Control[] controls)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(heights), RowSpacing = 13 };
        for (var i = 0; i < controls.Length; i++) { Grid.SetRow(controls[i], i); grid.Children.Add(controls[i]); }
        return grid;
    }

    internal static StackPanel Column(params Control[] items)
    {
        var panel = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    internal static Button ActionButton(string title, Action click)
    {
        var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => click();
        return button;
    }

    internal static Button Tile(Control body, Action click)
    {
        var button = ActionButton("", click);
        button.Content = body;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(14, 12);
        button.CornerRadius = new CornerRadius(14);
        return button;
    }

    internal static Control Portrait(string url, string initial, int size)
    {
        var text = Label(initial, size / 3, Accent, true);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        var image = Images.Create(url, size * 2);
        image.Stretch = Stretch.UniformToFill;
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.MediumQuality);
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2.0),
            ClipToBounds = true, Background = Soft, VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { text, image } }
        };
    }

    internal static ListBox VirtualList<T>(Func<T, Control> build, double rowGap = 8) where T : class
    {
        var list = new ListBox
        {
            Classes = { "directory" },
            Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            // Avalonia sends a null item while recycling a container after a filter or resize.
            ItemTemplate = new FuncDataTemplate<T>((row, _) => row is null ? null : build(row))
        };
        // Theme and selection styles can put Fluent's default 12px inset back
        // on individual recycled rows. All rows must agree on their content width.
        list.ContainerPrepared+=(_,e)=>
        {
            if(e.Container is not ListBoxItem row) return;
            row.Padding=new Thickness(0,0,0,rowGap);
            row.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            row.Focusable=false;
        };
        return list;
    }
}

// The original page stays enabled and keeps its colors. Only the active sheet
// can receive pointer / tab input, even in gaps between virtualized rows.
internal sealed class SheetPage : Grid
{
    private readonly Grid layer = new() { IsVisible = false };
    private Control? previousFocus;
    private KeyboardNavigationMode previousNavigation;
    private static readonly BoxShadows Shadow = BoxShadows.Parse("-5 0 20 0 #2024184E");
    internal bool IsOpen => layer.IsVisible;
    private Control Page => Children[0];

    internal SheetPage WithContent(Control page)
    {
        Children.Add(page);
        Children.Add(layer);
        KeyboardNavigation.SetTabNavigation(layer, KeyboardNavigationMode.Cycle);
        DetachedFromVisualTree += (_, _) => Close(restoreFocus: false);
        KeyDown += (_, e) =>
        {
            if (IsOpen && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                e.Handled = Dismiss();
        };
        return this;
    }

    internal bool Dismiss()
    {
        if (!IsOpen || layer.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsDropDownOpen)) return false;
        Close();
        return true;
    }

    internal void Show(string title, Control content, bool wide = false)
    {
        var close = DirectoryUi.Tool(Glyph.Dismiss, Ui.L("关闭  Esc"), () => Close());
        var header = DirectoryUi.Row("*,Auto", DirectoryUi.Label(title, 19, Skin.Ink, true), close);
        var scroll = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Show(DirectoryUi.PanelCard(DirectoryUi.Rows("Auto,*", header, scroll), 22), close, wide: wide);
    }

    internal void Show(Border card, Button close, double minimumWidth = 446, bool wide = false)
    {
        var opening = !IsOpen;
        if (opening)
        {
            previousFocus = Page.IsKeyboardFocusWithin ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control : null;
            previousNavigation = KeyboardNavigation.GetTabNavigation(Page);
            KeyboardNavigation.SetTabNavigation(Page, KeyboardNavigationMode.None);
            Page.IsHitTestVisible = false;
        }
        var outside = new Border { Name = "SheetDismiss", Background = Brushes.Transparent };
        outside.PointerPressed += (_, e) => { e.Handled = true; Close(); };
        card.Name = "SheetCard";
        card.BoxShadow = Shadow;
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions(wide ? "1*,1.25*" : "1.7*,*") };
        layout.ColumnDefinitions[1].MinWidth = minimumWidth;
        layout.ColumnDefinitions[1].MaxWidth = wide ? 940 : 560;
        SetColumn(card, 1);
        layout.Children.Add(card);
        layer.Children.Clear();
        layer.Children.Add(outside);
        layer.Children.Add(layout);
        layer.IsVisible = true;
        close.Focus();
        if (opening && !StartupProbe.Active && MainWindow.MotionAllowed())
        {
            Entrance.Animate(card,wide ? 46 : 12,0,0,wide ? 240 : 155,.4f);
        }
    }

    internal void Close(bool restoreFocus = true)
    {
        if (!IsOpen) return;
        var target = previousFocus;
        previousFocus = null;
        layer.IsVisible = false;
        layer.Children.Clear();
        Page.IsHitTestVisible = true;
        KeyboardNavigation.SetTabNavigation(Page, previousNavigation);
        if (restoreFocus && target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && Page.IsVisualAncestorOf(target))
            target.Focus();
    }
}

// Lives in the calendar popup. Keep full date input, validation and keyboard
// navigation in CalendarDatePicker, including its normal SelectedDateChanged event.
internal sealed class DateShortcuts : Grid
{
    public DateShortcuts()
    {
        ColumnDefinitions = new ColumnDefinitions("*,*,*");
        ColumnSpacing = 7;
        AddShortcut(Ui.L("今天"), 0);
        AddShortcut(Ui.L("昨天"), -1);
        AddShortcut(Ui.L("清除日期"), null);
        AttachedToVisualTree += (_, _) =>
        {
            // Both history filters end at today. Refresh the limit across midnight.
            if (TemplatedParent is CalendarDatePicker picker) picker.DisplayDateEnd = DateTime.Today;
        };
    }

    private void AddShortcut(string label, int? offset)
    {
        var button = DirectoryUi.ActionButton(label, () =>
        {
            if (TemplatedParent is not CalendarDatePicker picker) return;
            // Avalonia commits the old input on focus loss, while the new date's
            // formatted text arrives on a later dispatcher turn. Move focus first.
            picker.IsDropDownOpen = false;
            picker.Focus();
            var today = DateTime.Today;
            picker.DisplayDateEnd = today;
            picker.SelectedDate = offset.HasValue ? today.AddDays(offset.Value) : null;
            picker.DisplayDate = picker.SelectedDate ?? today;
        });
        button.Classes.Add("dateShortcut");
        if (offset == 0) button.Classes.Add("primary");
        SetColumn(button, Children.Count);
        Children.Add(button);
    }
}
