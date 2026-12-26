using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desktop48.Media;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Social;

public partial class RoomsView
{
    private void ConfigureQuestions()
    {
        Grid.SetColumn(Draft, 0);
        Grid.SetColumnSpan(Draft, 2);
        var emoji = EmojiPicker.Create(Draft);
        Grid.SetColumn(emoji, 2);
        ((Grid)Draft.Parent!).Children.Add(emoji);
        Draft.PropertyChanged += (_,e) =>
        {
            if(e.Property == IsEnabledProperty) emoji.IsEnabled = Draft.IsEnabled;
        };
        emoji.IsEnabled=Draft.IsEnabled;
        Draft.MaxLength = 200;
        SendIcon.Icon = Glyph.ChatMultipleHeart;
        SendLabel.Text = Ui.L("翻牌提问");
        SendButton.Width = Appearance.English ? 146 : 110;
        ToolTip.SetTip(SendButton, Appearance.English
            ? "Review recipient, visibility, reply format and fee before submitting."
            : "下一步核对成员、公开范围、回答方式和费用，确认后才会提交。");
    }

    private static bool QuestionRecipient(Peer? peer) => peer != null &&
        LiveAccount.ValidId(peer.UserId) && long.TryParse(peer.UserId, out _);

    private void UpdateQuestionTarget()
    {
        bool valid = mounted && QuestionRecipient(active) && SameSession;
        Draft.IsEnabled = SendButton.IsEnabled = valid;
        Draft.PlaceholderText = valid
            ? Appearance.English ? "Write a question · Review fee next" : "写下你的问题，下一步确认费用（最多 200 字）"
            : Appearance.English ? "Questions unavailable in this chat" : "此会话暂不支持翻牌提问";
    }

    private void ReviewQuestion()
    {
        if (!direct || !mounted || active is not { } recipient || !SameSession ||
            !QuestionRecipient(recipient) || threadSource == null || StartupProbe.Active ||
            TopLevel.GetTopLevel(this) is not Window window) return;
        var generation = threadSource;
        var text = Draft.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) { Draft.Focus(); return; }
        LivePlayback.Question(window, recipient.UserId, recipient.Name, text, () =>
        {
            // Only a successful receipt for this exact visit may clear the original draft.
            if (!mounted || !SameSession || threadSource != generation ||
                active?.Id != recipient.Id || active.UserId != recipient.UserId) return;
            if (Draft.Text == text) Draft.Clear();
            Notify(Appearance.English ? "Question submitted" : "提问已提交");
            Cancel(ref threadSource);
            threadSource = new();
            reading = false;
            _ = ReadAsync(0, threadSource.Token, first: true, refresh: true);
        });
    }

    internal void CheckQuestions(Action<bool,string> check, Action layout, Action<string> save)
    {
        if (!Sample || !direct || active == null) throw new InvalidOperationException();
        check(Composer.IsEffectivelyVisible && Draft.MaxLength == 200 && Draft.IsEnabled &&
              !Ask.IsVisible && !Gift.IsVisible && SendButton.IsEnabled && SendLabel.Text == Ui.L("翻牌提问"),
              "Inbox reuses the persistent editor with only the Q&A review action");
        check(!QuestionRecipient(active with { UserId = "" }) && !QuestionRecipient(active with { UserId = "0" }) &&
              !QuestionRecipient(active with { UserId = "12345678901234567890" }),
              "Club, conversation and invalid IDs cannot be used in place of a member ID");
        var count = messages.Count;
        Draft.Text = "期待见面";
        Draft.CaretIndex = 2;
        check(Composer.GetVisualDescendants().OfType<Button>().Any(b => b.Name=="QuestionEmoji" && b.IsEffectivelyVisible) &&
            EmojiPicker.Insert(Draft,"🥰") && Draft.Text=="期待🥰见面" && Draft.CaretIndex==4,
            "Question emoji inserts at the caret in the inbox");
        Draft.SelectionStart = 2;
        Draft.SelectionEnd = 4;
        check(EmojiPicker.Insert(Draft,"❤️") && Draft.Text=="期待❤️见面", "Emoji replaces only selected text");
        Draft.Text = new string('字',199);
        Draft.CaretIndex = 199;
        check(!EmojiPicker.Insert(Draft,"🥰") && Draft.Text.Length==199, "Emoji cannot split at the question length limit");
        Draft.Text = "下次想尝试哪种风格的舞台？🎤";
        Draft.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
        layout();
        check(messages.Count == count && !string.IsNullOrEmpty(Draft.Text) && messages.Any(x=>x.Message.Flip?.Status == FlipStatus.Answered),
              "Enter does not append a fake direct message or erase an unconfirmed question");
        save("Message-draft");
        var scroll = ScrollOf(Feed);
        scroll?.ScrollToHome();
        layout();
        save("Question-status");
        check(Feed.GetVisualDescendants().OfType<Border>().Any(b => b.IsEffectivelyVisible && b.Classes.Contains("flipStatus") &&
              ToolTip.GetTip(b) is string { Length: > 0 }), "Question status has an explanatory hover tip");
        Draft.Clear();
        scroll?.ScrollToEnd();
        layout();
    }
}
