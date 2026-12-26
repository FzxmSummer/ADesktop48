using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

/// <summary>One image binding for the current account. Late results from a previous session are discarded.</summary>
internal sealed class AccountBadge : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    private readonly Image photo = new() { Width = 36, Height = 36, Stretch = Stretch.UniformToFill };
    private readonly TextBlock initial = Label("", 12, Accent, true);
    private readonly TextBlock nick = Label("", 14, Ink, true);
    private readonly Border portrait;
    private readonly Control guest = Symbol(Glyph.PersonCircle, 22);
    private CancellationTokenSource? pending;

    internal AccountBadge()
    {
        MaxWidth = 116;
        Height = 42;
        Classes.Add("footerTool");
        CornerRadius = new CornerRadius(21);
        VerticalContentAlignment = VerticalAlignment.Center;
        initial.HorizontalAlignment = HorizontalAlignment.Center;
        portrait = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(18), ClipToBounds = true,
            Background = Skin.Soft, Child = new Grid { Children = { initial, photo } }
        };
        var body = Row("Auto,*", new Grid { Children = { portrait, guest } }, nick);
        body.ColumnSpacing = 7;
        Content = body;
        photo.PropertyChanged += (_, e) =>
        {
            if (e.Property == Image.SourceProperty) initial.IsVisible = photo.Source == null;
        };
        Account.AvatarChanged += Update;
    }

    internal void Update()
    {
        pending?.Cancel();
        bool signed = Account.Token.Length > 0;
        ShowIdentity(signed ? Account.Name : "", signed ? Account.Avatar : "");
        // Old encrypted sessions predate the Avatar field. Do a single asynchronous
        // backfill after the first paint instead of delaying startup or each navigation.
        if (signed && Account.Avatar.Length == 0 && !StartupProbe.Active)
            _ = BackfillAsync(Account.Token);
    }

    internal void ShowIdentity(string name, string url)
    {
        bool signed = name.Length > 0;
        var title = signed ? name : Ui.L("登录");
        AutomationProperties.SetName(this, signed ? Ui.L("个人中心") + " · " + title : title);
        ToolTip.SetTip(this, signed ? Ui.L("个人中心") + " · " + title : title);
        nick.TextTrimming = TextTrimming.CharacterEllipsis;
        nick.Text = title;
        initial.Text = signed ? StringInfo.GetNextTextElement(name) : "";
        portrait.IsVisible = signed;
        guest.IsVisible = !signed;
        Padding = signed ? new Thickness(3,3,9,3) : new Thickness(8,4);
        Images.SetUrl(photo, signed ? url : null, 72);
    }

    internal bool HasPhoto => photo.Source != null && portrait.IsVisible && !initial.IsVisible;
    internal bool HasFallback => portrait.IsVisible && initial.IsVisible && photo.Source == null;

    private async Task BackfillAsync(string token)
    {
        using var source = pending = new CancellationTokenSource();
        try
        {
            await Task.Delay(600, source.Token);
            var result = await Account.ProfileAsync(token, source.Token);
            if (!source.IsCancellationRequested && Account.Token == token)
                Account.RefreshPortrait(token, Account.UserRecord(result));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* Keep the initial when offline. */ }
        finally { if (source == pending) pending = null; }
    }

    internal void Stop()
    {
        pending?.Cancel();
        Account.AvatarChanged -= Update;
    }
}
