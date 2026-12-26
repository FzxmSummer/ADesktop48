using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desktop48.Members;

namespace Desktop48.Media;

internal sealed partial class BulletFeed
{
    private sealed class Banner(string sender,string name,string owner,string product,long now)
    {
        internal readonly string Sender=sender, Name=name, Owner=owner, Product=product;
        internal readonly long Born=now;
        internal long Updated=now, Units, Price;
        internal readonly bool Stick=PurchaseWindow.IsStick(name);
        internal bool Gold => !Stick && Price>=1000;
        internal IBrush Beam=Pink, Wash=Violet;
        internal FormattedText? Label, Number;
        internal double Width, Font;
    }

    private static readonly IBrush Pink=Brush.Parse("#FF95C8"), Gold=Brush.Parse("#FFE494"),
        Cream=Brush.Parse("#FFF2DC"), Lilac=Brush.Parse("#CEAAFF");
    private static readonly Pen Edge=new(Brush.Parse("#54FFE2FF"),1), Bow=new(Cream,1.6);
    private static readonly IBrush Violet=Wash(Color.Parse("#B250B5"));
    private static readonly IBrush Amber=Wash(Color.Parse("#FFAE48"));
    private Banner? _gift;
    internal long Combo => _gift?.Units ?? 0;
    internal bool Premium => _gift?.Gold==true;
    internal string HostId="";
    internal Action<string>? IconChanged;
    internal Bitmap? Icon;
    private string iconUrl="";

    private static IBrush Wash(Color c)
    {
        Color Shade(byte a,double t) => Color.FromArgb(a,(byte)(26+c.R*t),(byte)(16+c.G*t),(byte)(45+c.B*t));
        return new LinearGradientBrush
        {
            StartPoint=new RelativePoint(0,.5,RelativeUnit.Relative), EndPoint=new RelativePoint(1,.5,RelativeUnit.Relative),
            GradientStops={ new(Shade(230,.26),0),new(Shade(212,.47),.55),new(Shade(153,.38),1) }
        };
    }

    private void SetIcon(string url)
    {
        if (url==iconUrl) return;
        iconUrl=url;
        Icon=null;
        IconChanged?.Invoke(url);
    }

    private void ClearGift()
    {
        _gift=null;
        SetIcon("");
    }

    internal void AddGift(string sender,string body,LiveChatPanel.Message? message,long now)
    {
        if (!Gifts || Top) return;
        var notice=message?.Gift;
        int split=body.LastIndexOf('×');
        string title=split<0 ? body : body[..split].Trim();
        string name=notice?.Name ?? title;
        string owner=notice?.Sender ?? "";
        string product=notice?.Product ?? "";
        if (!long.TryParse(notice?.Amount ?? (split<0 ? "1" : body[(split+1)..]),out long count) || count is <=0 or >99999999) count=1;
        var gift=_gift;
        if (gift==null || now-gift.Updated>2500 || gift.Name!=name || gift.Product!=product ||
            owner.Length==0 || gift.Owner!=owner)
        {
            gift=_gift=new Banner(Shorten(sender,15),name,owner,product,now);
            if (gift.Stick)
            {
                var parts=name.Split(['-','－','·'],StringSplitOptions.TrimEntries);
                var team=parts.Length>1 ? parts[^1] : "";
                var color=MemberDirectory.CachedTeamColor(team,HostId);
                if (!Color.TryParse("#"+color,out var c))
                {
                    c=Color.Parse(team.ToUpperInvariant() switch
                    {
                        "SII"=>"#90CCEA","NII"=>"#AD85BA","HII"=>"#F39800","X"=>"#B1D61B",
                        "XII"=>"#00BE6E","FT"=>"#41B400","B"=>"#FF2471","J"=>"#006AB7",
                        "E"=>"#0CC8C3","G"=>"#AAC913","NIII"=>"#FFD700","Z"=>"#EA627C",
                        "C"=>"#FEBA07","K"=>"#FF5043","CII"=>"#E60000","GII"=>"#00559B",
                        "SIII"=>"#E70095","HIII"=>"#4F008C",_=>"#EF84D2"
                    });
                }
                gift.Beam=new SolidColorBrush(c);
                gift.Wash=Wash(c);
            }
            SetIcon(gift.Stick ? "" : message?.GiftIcon ?? "");
        }
        gift.Updated=now;
        gift.Units=Math.Min(999999999,gift.Units+count);
        gift.Price=Math.Min(1000,gift.Price+(message?.UnitPrice ?? 0)*count);
        gift.Number=gift.Label=null;
    }

    private void DrawGift(DrawingContext dc,Banner gift,double x,double y,double width,long now)
    {
        double age=now-gift.Born, since=now-gift.Updated;
        double enter=Animate ? Math.Clamp(age/320d,0,1) : 1;
        double slide=(1-enter)*(1-enter)*(1-2.1*enter);
        double pulse=Animate && since<180 ? Math.Sin(Math.PI*since/180d) : 0;
        double em=Math.Clamp(Font,13,17);
        if (gift.Label==null || gift.Width!=width || gift.Font!=em)
        {
            gift.Width=width;
            gift.Font=em;
            gift.Number=Text($"× {gift.Units}",em+4,Math.Min(width*.39,130),1,Gold);
            gift.Number.SetFontWeight(FontWeight.Bold);
            gift.Number.SetFontStyle(FontStyle.Italic);
            string verb=Appearance.English ? " sent " : " 送出 ";
            string title=gift.Name.StartsWith("送出") || gift.Name.StartsWith("Sent ") ? " "+gift.Name : verb+gift.Name;
            gift.Label=Text(gift.Sender+title,em,width-73-gift.Number.Width,1,Brushes.White);
            if (gift.Sender.Length>0) gift.Label.SetForegroundBrush(gift.Gold ? Gold : Brush.Parse("#FFC9F6"),0,gift.Sender.Length);
        }
        var number=gift.Number!;
        var text=gift.Label;
        double w=Math.Min(width,Math.Ceiling(text.Width+number.Width)+73);
        using var move=dc.PushTransform(Matrix.CreateTranslation(x-43*slide,y));
        using var fade=dc.PushOpacity(Animate ? Ease(enter)*Math.Clamp((GiftDwell-since)/360d,0,1) : 1);
        dc.DrawRectangle(gift.Gold ? Amber : gift.Wash,Edge,new Rect(0,0,w,41),20.5,20.5);
        using (dc.PushTransform(Matrix.CreateTranslation(23,20)))
        {
            if (gift.Stick)
            {
                void Stick(double dx,double angle,IBrush color)
                {
                    using var offset=dc.PushTransform(Matrix.CreateTranslation(dx,0));
                    using var rotation=dc.PushTransform(Matrix.CreateRotation(angle));
                    dc.DrawRectangle(Cream,null,new Rect(-1.7,5,3.4,10),1,1);
                    dc.DrawRectangle(color,null,new Rect(-3.2,-16,6.4,23),3,3);
                    dc.DrawRectangle(Brushes.White,null,new Rect(-1,-14,2,18),1,1);
                }
                Stick(-5,.21,gift.Beam);
                Stick(5,.51,Lilac);
            }
            else if (Icon!=null)
            {
                double ratio=32/Math.Max(Icon.Size.Width,Icon.Size.Height);
                double iw=Icon.Size.Width*ratio, ih=Icon.Size.Height*ratio;
                dc.DrawImage(Icon,new Rect(-iw/2,-ih/2,iw,ih));
            }
            else
            {
                dc.DrawEllipse(null,Bow,new Point(-4,-9),4.5,3);
                dc.DrawEllipse(null,Bow,new Point(4,-9),4.5,3);
                dc.DrawRectangle(gift.Gold ? Gold : Pink,null,new Rect(-10,-4,20,16),3,3);
                dc.DrawRectangle(Cream,null,new Rect(-12,-6,24,6),2,2);
                dc.DrawRectangle(Gold,null,new Rect(-2.5,-6,5,18),1,1);
            }
        }
        for (int i=0;i<(gift.Gold ? 5 : 2);i++)
        {
            double t=Animate ? Math.Min(since/650d,1) : 1;
            double dx=i==0 ? 7 : i==1 ? 38 : w-7-13*(i-2);
            double dy=(i%2==0 ? 11 : 32)-4*Math.Sin(t*Math.PI+i);
            double radius=1.8+.9*Math.Cos(t*2*Math.PI+i);
            dc.DrawEllipse(Cream,null,new Point(dx,dy),radius,.65);
            dc.DrawEllipse(Cream,null,new Point(dx,dy),.65,radius);
        }
        dc.DrawText(text,new Point(45,(41-text.Height)/2));
        using var anchor=dc.PushTransform(Matrix.CreateTranslation(w-15-number.Width/2,20.5));
        using var bounce=dc.PushTransform(Matrix.CreateScale(1+.13*pulse,1+.13*pulse));
        dc.DrawText(number,new Point(-number.Width/2,-number.Height/2));
    }
}
