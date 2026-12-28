using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Social;

internal static class EmojiPicker
{
    // Keep the draft and the outgoing payload identical. A choice is
    // always inserted as a complete Unicode sequence, never as a partial label.
    private static readonly (string Chinese,string English,string[] Items)[] Groups =
    [
        ("常用","Top","😊 😁 🥰 😍 🤩 😚 😋 🤭 🤣 😎 🥺 😅 😭 😳 😴 🤗 ❤️ 🧡 💛 💚 💙 💜 💖 💕 👍 👏 👋 ✌️ 👌 🤟 🙏 💪 🌹 🎂 🎁 🎤 🎵 🌙 ✨ 🎉".Split(' ')),
        ("笑脸","Faces","😀 😃 😄 😆 😂 🙂 🙃 😉 😇 😌 😘 😗 😙 😜 😝 😛 🤪 🤑 🤓 🧐 😏 🤠 🥳 🤡 😸 😹 😺 😻 😼 😽 🙈 🙉 🙊 😈 👻 👽 🤖 👾 🦸 🥸".Split(' ')),
        ("心情","Mood","🤔 🤫 🤥 😐 😑 😶 😒 🙄 😬 🤨 😮 😯 😲 🥱 😔 😪 🤤 😷 🤒 🤕 🤢 🤧 🥵 🥶 😵 🤯 😕 😟 🙁 😣 😖 😩 😫 😢 😤 😠 😡 😱 😨 😰".Split(' ')),
        ("应援","Fans","🙌 👐 🤲 🤝 ✊ 👊 🤛 🤜 🤞 🤘 🤙 🖐️ 👀 💋 💌 💘 💝 💗 💓 💞 ❣️ 🤍 🖤 🤎 💯 🔥 📣 🎶 🎧 🎼 🎸 🥁 🏆 🥇 👑 💎 🎀 🎊 🎈 💐".Split(' ')),
        ("动物","Pets","🐶 🐱 🐭 🐹 🐰 🦊 🐻 🐼 🐨 🐯 🦁 🐮 🐷 🐸 🐵 🐔 🐧 🐦 🐤 🦆 🦉 🐺 🦄 🐴 🐝 🦋 🐌 🐢 🐙 🐬 🐳 🐠 🐟 🦀 🦈 🐘 🦒 🦌 🦔 🐾".Split(' ')),
        ("美食","Food","🍎 🍐 🍊 🍋 🍌 🍉 🍇 🍓 🍒 🍑 🥭 🍍 🥝 🍅 🥑 🌽 🍔 🍟 🍕 🌭 🥪 🍗 🍜 🍲 🍣 🍙 🍚 🥟 🍤 🍳 🍦 🍧 🍰 🍫 🍬 🍩 🍪 ☕ 🥛 🍵".Split(' ')),
        ("自然","Sky","☀️ 🌤️ ⛅ ☁️ 🌧️ ⛈️ ⚡ ❄️ ☃️ 🌈 💧 🌊 🌞 🌛 🌝 🌚 ⭐ 🌟 💫 ☄️ 🌍 🪐 🌌 🌅 🌄 🌲 🌴 🌵 🍀 🌱 🌿 🍂 🍁 🌻 🌷 🌸 🌺 🌼 🏔️ 🏝️".Split(' '))
    ];

    internal static Button Create(TextBox draft, bool inline=false, bool live=false)
    {
        var picker = new Flyout { Placement = inline ? PlacementMode.TopEdgeAlignedRight : PlacementMode.Top };
        var button = new Button
        {
            Name = live ? "LiveEmoji" : inline ? "RoomEmoji" : "QuestionEmoji",
            Width = inline ? 30 : 34, Height = inline ? 30 : 32, CornerRadius = new CornerRadius(10),
            Margin = inline ? new Thickness(0,0,4,0) : default,
            Background = inline ? Brushes.Transparent : Skin.Soft, BorderThickness = default, Padding = default,
            Content = Symbol(Glyph.Emoji, 21, Skin.SelectedInk), Flyout = picker,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (live)
        {
            button.Resources["ButtonBackgroundPointerOver"]=Skin.Hover;
            button.Resources["ButtonBackgroundPressed"]=Skin.Soft;
        }
        string title = Appearance.English ? "Insert emoji" : "插入表情";
        AutomationProperties.SetName(button, title);
        ToolTip.SetTip(button, title);
        // A flyout can take focus and collapse the editor selection. Capture it
        // before the pointer moves focus, and restore only on an unchanged draft.
        (string? Text, int Start, int End)? selection=null;
        button.AddHandler(Button.PointerPressedEvent, (_,_) =>
            selection=(draft.Text,draft.SelectionStart,draft.SelectionEnd),
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        button.KeyDown+=(_,_)=>selection=null;
        picker.Opening += (_,_) =>
        {
            var position=selection ?? (draft.Text,draft.SelectionStart,draft.SelectionEnd);
            selection=null;
            picker.Content = Palette(draft, () => picker.Hide(), position);
        };
        picker.Closed += (_,_) => picker.Content = null;
        void Release()
        {
            selection=null;
            if (picker.IsOpen) picker.Hide();
        }
        button.DetachedFromVisualTree += (_,_) => Release();
        button.PropertyChanged += (_,e) =>
        {
            if (e.Property==InputElement.IsEffectivelyEnabledProperty && !button.IsEffectivelyEnabled) Release();
        };
        return button;
    }

    internal static Control Palette(TextBox draft, Action close, (string? Text,int Start,int End)? selection=null)
    {
        var title = Label("",12,Skin.Risk);
        title.IsVisible=false;
        var tabs=new UniformGrid { Columns=Groups.Length,Rows=1 };
        var grid = new UniformGrid { Columns=8, Rows=5 };
        var font=new FontFamily("Segoe UI Emoji");
        void Show(int index)
        {
            title.IsVisible=false;
            for (int i=0;i<tabs.Children.Count;i++)
            {
                var tab=(Button)tabs.Children[i];
                tab.Foreground=i==index ? Skin.SelectedInk : Skin.Muted;
                tab.Background=i==index ? Skin.Soft : Brushes.Transparent;
            }
            for (int i=0;i<grid.Children.Count;i++)
                ((Button)grid.Children[i]).Content=Groups[index].Items[i];
        }
        for (int i=0;i<Groups.Length;i++)
        {
            int index=i;
            var group=Groups[index];
            var tab=new Button { Name="EmojiCategory",Content=Appearance.English ? group.English : group.Chinese,
                Height=29,MinHeight=0,MinWidth=0,FontSize=12,Padding=default,BorderThickness=default,
                HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,
                CornerRadius=new CornerRadius(8) };
            tab.Click+=(_,_)=>Show(index);
            tabs.Children.Add(tab);
        }
        for (int i=0;i<40;i++)
        {
            var key = new Button
            {
                Width=36, Height=36, CornerRadius=new CornerRadius(9), Padding=default,
                Background=Brushes.Transparent, BorderThickness=default, Name="EmojiChoice",
                FontSize=20, FontFamily=font,
                HorizontalContentAlignment=HorizontalAlignment.Center, VerticalContentAlignment=VerticalAlignment.Center
            };
            key.Click += (_,_) =>
            {
                if (selection is { } saved)
                {
                    if (draft.Text != saved.Text) { close(); return; }
                    draft.SelectionStart=saved.Start;
                    draft.SelectionEnd=saved.End;
                }
                if (!Insert(draft, (string)key.Content!))
                {
                    title.Text=Appearance.English ? $"Too long · {draft.MaxLength} max" : $"最多 {draft.MaxLength} 字，无法继续插入";
                    title.IsVisible=true;
                    return;
                }
                close();
                draft.Focus();
            };
            grid.Children.Add(key);
        }
        Show(0);
        var palette=Column(tabs,grid,title);
        palette.Spacing=6;
        palette.Width=288;
        return palette;
    }

    internal static bool Insert(TextBox draft, string emoji)
    {
        if (!draft.IsEffectivelyEnabled || draft.IsReadOnly) return false;
        int start = Math.Min(draft.SelectionStart, draft.SelectionEnd);
        int length = Math.Abs(draft.SelectionEnd - draft.SelectionStart);
        if (draft.MaxLength>0 && (draft.Text?.Length ?? 0) - length + emoji.Length > draft.MaxLength) return false;
        draft.SelectedText=emoji;
        draft.CaretIndex=start+emoji.Length;
        return true;
    }
}
