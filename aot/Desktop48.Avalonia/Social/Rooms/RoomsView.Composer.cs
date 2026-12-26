using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;

namespace Desktop48.Social;

public partial class RoomsView
{
    private void DraftKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Control)) return;
        e.Handled = true;
        _ = SendDraftAsync();
    }

    private async void Send(object? sender, RoutedEventArgs e) => await SendDraftAsync();

    private async Task SendDraftAsync()
    {
        if (sending || !mounted || active == null || !Draft.IsEnabled) return;
        if (direct) { ReviewQuestion(); return; }
        var text = Draft.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) { Draft.Focus(); return; }
        if (Sample)
        {
            Append(new ChatMessage(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                "小羽", "9000", "", text.Trim(), reply == null ? "" : reply.Sender + " · " + reply.Preview, "", "", ""));
            Draft.Clear();
            ClearReply(null, null);
            return;
        }
        if (chat is not { Connected: true, CanSend: true } current) { Notify(Ui.L("请检查房间连接与发言权限。")); return; }
        sending = true;
        SendLabel.Text = Ui.L("发送中");
        UpdateComposer();
        Notify("");
        bool submitted = false;
        try
        {
            var sent = await current.SendAsync(text, reply, id =>
            {
                submitted = true;
                pending = new PendingDraft(id, Account.UserId, text, reply?.Id);
            });
            if (chat != current) return;
            pending = null;
            Draft.Clear();
            ClearReply(null, null);
            Append(sent);
            if (Scope.SelectedIndex == 0) Notify(Ui.L("已发送。切换至全部消息可查看其他人的回复。"));
        }
        catch (Exception ex)
        {
            if (chat != current || submitted && pending == null) return;
            if (ex is NimException && submitted) pending = null;
            Notify(ex switch
            {
                InvalidOperationException or NimException or PocketException => Error(ex),
                _ when !submitted => Ui.L("消息尚未发送，请检查网络和发言权限后重试。"),
                _ => Ui.L("未收到发送确认，请查看最新消息后再决定是否重发。")
            });
        }
        finally
        {
            if (chat == current)
            {
                sending = false;
                SendLabel.Text = Ui.L("发送");
                UpdateComposer();
                if (Draft.IsEnabled) Draft.Focus();
            }
        }
    }

    private void Reply(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RoomLine line } || sending || direct) return;
        if (!Draft.IsEnabled) { Notify(Ui.L("当前频道暂不可回复。")); return; }
        reply = line.Message;
        QuoteText.Text = Appearance.English ? $"Reply to {line.DisplayName}  ·  {line.DisplayPreview}" : $"回复 {line.DisplayName}  ·  {line.DisplayPreview}";
        QuotePanel.IsVisible = true;
        Draft.Focus();
    }

    private void ClearReply(object? sender, RoutedEventArgs? e)
    {
        reply = null;
        QuoteText.Text = "";
        QuotePanel.IsVisible = false;
    }

    private void OpenGifts(object? sender, RoutedEventArgs e)
    {
        if (chat is { Connected: true, CanGift: true } && CurrentChannel is { } channel &&
            TopLevel.GetTopLevel(this) is Window window) LivePlayback.RoomGifts(window, channel.Id);
    }

    private void OpenQuestion(object? sender, RoutedEventArgs e)
    {
        if (!StartupProbe.Active && !direct && active != null && Account.Token != "" && TopLevel.GetTopLevel(this) is Window window)
            LivePlayback.Question(window, active.UserId, active.Name);
    }

    private void Notify(string text)
    {
        SendNote.Text = text;
        SendNote.IsVisible = text.Length > 0;
    }
}
