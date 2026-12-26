using Avalonia.Controls;

namespace Desktop48.Media;

internal sealed partial class PurchaseWindow
{
    internal static void CheckPicker(Action<bool,string> check, Action<Control,int,int,string> snapshot)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        var target = new PurchaseTarget(PurchaseKind.Live, "1002", "1001", "林晚晴");
        check(target.Blocked && new PurchaseTarget(PurchaseKind.Room, "1003","","").Blocked &&
            !new PurchaseTarget(PurchaseKind.Question, "", "1001", "林晚晴").Blocked,
            "Gifting is off by default for both rooms and live streams without blocking Q&A");
        var notice = LivePlayback.GiftNotice();
        var message = (Control)notice.Content!;
        notice.Content = null;
        snapshot(new Border { Background=Skin.Surface, Child=message },(int)notice.Width,154,"GiftsDisabled");
        notice.Close();
        check(PlayerSettings.SetGiftSending(true) && !target.Blocked, "Gift permission can be enabled in the isolated profile");
        var window = new PurchaseWindow(target);
        try
        {
            var route = new GiftRoute("1001","林晚晴","1002",0,"1234","test");
            GiftChoice[] demo = [
                new("1","荧光棒",true,26,0,"背包",""),
                new("2","星光荧光棒",false,0,3,"应援",""),
                new("3","鲜花",false,0,8,"花园",""),
                new("4","星星",true,1,0,"背包",""),
                new("5","晚风",false,0,48,"礼物",""),
                new("6","彩色气球",false,0,20,"礼物","")
            ];
            var content = (Control)window.Content!;
            window.Content = null;
            void Preview(string name) => snapshot(content,(int)window.Width,(int)window.Height,name);
            check(window._form.Content==null && !window.IsVisible, "Gift picker remains closed without a user action");
            window.PresentGifts(new(route,demo));
            window.Balance(128);
            check(window._gifts.ItemCount==2 && window._gifts.SelectedIndex<0 && !window._review.IsEnabled &&
                window._gifts.Items.Cast<GiftChoice>().All(LightStick) && LightStick(demo[0] with {Name="螢光棒"}) &&
                LightStick(demo[0] with {Name="Light stick"}) && !LightStick(demo[3]), "Light sticks are separate with no automatic paid selection");
            window._gifts.SelectedIndex=0;
            window._quantity.Text="5";
            Preview("LightSticks");
            check(window.BuildOrder() is { Cost:0, Quantity:5, Gift.Pocket:true } &&
                window._review.IsEnabled && window._presets.ItemCount==3, "Light sticks from inventory do not consume paid balance");
            window._quantity.Text="27";
            check(window.BuildOrder()==null, "Inventory cap applies to free light sticks");
            window.SwitchGroup(false);
            check(window._gifts.ItemCount==4 && window._gifts.SelectedIndex<0 && window.BuildOrder()==null &&
                !window._review.IsEnabled && window._limits==null, "Switching groups clears selection, quantity, price and review state");
            window._gifts.SelectedIndex=0;
            window._quantity.Text="5";
            Preview("Gifts");
            check(window.BuildOrder() is { Cost:40, Quantity:5, Gift.Name:"鲜花" } && window._review.IsEnabled,
                "Paid gift review identifies the selected recipient, amount and price");
            window.PresentGifts(new(route,[demo[3]]));
            check(window._gifts.ItemCount==1 && !window._sticks.IsEnabled && window._others.IsEnabled &&
                window._gifts.SelectedIndex<0, "Catalog without light sticks opens the available group only");
            window._gifts.SelectedIndex=0;
            PlayerSettings.SetGiftSending(false);
            check(window.BuildOrder()==null && !window._review.IsEnabled && !window._form.IsEnabled &&
                window._status.Text==PlayerSettings.GiftDisabledMessage, "Disabling gifting cancels review in an already open dialog");
        }
        finally
        {
            window.Close();
            PlayerSettings.SetGiftSending(false);
        }
    }
}
