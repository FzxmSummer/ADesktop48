using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

public partial class BiliView : UserControl
{
    private enum Section { All, Favorites, Following }
    private readonly BiliAccount account;
    private readonly LoadingSurface skeleton = new() { Feed = true, Show = true, IsVisible = false };
    private Section section;
    private Room[] followed = [];
    private CancellationTokenSource? active, updating, authorizing;
    private Bitmap? qr;
    private bool SignedIn => StartupProbe.Active ? sampleSignedIn : account.SignedIn;
    private bool expired;

    internal void ScrollTop() => ListScroll.ScrollToHome();
    internal void FocusRoom()
    {
        if (Login.IsVisible) { CancelLogin.Focus(); return; }
        Input.Focus();
        Input.SelectAll();
    }
    internal void RefreshPage()
    {
        if (Listings.IsVisible && Refresh.IsEnabled) _ = UpdateRooms(true);
    }

    public BiliView() : this(new BiliAccount()) { }

    internal BiliView(BiliAccount session)
    {
        account = session;
        InitializeComponent();
        SignInHelp.Text = Appearance.English
            ? "Confirm in the Bilibili app. Your session is used for followed rooms and playback requests. Clear the checkbox to sign in for this session only."
            : "请在哔哩哔哩 App 内确认。登录用于读取关注列表和请求直播线路。取消勾选后只在本次使用时登录。";
        RoomBody.Children.Add(skeleton);
        All.Content = Appearance.English ? "All rooms" : "全部直播间";
        OnlySaved.Content = Appearance.English ? "Favorites" : "我的收藏";
        ToolTip.SetTip(OnlySaved, Appearance.English ? "Saved on this device" : "仅保存在本机的直播间");
        AutomationProperties.SetName(Input, Ui.L("输入 B 站直播间号或直播间链接"));
        Refresh.Content = Symbol(Glyph.ArrowClockwise, 18);
        CancelLogin.Content = Symbol(Glyph.Dismiss, 17);
        Caption.Describe(Refresh, Ui.L("刷新状态") + "   F5");
        Caption.Describe(CancelLogin, Ui.L("关闭  Esc"));
        LoginIcon.Content = AboutIcons.BiliMark(24,Avalonia.Media.Brush.Parse("#00A1D6"));
        EmptyIcon.Content = AboutIcons.BiliMark(38,Avalonia.Media.Brush.Parse("#00A1D6"));
        section = SignedIn ? Section.Following : Section.All;
        Buttons();
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        AccountTools.SizeChanged += (_, _) => FitEntry(Bounds.Width);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !Login.IsVisible) return;
            e.Handled = true;
            CancelLoginClick(this, e);
        };
    }

    private void Fit(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 900;
        Grid.SetRow(RoomEntry, stacked ? 1 : 0);
        Grid.SetColumn(RoomEntry, stacked ? 0 : 1);
        Grid.SetColumnSpan(RoomEntry, stacked ? 3 : 1);
        Tools.RowSpacing = stacked ? 9 : 0;
        FitCards(width);
    }

    private void FitCards(double width)
    {
        if (width <= 0) return;
        Cards.Columns = RoomColumns(width, matches.Length);
        FitEntry(width);
    }

    private static int RoomColumns(double width, int roomCount)
    {
        int columns = Math.Clamp((int)((width + 12) / (AppState.Settings.Compact ? 224 : 258)), 1, 8);
        // The five group rooms should fill even the widest row. Keep sparse favorites compact.
        return roomCount > 0 && roomCount < columns && (roomCount >= Groups.Count || width / roomCount < 400)
            ? roomCount : columns;
    }

    private static double ActionsWidth(double width, int columns)
    {
        // Align the entire action group with the last two or three cards, including their gutters.
        double stride = (width + 12) / columns;
        int span = Math.Clamp((int)Math.Round(800 / stride), 2, 3);
        return Math.Clamp(stride * span - 12, 600, 1000);
    }

    private void FitEntry(double width)
    {
        bool wide = width >= 1160 && AccountTools.Bounds.Width > 0;
        RoomEntry.HorizontalAlignment = wide ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        RoomEntry.Width = wide ? ActionsWidth(width, Cards.Columns) - AccountTools.Bounds.Width - Tools.ColumnSpacing
                               : double.NaN;
    }

    private void Buttons()
    {
        Session.Content = SignedIn ? Ui.L("退出 B 站") : Ui.L("扫码登录 B 站");
        Following.Classes.Set("active", section == Section.Following);
        OnlySaved.Classes.Set("active", section == Section.Favorites);
        All.Classes.Set("active", section == Section.All);
        ToolTip.SetTip(Following, SignedIn ? Ui.L("正在开播的关注列表") : Ui.L("请先扫码登录 B 站"));
    }

    private void Choose(object? sender, RoutedEventArgs e)
    {
        var next = sender == Following ? Section.Following : sender == OnlySaved ? Section.Favorites : Section.All;
        if (next == Section.Following && (!SignedIn || expired)) { StartLogin(); return; }
        if (section != next) Select(next);
        else ScrollTop();
    }

    internal void ShowFollowing()
    {
        if (SignedIn && !expired && section != Section.Following) Select(Section.Following);
    }

    private void Select(Section next)
    {
        CancelActions();
        section = next;
        pageIndex = 0;
        Buttons();
        ScrollTop();
        _ = UpdateRooms(false);
    }

    private void AccountClick(object? sender, RoutedEventArgs e)
    {
        if (active == null) return;
        if (!SignedIn) { StartLogin(); return; }
        try
        {
            if (StartupProbe.Active) sampleSignedIn = false;
            else account.SignOut();
            followed = [];
            expired = false;
            Select(Section.All);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(Ui.L("账号状态更新失败，请检查本地存储权限。"), true);
        }
    }

    private void StartLogin()
    {
        if (active == null || Login.IsVisible) return;
        updating?.Cancel();
        CancelActions();
        Listings.IsVisible = skeleton.IsVisible = false;
        Login.IsVisible = true;
        Login.ScrollToHome();
        CancelLogin.Focus();
        _ = LoadQr();
    }

    private void RetryLoginClick(object? sender, RoutedEventArgs e) => _ = LoadQr();

    private void DropQr()
    {
        QrImage.Source = null;
        qr?.Dispose();
        qr = null;
    }

    private async Task LoadQr()
    {
        if (active == null || authorizing != null || !Login.IsVisible) return;
        using var request = authorizing = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
        var ct = request.Token;
        RetryLogin.IsVisible = false;
        DropQr();
        QrWaiting.IsVisible = true;
        LoginStatus.Text = "";
        try
        {
            var (png,key) = StartupProbe.Active ? SampleQr() : await BiliAccount.Begin(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(png);
                QrImage.Source = qr = new Bitmap(stream);
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(png); }
            QrWaiting.IsVisible = false;
            LoginStatus.Text = Ui.L("请用哔哩哔哩 App 扫码");
            if (StartupProbe.Active) return;
            var cookies = await BiliAccount.Poll(key, text => LoginStatus.Text = text, ct);
            ct.ThrowIfCancellationRequested();
            account.Accept(cookies, Remember.IsChecked == true);
            expired = false;
            followed = [];
            HideLogin();
            Select(Section.Following);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested) return;
            DropQr();
            QrWaiting.IsVisible = false;
            LoginStatus.Text = ex is IOException and not FileNotFoundException
                ? ex.Message : Ui.L("登录未完成，请检查网络或存储权限。");
            RetryLogin.IsVisible = true;
        }
        finally { if (authorizing == request) authorizing = null; }
    }

    private void HideLogin()
    {
        authorizing?.Cancel();
        authorizing = null;
        DropQr();
        Login.IsVisible = false;
        Listings.IsVisible = true;
    }

    private void CancelLoginClick(object? sender, RoutedEventArgs e)
    {
        HideLogin();
        Session.Focus();
        if (!expired || section != Section.Following) _ = UpdateRooms(false);
    }

    private void RefreshClick(object? sender, RoutedEventArgs e) => RefreshPage();
    private void EmptyClick(object? sender, RoutedEventArgs e)
    {
        if (section == Section.Following && expired) StartLogin();
        else if (section == Section.Favorites && Saved.Count == 0) FocusRoom();
        else RefreshPage();
    }

    private void Report(string text, bool error = false, bool retry = false)
    {
        Message.Text = text;
        Message.Foreground = error ? Skin.Risk : Muted;
        ToolTip.SetTip(Message, text);
        RetryRooms.IsVisible = retry && matches.Length > 0;
    }

    private async Task UpdateRooms(bool force)
    {
        if (active == null || !Listings.IsVisible) return;
        updating?.Cancel();
        using var request = updating = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
        var ct = request.Token;
        Refresh.IsEnabled = false;
        try
        {
            Display();
            Empty.IsVisible = false;
            skeleton.IsVisible = matches.Length == 0;
            if (section == Section.Following)
            {
                if (expired) throw new BiliAccount.Expired();
                Report(Ui.L("正在同步 B 站关注的直播…"));
                var result = StartupProbe.Active ? SampleFollows() : await account.Followed(force,ct);
                ct.ThrowIfCancellationRequested();
                followed = result;
                expired = false;
            }
            else if (force || DateTime.UtcNow - refreshed > TimeSpan.FromMinutes(2) ||
                     ListedIds().Any(id => !rooms.ContainsKey(id)))
            {
                Report(Ui.L("正在更新直播间状态…"));
                await RefreshAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            Display();
            ShowCount();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested) return;
            if (ex is BiliAccount.Expired)
            {
                expired = true;
                followed = [];
                Buttons();
                Display();
            }
            var message = ex is IOException ? ex.Message :
                section == Section.Following ? Ui.L("关注列表加载失败，请稍后刷新。") : Ui.L("未能读取房间信息，请检查房间号或稍后重试。");
            Report(message, true, retry: true);
            if (matches.Length == 0) ShowEmpty(message, expired ? Ui.L("扫码登录 B 站") : Ui.L("重试"));
        }
        finally
        {
            if (updating == request)
            {
                updating = null;
                skeleton.IsVisible = false;
                Refresh.IsEnabled = true;
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        active = new();
        Buttons();
        _ = UpdateRooms(false);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        active?.Cancel();
        active?.Dispose();
        active = null;
        CancelActions();
        HideLogin();
        updating = null;
        Refresh.IsEnabled = Add.IsEnabled = true;
        skeleton.IsVisible = false;
        base.OnDetachedFromVisualTree(e);
    }
}
