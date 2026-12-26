using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glyph = FluentIcons.Common.Icon;
using Avalonia.Threading;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Media;

internal sealed partial class PurchaseWindow : Window
{
    private static readonly string[] VisibilityNames = [Ui.L("公开"), Ui.L("私密"), Ui.L("匿名")];
    private readonly PurchaseTarget _target;
    private readonly PurchaseApi _api;
    private readonly Action? _submitted;
    private readonly CancellationTokenSource _close = new();
    private readonly TextBlock _recipient = Label("", 18, Ink, true);
    private readonly TextBlock _status = Paragraph("", Muted);
    private readonly TextBlock _total = Label("", 14, Accent, true);
    private readonly ContentControl _form = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Button _review, _refresh;
    private readonly Grid _editor;
    private readonly ListBox _gifts;
    private readonly ComboBox _answer = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _visibility = new() { ItemsSource = VisibilityNames, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _text = new() { PlaceholderText = Ui.L("输入提问内容（最多 200 字）"), MaxLength = 200,
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100,
        VerticalContentAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        TextAlignment = TextAlignment.Left, Padding = new Thickness(12, 10) };
    private readonly TextBox _quantity = new() { Width = Appearance.English ? 130 : 106, MaxLength = 9, PlaceholderText = Ui.L("输入整数") };
    private readonly ComboBox _presets = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = Ui.L("选择赠送数量") };
    private readonly TextBlock _hint = Label("", 13, Muted);
    private CancellationTokenSource? _selection;
    private GiftLimits? _limits;
    private GiftCatalog? _catalog;
    private bool _busy, _closed;
    private string? _pending;
    private bool Question => _target.Kind == PurchaseKind.Question;

    public PurchaseWindow(PurchaseTarget target, string? initialText = null, Action? submitted = null)
    {
        _target = target;
        _api = new PurchaseApi(target);
        if (Question)
        {
            _submitted = submitted;
            _text.Text = initialText ?? "";
        }
        Title = Question ? Ui.L("翻牌提问") : target.Kind == PurchaseKind.Room ? Ui.L("房间礼物") : Ui.L("直播礼物");
        Width = Appearance.English ? 520 : 462;
        Height = Question ? 540 : 470;
        MinWidth = Appearance.English ? 470 : 426;
        MinHeight = Question ? 510 : 434;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Skin.Canvas;
        _recipient.Text = target.Name.Length > 0 ? target.Name : Title;
        _refresh = Tool(Glyph.ArrowClockwise,Ui.L("重新加载"), Load);
        _refresh.CornerRadius = new CornerRadius(18);
        _review = ActionButton(Ui.L("核对详情"), Review);
        _review.Classes.Add("primary");
        _gifts = VirtualList<GiftChoice>(GiftRow, 2);
        _gifts.SelectionChanged += (_, _) => SelectGift();
        _presets.SelectionChanged += (_, _) =>
        {
            if (_presets.SelectedItem is int count) _quantity.Text = count.ToString(CultureInfo.InvariantCulture);
        };
        _answer.SelectionChanged += (_, _) => SetMinimum();
        _visibility.SelectionChanged += (_, _) => SetMinimum();
        _quantity.TextChanged += (_, _) =>
        {
            if (!Question && _limits?.Custom == true && _presets.SelectedItem is int count &&
                _quantity.Text != count.ToString(CultureInfo.InvariantCulture)) _presets.SelectedIndex = -1;
            Update();
        };
        _text.TextChanged += (_, _) => Update();
        _editor = Question
            ? Rows("Auto,*,Auto,Auto", Row("*,*", _answer, _visibility), _text, Row("*,Auto", _hint, EmojiPicker.Create(_text)),
                Row("Auto,Auto,*", Label(Ui.L("提问金额")), _quantity, Label(Ui.L("鸡腿"))))
            : GiftEditor();
        var account = Label(Appearance.English
            ? $"Paying account  {_api.Account.Name}  ·  {_api.Account.Id}"
            : $"付款账号　{_api.Account.Name}  ·  {_api.Account.Id}", 12, Muted);
        if (StartupProbe.Active) account.Text = Appearance.English ? "Paying account  ·  Sample  9000" : "付款账号　小羽 · 9000";
        var close = ActionButton(Ui.L("关闭"), Close);
        close.IsCancel = true;
        var body = Rows("Auto,*,Auto,Auto",
            Row("Auto,*,Auto", Roundel(Question ? Glyph.ChatBubblesQuestion : Glyph.Gift,42), Column(_recipient, account), _refresh),
            PanelCard(_form, 12), _status, Row("*,Auto,Auto", _total, close, _review));
        body.RowSpacing = 10;
        _status.FontSize = 12;
        _status.LineHeight = 18;
        _status.MaxLines = 3;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) ToolTip.SetTip(_status, _status.Text); };
        Content = new Border { Background = Skin.Canvas, Child = body, Padding = new Thickness(18) };
        Opened += (_, _) => Load();
        Account.Changed += AccountChanged;
        if (!Question) PlayerSettings.GiftSendingChanged += SettingChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            Account.Changed -= AccountChanged;
            PlayerSettings.GiftSendingChanged -= SettingChanged;
            _close.Cancel();
            _close.Dispose();
        };
    }

    private void AccountChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) Close(); });

    private void SettingChanged()
    {
        if (!_target.Blocked || _closed) return;
        _selection?.Cancel();
        _close.Cancel();
        _form.IsEnabled = _review.IsEnabled = _refresh.IsEnabled = false;
        _status.Text = PlayerSettings.GiftDisabledMessage;
    }

    private async void Load()
    {
        if (_busy || _closed || _target.Blocked || StartupProbe.Active) return;
        _busy = true;
        _review.IsEnabled = _refresh.IsEnabled = false;
        _selection?.Cancel();
        _catalog = null;
        _limits = null;
        _form.Content = null;
        _total.Text = "";
        _status.Text = Ui.L("正在核对账号与权限…");
        try
        {
            if (CheckPending()) return;
            var token = _close.Token;
            if (Question)
            {
                var modes = await _api.QuestionTypes(token);
                if (modes.Length == 0) throw new InvalidOperationException(Ui.L("该成员暂未开放翻牌。"));
                _answer.ItemsSource = modes;
                _answer.SelectedIndex = 0;
                _form.Content = _editor;
                SetMinimum();
            }
            else
            {
                _catalog = await _api.Catalog(token);
                if (_catalog.Items.Length == 0) throw new InvalidOperationException(Ui.L("暂无可赠送的普通礼物。"));
                PresentGifts(_catalog);
            }
            try
            {
                var balance = await _api.Account.Balance(token);
                Balance(balance);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _status.Text = Ui.L("余额暂时无法读取，付费操作需重新核对余额。");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _status.Text = e.Message; }
        finally
        {
            _busy = false;
            _refresh.IsEnabled = true;
            Update();
        }
    }

    private bool CheckPending()
    {
        _pending = _api.Review();
        if (_pending == null)
        {
            _review.Content = Ui.L("核对详情");
            return false;
        }
        _form.Content = Column(Label(Ui.L("上一笔提交结果待确认"), 16, Ink, true), Paragraph(_pending),
            Paragraph(Ui.L("请先在口袋48 App 内核对消费记录和余额。解除限制只清除本机待核对记录，不能撤销或重新提交订单。"), Muted));
        _status.Text = Ui.L("为避免重复扣费，核对前已暂停礼物和翻牌提交。");
        _review.Content = Ui.L("我已核对");
        return true;
    }

    private void SetMinimum()
    {
        if (_answer.SelectedItem is not QuestionType answer) return;
        var minimum = answer.Minimum(_visibility.SelectedIndex + 1);
        _hint.Text = minimum < 0 ? Ui.L("此公开范围暂不可用") : Appearance.English
            ? $"Minimum {minimum} Drumsticks   ·   Up to 200 characters"
            : $"最低 {minimum} 鸡腿   ·   最多 200 字";
        _quantity.Text = minimum >= 0 ? Math.Max(1, minimum).ToString() : "";
        Update();
    }

    private async void SelectGift()
    {
        _selection?.Cancel();
        _limits = null;
        _presets.ItemsSource = null;
        _presets.IsVisible = _quantity.IsVisible = false;
        _hint.Text = "";
        _quantity.Text = "";
        _quantity.IsReadOnly = true;
        Update();
        if (_closed || _target.Blocked || _gifts.SelectedItem is not GiftChoice gift)
        {
            _hint.Text = Ui.L("请选择礼物。");
            return;
        }
        _hint.Text = Ui.L("正在加载…");
        using var request = _selection = CancellationTokenSource.CreateLinkedTokenSource(_close.Token);
        try
        {
            var limits = StartupProbe.Active ? new GiftLimits([1, 5, 10, 48], true, 100) :
                await _api.Quantities(gift.Id, request.Token);
            if (!request.IsCancellationRequested && !_target.Blocked && ReferenceEquals(_gifts.SelectedItem, gift))
                ApplyLimits(gift,limits);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!request.IsCancellationRequested) _hint.Text = ex.Message;
        }
        finally { if (_selection == request) _selection = null; }
    }

    private Order? BuildOrder()
    {
        if (_form.Content != _editor || _target.Blocked || _close.IsCancellationRequested) return null;
        if (!int.TryParse(_quantity.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount < 1) return null;
        if (Question)
        {
            string text = (_text.Text ?? "").Trim();
            int visibility = _visibility.SelectedIndex + 1;
            if (_answer.SelectedItem is not QuestionType answer || text.Length is < 1 or > 200 ||
                answer.Minimum(visibility) < 0 || amount < answer.Minimum(visibility)) return null;
            string summary = Appearance.English
                ? $"{VisibilityNames[visibility - 1]} question for {_target.Name} ({_target.MemberId})\n{answer.Label} reply  ·  Pay {amount} Drumsticks"
                : $"向 {_target.Name}（{_target.MemberId}）提交{VisibilityNames[visibility - 1]}提问，{answer.Label}回答，支付 {amount} 鸡腿";
            return new(null, null, 0, answer.Type, visibility, text, amount, summary);
        }

        if (_catalog == null || _gifts.SelectedItem is not GiftChoice gift || _limits?.Accepts(amount) != true ||
            gift.Pocket && gift.Stock < amount) return null;
        var route = _catalog.Route;
        long cost = (long)gift.Price * amount;
        string charge = Appearance.English
            ? gift.Pocket ? $"Use {amount} from inventory at no charge" : $"Pay {cost} Drumsticks"
            : gift.Pocket ? $"消耗 {amount} 件背包库存，不扣鸡腿" : $"支付 {cost} 鸡腿";
        return new(route, gift, amount, 0, 0, "", cost, Appearance.English
            ? $"Send {gift.Name} × {amount} to {route.MemberName} ({route.MemberId})\n{charge}"
            : $"向 {route.MemberName}（{route.MemberId}）赠送 {gift.Name} × {amount}，{charge}");
    }

    private void Update()
    {
        if (_closed) return;
        if (_target.Blocked || _close.IsCancellationRequested)
        {
            _status.Text = PlayerSettings.GiftDisabledMessage;
            _refresh.IsEnabled = _review.IsEnabled = false;
            return;
        }
        var order = _pending != null ? null : BuildOrder();
        _total.Text = order == null ? "" : Appearance.English
            ? order.Gift?.Pocket == true ? $"Inventory × {order.Quantity}" : $"Total {order.Cost} Drumsticks"
            : order.Gift?.Pocket == true ? $"使用背包 × {order.Quantity}" : $"合计 {order.Cost} 鸡腿";
        _review.IsEnabled = !_busy && (_pending != null || order != null);
    }

    private async void Review()
    {
        if (_closed || _busy || _target.Blocked || _close.IsCancellationRequested || StartupProbe.Active) return;
        _busy = true;
        _review.IsEnabled = _refresh.IsEnabled = _form.IsEnabled = false;
        bool reload = false;
        try
        {
            if (_pending != null)
            {
                string marker = _pending;
                if (await Ask(Ui.L("已在口袋48 App 内核对余额和记录？"), marker, Ui.L("确认解除限制")) && !_closed)
                {
                    _api.Acknowledge(marker);
                    reload = true;
                }
            }
            else if (BuildOrder() is { } order)
            {
                string text = Appearance.English
                    ? $"Paying account  {_api.Account.Name} ({_api.Account.Id})\n\n{order.Summary}"
                    : $"付款账号　{_api.Account.Name}（{_api.Account.Id}）\n\n{order.Summary}";
                if (Question) text += Appearance.English
                    ? $"\n\nQuestion\n{order.Content}" : $"\n\n提问内容\n{order.Content}";
                string action = order.Gift?.Pocket == true ? Ui.L("确认使用背包") : Appearance.English
                    ? $"Pay {order.Cost} Drumsticks" : $"确认支付 {order.Cost} 鸡腿";
                if (!await Ask(Ui.L("确认本次提交"), text, action) || _closed) return;
                _target.EnsureAllowed();
                _close.Token.ThrowIfCancellationRequested();
                _status.Text = Ui.L("正在复核并提交，请勿重复操作。");
                await _api.SubmitConfirmedAsync(order, _close.Token);
                // A verified receipt is final even if the conversation has since closed or its refresh fails.
                bool refreshFailed = false;
                try { _submitted?.Invoke(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { refreshFailed = true; }
                if (_closed) return;
                _form.Content = Column(Label(Question ? Ui.L("提问已提交") : Ui.L("礼物已送达"), 18, Accent, true), Paragraph(order.Summary));
                _status.Text = refreshFailed ? Ui.L("提问已提交，请手动刷新会话。") : Ui.L("服务端已确认，请在口袋48 App 查看记录。");
                _quantity.Text = "";
                _text.Text = "";
                _catalog = null;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!_closed)
            {
                _status.Text = e.Message;
                try { CheckPending(); }
                catch (Exception) { _status.Text = Ui.L("无法确认账号或待核对记录，请关闭窗口后重新加载。"); }
            }
        }
        finally
        {
            _busy = false;
            _form.IsEnabled = _refresh.IsEnabled = true;
            Update();
            if (reload && !_closed) Load();
        }
    }

    private Task<bool> Ask(string heading, string text, string action)
    {
        var dialog = new Window
        {
            Width = Appearance.English ? 502 : 432, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false, Title = heading, ShowInTaskbar = false, Background = Skin.Canvas
        };
        var cancel = ActionButton(Ui.L("取消"), () => dialog.Close(false));
        cancel.IsCancel = true;
        var ok = ActionButton(action, () => dialog.Close(true));
        ok.Classes.Add("primary");
        var contents = Rows("Auto,Auto,Auto", Label(heading, 18, Ink, true),
            new ScrollViewer { Content = Paragraph(text), MaxHeight = 340 }, Row("*,Auto", cancel, ok));
        contents.Margin = new Thickness(22);
        dialog.Content = contents;
        return dialog.ShowDialog<bool>(this);
    }
}
