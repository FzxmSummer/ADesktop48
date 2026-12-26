using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal sealed partial class PurchaseWindow
{
    private readonly Button _sticks = new(), _others = new();
    private GiftChoice[] sticks = [], others = [];

    // Grouping is purely presentational. Stock, price, IDs and the account-specific
    // catalog still come from the service and are verified again on submission.
    internal static bool LightStick(GiftChoice gift) => IsStick(gift.Name) || IsStick(gift.Category);

    internal static bool IsStick(string text)
    {
        var name = text.Replace(" ","").Replace("　","").Replace("-","");
        return name.Contains("荧光棒") || name.Contains("熒光棒") || name.Contains("螢光棒") ||
            name.Contains("应援棒") || name.Contains("應援棒") ||
            name.Contains("lightstick",StringComparison.OrdinalIgnoreCase) ||
            name.Contains("glowstick",StringComparison.OrdinalIgnoreCase);
    }

    private static Control GiftRow(GiftChoice gift)
    {
        var fallback = LightStick(gift) ? (Control)new LightStickIcon() : Symbol(Glyph.Gift, 21, Accent, true);
        var icon = new Grid { Width = 38, Height = 38, Children = { fallback } };
        if (gift.Image.Length > 0)
        {
            var picture = Images.Create(gift.Image,84);
            picture.Stretch = Stretch.Uniform;
            picture.PropertyChanged += (_, e) =>
            {
                if (e.Property == Image.SourceProperty) fallback.IsVisible = picture.Source == null;
            };
            icon.Children.Add(picture);
        }
        string cost = gift.Pocket
            ? Appearance.English ? $"Inventory × {gift.Stock}" : $"背包 × {gift.Stock}"
            : Appearance.English ? $"{gift.Price} Drumsticks each" : $"{gift.Price} 鸡腿 / 件";
        var item = Row("Auto,*,Auto", icon, Label(gift.Name,14,Ink,true), Label(cost,13, gift.Pocket ? Accent : Muted,true));
        item.Margin = new Thickness(7,5,14,5);
        AutomationProperties.SetName(item, gift.Name + " · " + cost);
        ToolTip.SetTip(item, gift.Name + " · " + gift.Description);
        return item;
    }

    private sealed class LightStickIcon : Control
    {
        private static readonly IPen Beam = new Pen(Brush.Parse("#E962AE"), 6, lineCap:PenLineCap.Round);
        private static readonly IPen Core = new Pen(Brush.Parse("#FFCDEA"), 2, lineCap:PenLineCap.Round);
        private static readonly IPen Handle = new Pen(Accent, 5, lineCap:PenLineCap.Round);
        public override void Render(DrawingContext dc)
        {
            dc.DrawLine(Handle,new Point(10,30),new Point(15,24));
            dc.DrawLine(Beam,new Point(18,20),new Point(28,8));
            dc.DrawLine(Core,new Point(18,20),new Point(28,8));
            dc.DrawEllipse(Accent,null,new Point(12,11),2,2);
            dc.DrawEllipse(Beam.Brush,null,new Point(27,25),1.5,1.5);
        }
    }

    private Grid GiftEditor()
    {
        foreach (var button in new[] { _sticks,_others })
        {
            button.Classes.Add("nav");
            button.Classes.Add("segment");
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Click += (_,_) => SwitchGroup(button==_sticks);
        }
        _quantity.Width = 78;
        _presets.Width = Appearance.English ? 136 : 110;
        _presets.PlaceholderText = Appearance.English ? "Presets" : "快捷数量";
        AutomationProperties.SetName(_quantity, Ui.L("数量"));
        AutomationProperties.SetName(_presets, Ui.L("选择赠送数量"));
        _hint.PropertyChanged += (_, e) => { if (e.Property==TextBlock.TextProperty) ToolTip.SetTip(_hint,_hint.Text); };
        var controls = Row("Auto,*,Auto,Auto",Label(Ui.L("数量"),13,Ink,true), _hint, _presets, _quantity);
        controls.MinHeight = 38;
        var editor = Rows("Auto,*,1,Auto",Row("*,*",_sticks,_others), _gifts,
            new Border { Background = DividerBrush }, controls);
        editor.RowSpacing = 8;
        return editor;
    }

    private void PresentGifts(GiftCatalog catalog)
    {
        _catalog = catalog;
        _recipient.Text = (Appearance.English ? "Send to  " : "送给  ") + catalog.Route.MemberName;
        ToolTip.SetTip(_recipient, $"{catalog.Route.MemberName} · {catalog.Route.MemberId}");
        sticks = catalog.Items.Where(LightStick).ToArray();
        others = catalog.Items.Where(g => !LightStick(g)).ToArray();
        _sticks.Content = (Appearance.English ? "Light sticks" : "荧光棒") + $"  {sticks.Length}";
        _others.Content = (Appearance.English ? "Other gifts" : "其他礼物") + $"  {others.Length}";
        _sticks.IsEnabled = sticks.Length != 0;
        _others.IsEnabled = others.Length != 0;
        _form.Content = _editor;
        SwitchGroup(sticks.Length != 0,true);
    }

    private void SwitchGroup(bool light, bool reset = false)
    {
        if (!reset && (_busy || _closed || _target.Blocked ||
            (light ? _sticks : _others).Classes.Contains("active"))) return;
        _sticks.Classes.Set("active",light);
        _others.Classes.Set("active",!light);
        _gifts.SelectedIndex = -1;
        _gifts.ItemsSource = light ? sticks : others;
        _gifts.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToHome();
        // Do not preselect an item or request quantity options until an explicit choice.
        SelectGift();
    }

    private void Balance(decimal balance) => _status.Text = Appearance.English
        ? $"Available balance   {balance:0.##} Drumsticks" : $"可用余额   {balance:0.##} 鸡腿";

    private void ApplyLimits(GiftChoice gift, GiftLimits limits)
    {
        int max = gift.Pocket ? Math.Min(gift.Stock,limits.Max) : limits.Max;
        var choices = limits.Choices.Where(n => n <= max).Order().ToArray();
        if (max < 1 || !limits.Custom && choices.Length==0)
        {
            _hint.Text = Ui.L("暂无可选数量。");
            return;
        }
        _limits = new(choices,limits.Custom,max);
        _presets.ItemsSource = choices;
        _presets.IsVisible = choices.Length>0;
        _quantity.IsVisible = limits.Custom;
        _quantity.IsReadOnly = !limits.Custom;
        int initial = limits.Custom ? 1 : choices[0];
        _presets.SelectedIndex = Array.IndexOf(choices,initial);
        _quantity.Text = initial.ToString();
        _hint.Text = limits.Custom ? (Appearance.English ? $"1–{max}" : $"可填 1–{max}") :
            Appearance.English ? "Choose a preset" : "选择数量";
        Update();
    }
}
