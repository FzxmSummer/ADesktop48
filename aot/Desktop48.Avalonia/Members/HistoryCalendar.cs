using CultureInfo = System.Globalization.CultureInfo;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Desktop48.Members;

// Retain the stock calendar's date parsing, keyboard navigation, blackout and month/year switching.
// Fluent 12.2 paints the six-week panel with a local value that takes precedence over a style.
internal sealed class HistoryCalendar : Calendar
{
    protected override Type StyleKeyOverride => typeof(Calendar);
    private CalendarItem? item;
    public HistoryCalendar()
    {
        DisplayDateChanged += (_, _) => Localize();
        DisplayModeChanged += (_, _) => Localize();
        AttachedToVisualTree += (_, _) => Localize();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (item != null) item.TemplateApplied -= Decorate;
        base.OnApplyTemplate(e);
        item = e.NameScope.Find<CalendarItem>("PART_CalendarItem");
        if (item == null) return;
        item.TemplateApplied += Decorate;
        if (item.GetVisualChildren().Any()) Decorate(item, null);
    }

    private void Decorate(object? sender, TemplateAppliedEventArgs? e)
    {
        if (item == null) return;
        var background = item.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "BackgroundLayer");
        if (background != null) background.Background = Brushes.Transparent;
        Localize();
    }

    private void Localize()
    {
        if (item == null || DisplayMode != CalendarMode.Month) return;
        var culture = CultureInfo.GetCultureInfo(Appearance.English ? "en-US" : "zh-CN");
        var header = item.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>b.Name == "PART_HeaderButton");
        if (header == null) return;
        header.Content = DisplayDate.ToString(Appearance.English ? "MMMM yyyy" : "yyyy年M月", culture);
        var month = item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g=>g.Name == "PART_MonthView");
        if (month == null) return;
        foreach (var label in month.Children.OfType<TextBlock>())
        {
            int column = Grid.GetColumn(label);
            if (column is < 0 or > 6) continue;
            var day = (DayOfWeek)(((int)FirstDayOfWeek + column) % 7);
            label.Text = Appearance.English ? culture.DateTimeFormat.GetAbbreviatedDayName(day)
                                            : culture.DateTimeFormat.GetShortestDayName(day);
        }
    }
}
