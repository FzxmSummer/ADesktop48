using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Members;

public sealed partial class MembersView
{
    private readonly Border birthdayHost = new() { IsVisible = false };
    private string? birthdayGroup;
    private static LinearGradientBrush Gradient(string start, string end) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = [new(Color.Parse(start), 0), new(Color.Parse(end), 1)]
    };

    private void RefreshBirthdays()
    {
        var today = DateTime.Today;
        if (birthdayGroup == Group && lastDate == today) return;
        birthdayGroup = Group;
        var prefix = today.ToString("MM-", CultureInfo.InvariantCulture);
        var birthdays = catalog.Where(c => (Group == "" || Group == c.Role.Group) &&
                c.Person.Birthday.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => c.Person).Distinct().OrderBy(m => m.Birthday).ThenBy(m => m.Name).ToArray();
        birthdayHost.IsVisible = birthdays.Length > 0;
        birthdayHost.Child = birthdays.Length == 0 ? null : BirthdayWall(birthdays, today);
    }

    private Control BirthdayWall(Member[] month, DateTime today)
    {
        // Keep today's and upcoming cards above the fold. Past dates stay accessible.
        int Days(Member m) => int.Parse(m.Birthday.AsSpan(3), CultureInfo.InvariantCulture) - today.Day;
        string Countdown(Member m) => Days(m) switch
        {
            < 0 => Text("已过", "Past"),
            0 => Ui.L("今天"),
            1 => Text("明天", "Tomorrow"),
            int n => Text($"还有 {n} 天", $"in {n} days")
        };
        var now = month.Where(m => Days(m) == 0).ToArray();
        var next = month.FirstOrDefault(m => Days(m) > 0);
        bool festive = now.Length > 0;
        string names = string.Join(Text("、", ", "), now.Select(m => m.Name));
        string headline = festive ? Text("今天生日 · ", "Today · ") + names :
            next != null ? Text($"下一位 · {next.Name}   ", $"Next · {next.Name}   ") + Countdown(next) :
                Text("本月生日回顾", "Birthdays this month");
        string monthName = today.ToString("MMMM", CultureInfo.InvariantCulture);
        var caption = Text($"{today.Month} 月生日墙 · 共 {month.Length} 位寿星", $"{monthName} birthdays · {month.Length}");
        var tone = new SolidColorBrush(Color.Parse(festive ? "#F7B536" : "#F084A0"));
        var icon = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17),
            Background = festive ? Gradient("#FFDA7C", "#FFAC23") : Gradient("#FFACC8", "#F27499"),
            Child = Symbol(Glyph.Gift, 18, Brushes.White), VerticalAlignment = VerticalAlignment.Center
        };
        var title = Label(headline, 13, Ink, true);
        var wall = new ScrollViewer { MaxHeight = 150, IsVisible = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var expand = Label("", 12, Muted);
        void Caption() => expand.Text = wall.IsVisible ? Text("收起  ⌃", "Collapse  ⌃") : Text("展开  ⌄", "Expand  ⌄");
        Caption();
        var toggle = ActionButton("", () =>
        {
            if (wall.Content == null)
            {
                var entries = new WrapPanel { Margin = new Thickness(0, 5, 0, 0), ItemWidth = 191 };
                entries.SizeChanged += (_, e) =>
                {
                    if (!e.WidthChanged || e.NewSize.Width < 190) return;
                    var available = e.NewSize.Width;
                    int capacity = Math.Max(1, (int)(available / 190));
                    int rows = (month.Length + capacity - 1) / capacity;
                    double maximum = available >= 2100 && month.Length >= 7 ? 354 : 260;
                    int slots = Math.Max((month.Length + rows - 1) / rows, (int)Math.Ceiling(available / maximum));
                    entries.ItemWidth = Math.Floor(available / slots);
                    wall.MaxHeight = available >= 1450 ? 232 : 158;
                };
                var ordered=month.OrderBy(m=>Days(m)<0).ToArray();
                for(int i=0;i<ordered.Length;i++)
                {
                    int index=i;
                    var m=ordered[i];
                    entries.Children.Add(BirthdayItem(m,Countdown(m),Days(m),()=>ShowCard(ordered,index)));
                }
                wall.Content = entries;
            }
            wall.IsVisible = !wall.IsVisible;
            if (wall.IsVisible && memberMotion && wall.Content is WrapPanel panel)
                foreach (var (card,i) in panel.Children.Take(15).Select((c,i)=>(c,i)))
                    Entrance.Animate(card,0,10,i*12,190,.18f);
            Caption();
        });
        toggle.Name = "BirthdayToggle";
        toggle.Classes.Add("cover");
        toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        toggle.Content = Row("Auto,*,Auto", icon, Column(title, Label(caption, 11, Muted)), expand);
        AutomationProperties.SetName(toggle, caption);
        var content = Column(toggle,wall);
        content.Spacing = 0;
        return new Border
        {
            Background = Skin.Surface, CornerRadius = new CornerRadius(16),
            Child = new Border
            {
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(13, 8),
                BorderBrush = Tint(tone, 114), Background = Tint(tone, 23), Child = content
            }
        };
    }

    private Button BirthdayItem(Member m, string countdown, int offset, Action open)
    {
        var text = Label(m.Name, 13, Ink, true);
        var date = Label($"{m.Birthday}   {countdown}", 11, offset == 0 ? Accent : Muted);
        var tone = new SolidColorBrush(Color.Parse(offset == 0 ? "#F6AA25" : "#F07EA3"));
        var photo = new Border { Child=Portrait(m.Avatar,m.Initial,43), Padding=new Thickness(2),
            BorderBrush=tone, BorderThickness=new Thickness(1.5), CornerRadius=new CornerRadius(30) };
        var motif = Symbol(offset==0 ? Glyph.Gift : Glyph.Sparkle,offset==0 ? 22 : 18,tone,true);
        var content=Row("Auto,*,Auto",photo,Column(text,date),motif);
        content.ColumnSpacing=6;
        var fill=new LinearGradientBrush { StartPoint=RelativePoint.TopLeft,EndPoint=RelativePoint.BottomRight,
            GradientStops=[new(Tint(tone,offset==0 ? (byte)72 : (byte)33).Color,0), new(Tint(tone,3).Color,1)] };
        var button = Tile(new Border { Background=fill,CornerRadius=new CornerRadius(13),
            Child=content,Padding=new Thickness(9,8) }, open);
        button.Name="MonthCard";
        button.Tag=m.Birthday;
        button.Margin = new Thickness(3);
        button.Padding = default;
        button.BorderBrush=Tint(tone,offset==0 ? (byte)175 : (byte)76);
        button.Opacity = offset < 0 ? .84 : 1;
        AutomationProperties.SetName(button, m.Name + " " + date.Text);
        return button;
    }
}
