using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desktop48.Media;
using Desktop48.Members;
using System.Text.Json;
using System.Text.Json.Nodes;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Social;

public partial class SignInWindow : UserControl
{
    private CancellationTokenSource? lifetime;
    private readonly DispatcherTimer cooldown = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool preview;
    private AccountCenter? center;
    private string session = "";
    private int seconds;
    private bool busy, leaving;
    internal bool CanDismissOnDeactivate => !busy && !Answer.IsDropDownOpen && center?.Linked.IsDropDownOpen != true;
    internal event Action? BackRequested;
    internal event Action<string>? NavigateRequested;

    public SignInWindow() : this(false) { }

    internal SignInWindow(bool preview)
    {
        this.preview = preview && StartupProbe.Active;
        InitializeComponent();
        AccountClose.Content = DirectoryUi.Symbol(Glyph.Dismiss, 16, Skin.Ink);
        Caption.Describe(AccountClose, Ui.L("关闭") + "   Esc");
        AutomationProperties.SetName(Area, Ui.L("国家或地区代码"));
        AutomationProperties.SetName(Mobile, Ui.L("手机号"));
        AutomationProperties.SetName(Code, Ui.L("短信验证码"));
        AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
        Mode.SelectedIndex = 0;
        Mode.SelectionChanged += ModeChanged;
        Remember.IsCheckedChanged += (_, _) => Privacy.Text = Remember.IsChecked == true
            ? Ui.L("登录凭据由当前 Windows 账户加密保存。") : Ui.L("仅本次使用，关闭应用后自动退出。");
        Mobile.TextChanged += (_, _) => ClearChallenge();
        Area.TextChanged += (_, _) => ClearChallenge();
        KeyDown += (_, e) =>
        {
            if (e.Handled || Answer.IsDropDownOpen || center?.Linked.IsDropDownOpen == true) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Enter && LoginColumns.IsVisible &&
                (Secret.IsFocused || Mobile.IsFocused || Code.IsFocused || Area.IsFocused))
            {
                // A window-wide default button would also submit from the main dock.
                e.Handled = true;
                Submit(this, e);
            }
        };
        cooldown.Tick += (_, _) =>
        {
            if (--seconds <= 0)
            {
                cooldown.Stop();
                SendSmsButton.IsEnabled = true;
                SendSmsButton.Content = Ui.L("重新获取");
            }
            else SendSmsButton.Content = Appearance.English ? $"Resend in {seconds} s" : $"{seconds} 秒后重发";
        };
        AttachedToVisualTree += (_, _) => EnterPage();
        DetachedFromVisualTree += (_, _) => LeavePage();
    }

    private void EnterPage()
    {
        if (lifetime != null) return;
        lifetime = new();
        leaving = busy = false;
        session = StartupProbe.Active ? "" : Account.Token;
        if (!StartupProbe.Active) Account.Changed += SessionChanged;
        PageScroll.ScrollToHome();
        AccountHost.IsVisible = preview || session.Length > 0;
        LoginFrame.IsVisible = LoginColumns.IsVisible = !AccountHost.IsVisible;
        AutomationProperties.SetName(this, AccountHost.IsVisible ? Ui.L("个人中心") : Ui.L("登录口袋48"));
        if (!AccountHost.IsVisible)
        {
            if (Welcome.Child == null) AccountCenter.FillWelcome(Welcome);
            Form.IsEnabled = SendSmsButton.IsEnabled = true;
            SendSmsButton.Content = Ui.L("获取验证码");
            Mode.SelectedIndex = 0;
            Remember.IsChecked = false;
            Area.Text = "+86";
            Notify("");
            return;
        }
        center = preview ? SampleAccount() : new AccountCenter(Account.Name, Account.UserId);
        AccountHost.Content = center;
        center.Navigate += Navigate;
        if (preview) return;
        var unread = SocialUnread.Current;
        center.SetUnread(unread.Rooms, unread.Messages);
        SocialUnread.Changed += center.SetUnread;
        center.Refresh.Click += RefreshProfile;
        center.Switch.Click += SwitchAccount;
        center.CheckIn.Click += CheckIn;
        center.SignOut.Click += SignOut;
        _ = ReadProfileAsync();
    }

    private void LeavePage()
    {
        if (lifetime is not { } source) return;
        lifetime = null;
        if (!StartupProbe.Active) Account.Changed -= SessionChanged;
        cooldown.Stop();
        source.Cancel();
        source.Dispose();
        Secret.Clear();
        Code.Clear();
        Mobile.Clear();
        ClearChallenge();
        session = "";
        if (center == null) return;
        center.Navigate -= Navigate;
        if (!preview)
        {
            SocialUnread.Changed -= center.SetUnread;
            center.Refresh.Click -= RefreshProfile;
            center.Switch.Click -= SwitchAccount;
            center.CheckIn.Click -= CheckIn;
            center.SignOut.Click -= SignOut;
        }
        center.Linked.ItemsSource = null;
        AccountHost.Content = null;
        center = null;
    }

    private void Back(object? sender, RoutedEventArgs e) => Close();

    private void Close()
    {
        if (leaving || lifetime == null) return;
        leaving = true;
        BackRequested?.Invoke();
    }

    private void Navigate(string page)
    {
        if (leaving || lifetime == null || !preview && session != Account.Token) return;
        leaving = true;
        NavigateRequested?.Invoke(page);
    }

    private void SessionChanged()
    {
        // A successful login/switch also raises Changed. Let its own completion go
        // back first and never act on a new visit with an old queued notification.
        var source = lifetime;
        Dispatcher.UIThread.Post(() =>
        {
            if (source != null && source == lifetime && session != Account.Token) Close();
        });
    }

    internal static Control CreateAccountPreview() => StartupProbe.Active
        ? new SignInWindow(true) : throw new InvalidOperationException("仅适用于离线界面检查。");

    private static AccountCenter SampleAccount()
    {
        var profile = new AccountCenter("夏日来信", "10000048");
        profile.SetProfile(JsonElement.Parse("""
            {"userId":10000048,"nickName":"夏日来信","signature":"下次公演见！","level":5,
             "followNum":15,"fansNum":6,"likeCount":128,"support":12320,
             "bigSmallInfo":{"smallUserInfo":[{"userId":10000049,"nickName":"晚风小号"}]}}
            """));
        profile.SetBalance(27m);
        profile.SetUnread(108, 13);
        return profile;
    }

    private void ClearChallenge()
    {
        ChallengePanel.IsVisible = false;
        Question.Text = "";
        Answer.Text = "";
        Answer.ItemsSource = null;
    }

    private void ModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        int mode = Mode.SelectedIndex;
        MobilePanel.IsVisible = mode != 2;
        Area.IsVisible = CodePanel.IsVisible = mode == 0;
        SecretPanel.IsVisible = mode != 0;
        SecretLabel.Text = mode == 1 ? Ui.L("密码") : Ui.L("口袋48 Token");
        AutomationProperties.SetName(Secret, SecretLabel.Text);
        Secret.PlaceholderText = mode == 1 ? Ui.L("请输入密码") : Ui.L("粘贴你本人的口袋48 Token");
        ClearChallenge();
        Secret.Clear();
        Code.Clear();
        Notify("");
    }

    private void Notify(string message)
    {
        if (center != null) { center.Notify(message); return; }
        RuntimeHelp.IsVisible = false;
        Status.Text = message;
        Status.IsVisible = message.Length > 0;
        if (Status.IsVisible) Dispatcher.UIThread.Post(() =>
        {
            if (lifetime != null && Status.IsVisible) Status.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private async void GetRuntime(object? sender, RoutedEventArgs e)
    {
        if (StartupProbe.Active || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            if (await top.Launcher.LaunchUriAsync(new Uri("https://developer.microsoft.com/microsoft-edge/webview2/#download"))) return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        Notify("https://developer.microsoft.com/microsoft-edge/webview2/");
    }

    private async Task RunAsync(string progress, Func<CancellationToken, Task> action, bool refreshing = false)
    {
        if (busy || leaving || lifetime is not { } source || StartupProbe.Active || session != Account.Token) return;
        busy = true;
        Form.IsEnabled = false;
        if (refreshing) center?.SetRefreshing(true);
        else if (center != null) center.IsEnabled = false;
        Notify(progress);
        var ct = source.Token;
        try { await action(ct); }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                var message = ex switch
                {
                    OperationCanceledException => Ui.L("操作已取消或超时，请重试。"),
                    System.Security.Cryptography.CryptographicException => Ui.L("无法加密登录凭据，请取消记住登录状态后重试。"),
                    UnauthorizedAccessException => Ui.L("无法写入登录凭据，请检查数据目录权限。"),
                    PocketException => ex.Message,
                    ArgumentException or InvalidOperationException or TimeoutException => Ui.L(ex.Message),
                    _ => Ui.L("暂时无法完成操作，请检查网络或稍后重试。")
                };
                foreach (var field in new[] { Secret.Text, Mobile.Text, Code.Text, Account.Token, session })
                    if (!string.IsNullOrWhiteSpace(field)) message = message.Replace(field, "***");
                Notify(message.Length > 180 ? Ui.L("请求未能完成，请稍后重试。") : message);
                if (ex is Sigua.RuntimeMissing) RuntimeHelp.IsVisible = true;
            }
        }
        finally
        {
            if (lifetime == source && !ct.IsCancellationRequested)
            {
                busy = false;
                Form.IsEnabled = true;
                if (refreshing) center?.SetRefreshing(false);
                else if (center != null) center.IsEnabled = true;
            }
        }
    }

    private async void SendSms(object? sender, RoutedEventArgs e) => await RunAsync(Ui.L("正在发送验证码…"), async ct =>
    {
        var challenge = await LoginService.SendSmsAsync(Mobile.Text ?? "", Area.Text ?? "",
            ChallengePanel.IsVisible ? Answer.Text ?? "" : null, ct);
        ct.ThrowIfCancellationRequested();
        if (challenge.Str("question") is { Length: > 0 } question)
        {
            Question.Text = question;
            Answer.ItemsSource = challenge.At("answer").Items().Select(x => x.Str()).ToArray();
            Answer.Text = "";
            ChallengePanel.IsVisible = true;
            Notify(Ui.L("请回答验证问题后再次获取验证码。"));
            return;
        }
        ClearChallenge();
        SendSmsButton.IsEnabled = false;
        seconds = 60;
        SendSmsButton.Content = Ui.L("60 秒后重发");
        cooldown.Start();
        Notify(Ui.L("验证码已发送，请查收短信。"));
    });

    private async void WebSignIn(object? sender, RoutedEventArgs e) => await RunAsync(Ui.L("请在丝瓜官方页面完成授权…"), async ct =>
    {
        Secret.Clear();
        Code.Clear();
        if (TopLevel.GetTopLevel(this) is not Window owner)
            throw new InvalidOperationException(Ui.L("应用主窗口尚未初始化。"));
        var code = await Sigua.AuthorizeAsync(owner, ct);
        ct.ThrowIfCancellationRequested();
        Notify(Ui.L("正在确认登录信息…"));
        var response = await Pocket.PostAsync("/user/api/v2/login/app/app_login", new JsonObject
        {
            ["loginType"] = "SG", ["loginSG"] = new JsonObject { ["sgCode"] = code },
            ["intelligenceToken"] = "", ["deviceToken"] = ""
        }, ct, "");
        string token = response.Str("token");
        if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsControl))
            throw new InvalidOperationException(Ui.L("未收到有效登录凭据，请重新授权。"));
        await LoginService.SignInAsync(2, "", "", token, Remember.IsChecked == true, ct);
        if (!ct.IsCancellationRequested) Close();
    });

    private async void Submit(object? sender, RoutedEventArgs e) => await RunAsync(Ui.L("正在验证登录信息…"), async ct =>
    {
        await LoginService.SignInAsync(Mode.SelectedIndex, Mobile.Text ?? "", Area.Text ?? "",
            Mode.SelectedIndex == 0 ? Code.Text ?? "" : Secret.Text ?? "", Remember.IsChecked == true, ct);
        if (!ct.IsCancellationRequested) Close();
    });

    private async void RefreshProfile(object? sender, RoutedEventArgs e) => await ReadProfileAsync();

    private Task ReadProfileAsync() => RunAsync(Ui.L("正在获取账号资料…"), async ct =>
    {
        await LoadProfileAsync(ct);
        ct.ThrowIfCancellationRequested();
        Notify("");
    }, refreshing: true);

    private async Task LoadProfileAsync(CancellationToken ct)
    {
        if (center is not { } target) return;
        var profile = await Account.ProfileAsync(session, ct);
        ct.ThrowIfCancellationRequested();
        var user = Account.UserRecord(profile);
        var id = user.Str("userId", "id");
        if (session != Account.Token || id.Length == 0 || Account.UserId.Length > 0 && id != Account.UserId)
            throw new InvalidOperationException(Ui.L("无法确认当前账号，请重新登录。"));
        var name = user.Str("nickname", "nickName", "userName");
        if (Account.UserId.Length == 0 || name.Length > 0 && name != Account.Name)
            Account.Activate(session, profile, Account.Remembered);
        else Account.RefreshPortrait(session, user);
        ct.ThrowIfCancellationRequested();
        target.SetProfile(user);
        decimal? balance = null;
        try { balance = await new LiveAccount().Balance(ct); }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            // The wallet is optional. Never display a guessed zero or a previous account's balance.
        }
        ct.ThrowIfCancellationRequested();
        if (session == Account.Token) target.SetBalance(balance);
    }

    private async void SwitchAccount(object? sender, RoutedEventArgs e) => await RunAsync(Ui.L("正在切换账号…"), async ct =>
    {
        await LoginService.SwitchAsync(center?.Linked.SelectedItem as LoginService.LinkedAccount, ct);
        if (!ct.IsCancellationRequested) Close();
    });

    private async void CheckIn(object? sender, RoutedEventArgs e) => await RunAsync(Ui.L("正在签到…"), async ct =>
    {
        var receipt = await LoginService.CheckInAsync(ct);
        if (ct.IsCancellationRequested || session != Account.Token || center == null) return;
        center.SetCheckedIn();
        center.SetBalance(null);
        Notify(receipt);
        try { await LoadProfileAsync(ct); }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            Notify(receipt + Ui.L(" 资料暂未更新。"));
        }
    }, refreshing: true);

    private void SignOut(object? sender, RoutedEventArgs e)
    {
        if (busy || leaving || lifetime == null || StartupProbe.Active || session != Account.Token) return;
        if (Account.TrySignOut()) Close();
        else Notify(Ui.L("无法删除此电脑上保存的登录信息。请检查数据目录权限后重试。"));
    }
}
