using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Social;

/// <summary>Only the signed-in view. All operations and the session lifetime belong to SignInWindow.</summary>
internal sealed class AccountCenter : UserControl
{
    private readonly TextBlock _name = Label("", 18, Ink, true);
    private readonly TextBlock _id = Label("", 12, Ink);
    private readonly TextBlock _initial = Label("", 26, Accent, true);
    private readonly Image _avatar = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _signature = Label("", 12, Ink);
    private readonly TextBlock _level = Label("", 11, Skin.SelectedInk, true);
    private readonly Border _levelChip;
    private readonly UniformGrid _stats = new() { Rows = 1, IsVisible = false };
    private readonly TextBlock _money = Label("", 25, Brushes.White, true);
    private readonly TextBlock _support = Label("", 22, Brushes.White, true);
    private readonly Border _wallet;
    private readonly HeaderArt _art = new();
    private readonly Grid _wings, _drumsticks;
    private readonly TextBlock _notice = new()
    {
        Name = "AccountNotice", FontSize = 12, Foreground = Ink,
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center, IsVisible = false
    };
    private readonly TextBlock _checkState = Label(Ui.L("签到"), 12, Accent, true);
    private readonly Border _messageCount = Badge(), _roomCount = Badge();
    private bool _checkedIn;
    private readonly Border _switchPanel;
    internal readonly ComboBox Linked = new() { Name = "LinkedAccounts", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 38 };
    internal readonly Button Switch = new() { Name = "SwitchAccount", Content = Ui.L("切换账号"), Classes = { "primary" }, MinHeight = 38 };
    internal readonly Button Refresh;
    internal readonly Button CheckIn;
    internal readonly Button SignOut;
    internal event Action<string>? Navigate;

    internal AccountCenter(string name, string id)
    {
        Background = Skin.Canvas;
        Foreground = Ink;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        SetIdentity(name, id);
        if (!StartupProbe.Active && id == Account.UserId && Account.Avatar.Length > 0)
            Images.SetUrl(_avatar, Account.Avatar, 148);
        _initial.HorizontalAlignment = HorizontalAlignment.Center;
        var photo = new Border
        {
            Background = Skin.Surface, Width = 58, Height = 58, CornerRadius = new CornerRadius(29),
            ClipToBounds = true, BorderBrush = Skin.Surface, BorderThickness = new Thickness(2),
            Child = new Grid { Children = { _initial, _avatar } }
        };
        _levelChip = new Border
        {
            CornerRadius = new CornerRadius(12), Background = Skin.Surface, Padding = new Thickness(8, 3),
            Child = _level, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, MaxWidth = 90
        };
        _signature.IsVisible = false;
        var nickname = Row("*,Auto", _name, _levelChip);
        nickname.HorizontalAlignment = HorizontalAlignment.Left;
        _id.Opacity = .84;
        _signature.Opacity = .84;
        var detail = new Grid { Height = 17, Children = { _signature, _notice } };
        var identity = Column(nickname, _id, detail);
        identity.Spacing = 2;
        Refresh = new Button
        {
            Name = "RefreshProfile", Content = Symbol(Glyph.ArrowClockwise, 17, Accent), Padding = new Thickness(0),
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(0), Background = Skin.Surface
        };
        ToolTip.SetTip(Refresh, Ui.L("刷新资料和余额"));
        AutomationProperties.SetName(Refresh, Ui.L("刷新资料和余额"));
        var profile = Row("Auto,*,Auto", photo, identity, Refresh);
        profile.ColumnSpacing = 9;
        profile.Height = 66;
        profile.Margin = new Thickness(15, 14, 50, 10);

        static Grid Amount(string label, TextBlock amount, bool primary)
        {
            var values = Column(Label(label, 12, Brush.Parse("#E1E3FF"), true), amount);
            var row = primary ? Row("Auto,*", new Border
            {
                Background = Brush.Parse("#FFDE91"), Width = 42, Height = 42, CornerRadius = new CornerRadius(21),
                Child = Symbol(Glyph.FoodChickenLeg, 23, Brush.Parse("#A24C0E"), true)
            }, values) : Row("*", values);
            if (!primary) values.HorizontalAlignment = HorizontalAlignment.Right;
            row.ColumnSpacing = 12;
            amount.Text = "—";
            return row;
        }
        _drumsticks = Amount(Ui.L("鸡腿余额"), _money, true);
        _wings = Amount(Ui.L("鸡翅"), _support, false);
        _wallet = new Border
        {
            Name = "AccountWallet", Padding = new Thickness(13, 8), Margin = new Thickness(13, 0),
            CornerRadius = new CornerRadius(15), Height = 72,
            BoxShadow = BoxShadows.Parse("0 4 10 0 #29222146"),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, .15, RelativeUnit.Relative),
                GradientStops = [new(Color.Parse("#302F48"), 0), new(Color.Parse("#42415D"), .5),
                                 new(Color.Parse("#272741"), .501), new(Color.Parse("#1D1E34"), 1)]
            },
            Child = new UniformGrid { Rows = 1, Children = { _drumsticks, _wings } }
        };
        _art.Margin = new Thickness(0, 0, 0, 36);
        var hero = new Grid { Children = { _art, new StackPanel { Children = { profile, _wallet } } } };

        CheckIn = Entry(Glyph.CalendarCheckmark, Ui.L("每日签到"), new Border
        {
            CornerRadius = new CornerRadius(14), Background = Soft, Padding = new Thickness(13, 5), Child = _checkState
        });
        CheckIn.Name = "CheckIn";
        SignOut = new Button
        {
            Name = "SignOut", Classes = { "accountLink" }, HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = Row("Auto,Auto", Symbol(Glyph.SignOut, 17, Skin.Risk), Label(Ui.L("退出登录"), 13, Skin.Risk, true)),
            CornerRadius = new CornerRadius(14), Height = 42, Background = Skin.Surface, BorderBrush = DividerBrush
        };
        AutomationProperties.SetName(SignOut, Ui.L("退出登录"));
        var links = new StackPanel
        {
            Name = "AccountLinks",
            Children =
            {
                CheckIn, Rule(), Route("Messages", Glyph.Mail, Ui.L("成员消息"), _messageCount),
                Rule(), Route("Rooms", Glyph.ChatMultiple, Ui.L("成员房间"), _roomCount),
                Rule(), Route("Settings", Glyph.Settings, Ui.L("应用设置"))
            }
        };
        var actions = PanelCard(links, 6);
        actions.CornerRadius = new CornerRadius(18);
        AutomationProperties.SetName(Linked, Ui.L("关联账号"));
        var switchBody = Row("*,Auto", Linked, Switch);
        Switch.Content = Appearance.English ? "Switch" : "切换";
        Switch.Padding = new Thickness(9, 2);
        _switchPanel = PanelCard(switchBody, 0);
        _switchPanel.CornerRadius = new CornerRadius(15);
        _switchPanel.IsVisible = false;

        // Both rows are reserved from the first paint. Wallet, profile and
        // check-in replies update content without moving the action buttons.
        var status = new Grid { Height = 26, Children = { _stats } };
        var commands = Row("*,Auto", _switchPanel, SignOut);
        commands.Height = 42;
        commands.Margin = new Thickness(0, 9, 0, 0);
        Grid.SetColumn(SignOut, 0);
        Grid.SetColumnSpan(SignOut, 2);
        var body = new StackPanel
        {
            Margin = new Thickness(13, 0, 13, 12), Children = { status, actions, commands }
        };
        var columns = Rows("Auto,Auto", hero, body);
        columns.Name = "AccountColumns";
        columns.RowSpacing = 0;
        Content = columns;
    }

    internal static void FillWelcome(Border panel)
    {
        var logo = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(16), Background = Skin.Surface,
            Child = Symbol(Glyph.PersonCircle, 29, Accent)
        };
        var subtitle = Label(Ui.L("查看成员动态、房间消息和翻牌记录"), 12, Ink);
        subtitle.TextWrapping = TextWrapping.Wrap;
        subtitle.Opacity = .84;
        var welcome = Row("Auto,*", logo, Column(Label(Ui.L("登录口袋48"), 18, Ink, true), subtitle));
        welcome.ColumnSpacing = 13;
        welcome.Margin = new Thickness(20, 18, 48, 31);
        panel.Child = new Grid { Children = { new HeaderArt(), welcome } };
    }

    private static Border Rule() => new()
    {
        Height = 1, Margin = new Thickness(58, 0, 14, 0), Background = DividerBrush
    };

    private static Button Entry(Glyph glyph, string title, Control trailing)
    {
        var (fill, color) = glyph switch
        {
            Glyph.Mail => (Brush.Parse("#EAF1FF"), Brush.Parse("#416CCB")),
            Glyph.ChatMultiple => (Brush.Parse("#DDF8F3"), Brush.Parse("#168379")),
            Glyph.Settings => (Brush.Parse("#EFF0F7"), Brush.Parse("#5F637C")),
            _ => (Brush.Parse("#EFEAFE"), Brush.Parse("#684AE0"))
        };
        var tile = new Border
        {
            Width = 34, Height = 34, Background = fill, CornerRadius = new CornerRadius(11),
            Child = Symbol(glyph, 19, color)
        };
        var row = Row("Auto,*,Auto", tile, Label(title, 14, Ink, true), trailing);
        row.ColumnSpacing = 12;
        var button = new Button
        {
            Content = row, Classes = { "accountLink" }, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(9, 7, 13, 7)
        };
        AutomationProperties.SetName(button, title);
        return button;
    }

    private static Border Badge() => new()
    {
        IsVisible = false, MinWidth = 20, Height = 20, Padding = new Thickness(6, 0),
        Background = Brush.Parse("#E13F66"), CornerRadius = new CornerRadius(10),
        Child = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        }
    };

    internal void SetUnread(int rooms, int messages)
    {
        static void Update(Border badge, int count)
        {
            badge.IsVisible = count > 0;
            ((TextBlock)badge.Child!).Text = count > 99 ? "99+" : count.ToString();
        }
        Update(_roomCount, rooms);
        Update(_messageCount, messages);
    }

    private Button Route(string key, Glyph glyph, string title, Border? badge = null)
    {
        Control end = Symbol(Glyph.ChevronRight, 15, Muted);
        if (badge != null) end = Row("Auto,Auto", badge, end);
        var button = Entry(glyph, title, end);
        button.Name = "Account" + key;
        button.Click += (_, _) => Navigate?.Invoke(key);
        return button;
    }

    private void SetIdentity(string name, string id)
    {
        _name.Text = name;
        ToolTip.SetTip(_name, name);
        _initial.Text = name.Length == 0 ? "" : StringInfo.GetNextTextElement(name);
        _id.Text = Ui.L("塞纳河 ID  ") + id;
        _id.IsVisible = id.Length > 0;
        ToolTip.SetTip(_id, id);
    }

    internal void SetProfile(JsonElement user)
    {
        string id = user.Str("userId", "id");
        SetIdentity(user.Str("nickname", "nickName", "userName") is { Length: > 0 } name ? name : _name.Text ?? "", id);
        if (!StartupProbe.Active && Account.PortraitOf(user) is { Length: > 0 } avatar)
            Images.SetUrl(_avatar, avatar, 148);
        _signature.Text = user.Str("signature", "sign", "autograph", "introduce", "description").Trim();
        _signature.IsVisible = !_notice.IsVisible && !string.IsNullOrWhiteSpace(_signature.Text);
        ToolTip.SetTip(_signature, _signature.Text);
        static string Count(JsonElement data, params string[] names)
        {
            foreach (var key in names)
                if (long.TryParse(data.Str(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                    return value.ToString("N0");
            return "";
        }
        string level = Count(user, "level");
        _level.Text = "Lv. " + level;
        _levelChip.IsVisible = level.Length > 0;
        _stats.Children.Clear();
        void AddStat(string label, string number)
        {
            if (number.Length == 0) return;
            var pair = Row("Auto,*", Label(label, 12, Ink), Label(number, 14, Ink, true));
            pair.ColumnSpacing = 6;
            pair.HorizontalAlignment = HorizontalAlignment.Center;
            ToolTip.SetTip(pair, number);
            _stats.Children.Add(pair);
        }
        AddStat(Appearance.English ? "Following" : "关注", Count(user, "followNum", "followingNum", "followCount", "attentionNum", "attentionCount"));
        AddStat(Ui.L("粉丝"), Count(user, "fansNum", "fansTimes", "fans", "follower"));
        AddStat(Ui.L("获赞"), Count(user, "likeCount", "bePraisedTimes", "praisedTimes", "likesNum"));
        _stats.IsVisible = _stats.Children.Count > 0;
        _support.Text = Count(user, "support") is { Length: > 0 } support ? support : "—";
        ToolTip.SetTip(_support, _support.Text);

        var info = user.At("bigSmallInfo");
        var options = info.At("smallUserInfo").Items().Prepend(info.At("bigUserInfo"))
            .Select(x => new LoginService.LinkedAccount(x.Str("userId", "id"),
                x.Str("nickname", "nickName", "userName", "userId", "id")))
            .Where(x => x.Id.Length > 0 && x.Id != id).DistinctBy(x => x.Id).ToArray();
        string? selected = (Linked.SelectedItem as LoginService.LinkedAccount)?.Id;
        Linked.ItemsSource = options;
        Linked.SelectedItem = options.FirstOrDefault(x => x.Id == selected) ?? options.FirstOrDefault();
        _switchPanel.IsVisible = options.Length > 0;
        Grid.SetColumn(SignOut, options.Length > 0 ? 1 : 0);
        Grid.SetColumnSpan(SignOut, options.Length > 0 ? 1 : 2);
    }

    internal void SetBalance(decimal? value)
    {
        _money.Text = value?.ToString("#,0.############################") ?? "—";
        ToolTip.SetTip(_money, _money.Text);
    }

    internal void SetCheckedIn()
    {
        _checkedIn = true;
        _checkState.Text = Ui.L("已签到");
        CheckIn.IsEnabled = false;
    }

    internal void SetRefreshing(bool value)
    {
        // Navigation stays usable while profile and wallet reads are pending.
        Refresh.IsEnabled = SignOut.IsEnabled = _switchPanel.IsEnabled = !value;
        CheckIn.IsEnabled = !value && !_checkedIn;
    }

    internal void Notify(string message)
    {
        _notice.Text = message;
        _notice.IsVisible = message.Length > 0;
        ToolTip.SetTip(_notice, _notice.IsVisible ? message : null);
        _signature.IsVisible = !_notice.IsVisible && !string.IsNullOrWhiteSpace(_signature.Text);
        if (!_checkedIn) _checkState.Text = message == Ui.L("正在签到…")
            ? Appearance.English ? "Checking in…" : "签到中…" : Ui.L("签到");
    }

    // A small, reusable mesh behind the identity block. No remote cover request or animation.
    private sealed class HeaderArt : Control
    {
        private static LinearGradientBrush Gradient(string a, string b, string c) => new()
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, .2, RelativeUnit.Relative),
            GradientStops = [new(Color.Parse(a), 0), new(Color.Parse(b), .58), new(Color.Parse(c), 1)]
        };
        private static readonly IBrush Day = Gradient("#DBDCFF", "#B3F1F7", "#E2FFBF");
        private static readonly IBrush Night = Gradient("#322E55", "#1E414F", "#265144");
        private static readonly IBrush LightFacet = Brush.Parse("#22FFFFFF");
        private static readonly IBrush DarkFacet = Brush.Parse("#108594C0");
        private static readonly Geometry LightPattern = Facets(true);
        private static readonly Geometry DarkPattern = Facets(false);

        private static Geometry Facets(bool bright)
        {
            var pattern = new StreamGeometry();
            using var path = pattern.Open();
            for (int y = 0; y < 6; y++)
            for (int x = -1; x <= 9; x++)
            {
                double u = 52 * x + 26 * (y % 2), v = y * 44;
                bool up = (x + 2 * y) % 3 == 0;
                if (up != bright) continue;
                path.BeginFigure(new Point(u, v), true);
                path.LineTo(new Point(u + 26, v + 44), true);
                path.LineTo(up ? new Point(u - 26, v + 44) : new Point(u + 52, v), true);
                path.EndFigure(true);
            }
            return pattern;
        }

        internal HeaderArt()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            AttachedToVisualTree += (_, _) => Appearance.Changed += InvalidateVisual;
            DetachedFromVisualTree += (_, _) => Appearance.Changed -= InvalidateVisual;
        }

        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(Appearance.Dark ? Night : Day, null, new Rect(Bounds.Size));
            context.DrawGeometry(LightFacet, null, LightPattern);
            context.DrawGeometry(DarkFacet, null, DarkPattern);
        }
    }
}
