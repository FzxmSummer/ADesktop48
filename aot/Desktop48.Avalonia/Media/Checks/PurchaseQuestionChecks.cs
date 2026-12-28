using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desktop48.Social;

namespace Desktop48.Media;

internal sealed partial class PurchaseWindow
{
    internal static void CheckQuestionDraft(Action<bool, string> check, Action<Control, int, int, string> snapshot)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException("An isolated test profile is required.");
        const string draft = "这次公演最喜欢哪一首歌呀？";
        int submitted = 0;
        var window = new PurchaseWindow(new PurchaseTarget(PurchaseKind.Question, "", "1001", "林晚晴"),
            draft, () => submitted++);
        try
        {
            check(window._text.VerticalContentAlignment == Avalonia.Layout.VerticalAlignment.Top &&
                window._text.TextAlignment == Avalonia.Media.TextAlignment.Left && window._text.AcceptsReturn,
                "Question editor starts at the upper left");
            check(window._text.Text == draft && window.BuildOrder() == null && submitted == 0,
                "Inbox Q&A draft is editable and cannot be submitted without a price");
            window._answer.ItemsSource = new QuestionType[] { new(1, 12, 20, 36), new(2, 16, 30, 48) };
            window._answer.SelectedIndex = 1;
            window._visibility.SelectedIndex = 1;
            window._form.Content = window._editor;
            window.SetMinimum();
            window.Balance(128);
            var content = (Control)window.Content!;
            window.Content = null;
            window._text.Clear();
            snapshot(content, (int)window.Width, (int)window.Height, "QuestionEmpty");
            window._text.Text=draft;
            snapshot(content, (int)window.Width, (int)window.Height, "QuestionDraft");
            check(window.BuildOrder() is { Content:draft, Answer:2, Visibility:2, Cost:30 } &&
                window._review.IsEnabled && window._total.Text?.Contains("30") == true && submitted == 0,
                "Review shows the selected Q&A fee before any confirmation or callback");
            bool closed=false;
            window._text.CaretIndex=draft.Length;
            var palette=EmojiPicker.Palette(window._text,()=>closed=true);
            snapshot(new Border { Background=Skin.Surface, Padding=new Avalonia.Thickness(12), Child=palette },312,244,"QuestionEmoji");
            var choices=palette.GetVisualDescendants().OfType<Button>().Where(b=>b.Name=="EmojiChoice").ToArray();
            var groups=palette.GetVisualDescendants().OfType<Button>().Where(b=>b.Name=="EmojiCategory").ToArray();
            var seen=new HashSet<string>();
            foreach (var tab in groups.Reverse())
            {
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (var key in choices) seen.Add((string)key.Content!);
            }
            check(groups.Length==7 && seen.Count==280 && window._text.Text==draft && !closed,
                "Seven tabs reuse forty buttons and offer 280 unique emoji without editing the draft");
            choices[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(choices.Length==40 && closed && window.BuildOrder()?.Content==draft+"😊" && submitted==0,
                "Selecting an emoji updates the fee review draft without submission");
            window._quantity.Text = "29";
            check(window.BuildOrder() == null, "Inbox question rejects a fee below the member minimum");
        }
        finally { window.Close(); }
        check(submitted == 0, "Closing a draft does not trigger a successful submission callback");
    }
}
