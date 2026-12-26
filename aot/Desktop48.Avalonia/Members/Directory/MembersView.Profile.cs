using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Members;

public sealed partial class MembersView
{
    // Snapshot the actual sort order for this visit. An update to a follow
    // flag may refresh the underlying list while the sheet is still open.
    private void Detail(Member person)
    {
        var order = sections.SelectMany(s=>s.Entries).Select(e=>e.Person).Distinct().ToArray();
        if (!order.Contains(person)) order = [person];
        ShowCard(order,Array.IndexOf(order,person));
    }

    private void ShowCard(Member[] order,int index,int direction=0)
    {
        var member = order[index];
        var color = TeamColor(member.TeamColor);
        var records = member.HasAccount ? ElectionArchive.History(member.UserId).ToArray() : [];
        var profile = member.Profile.Split('\n',StringSplitOptions.RemoveEmptyEntries)
            .Select(line=>line.Split("    ",2)).Where(x=>x.Length==2 && x[1].Length>0).ToArray();
        string Field(string label) => profile.FirstOrDefault(v=>v[0]==label)?[1] ?? "";
        var details = new StackPanel { Spacing=14, Margin=new Thickness(0,0,8,8) };
        var avatar = new Border { BorderBrush=color, BorderThickness=new Thickness(2), Padding=new Thickness(3),
            CornerRadius=new CornerRadius(40), Child=Portrait(member.Avatar,member.Initial,52) };
        var title = Label(member.Name,24,Ink,true);
        title.Name = "MemberName";
        var alias = string.Join("   ·   ",new[]{member.Pinyin,member.Nickname}.Where(x=>x.Length>0));
        var identity = Column(title,Label(alias,12,Muted));
        identity.Children[1].IsVisible = alias.Length>0;
        var status = new Border { Background=Tint(color,38), Padding=new Thickness(10,5),
            CornerRadius=new CornerRadius(16),VerticalAlignment=VerticalAlignment.Center,
            Child=Label(Ui.L(member.State),12,Ink,true) };
        details.Children.Add(Row("Auto,*,Auto",avatar,identity,status));

        var stats = new Grid { ColumnSpacing=7 };
        void Stat(string label,string value)
        {
            if (value.Length==0) return;
            var number=Label(value,14,Ink,true);
            number.TextWrapping=TextWrapping.Wrap;
            var text = Column(Label(label,12,Muted),number);
            var cell = new Border { Background=Tint(color,26),CornerRadius=new CornerRadius(12),
                Padding=new Thickness(10,9),Child=text };
            ToolTip.SetTip(cell,value);
            Grid.SetColumn(cell,stats.Children.Count);
            stats.ColumnDefinitions.Add(new ColumnDefinition(stats.Children.Count==0 ? 1.2 : 1,GridUnitType.Star));
            stats.Children.Add(cell);
        }
        var period=member.Period;
        if (member.Group.Length>0 && period.StartsWith(member.Group,StringComparison.OrdinalIgnoreCase) && period.Length>member.Group.Length)
            period=period[member.Group.Length..].Trim();
        Stat(Ui.L("期数"),period);
        Stat(Ui.L("身高"),Field("身高"));
        Stat(Text("下次生日","Birthday"),BirthdayDistance(member.Birthday));
        if (records.Length>0) Stat(Text("最佳名次","Best rank"),"#"+records.Min(r=>r.Rank));
        if (stats.Children.Count>0) details.Children.Add(stats);
        details.Children.Add(ProfileActions(member));
        if (records.Length>0)
        {
            details.Children.Add(Row("Auto,*",Symbol(Glyph.Trophy),Label(Text("历届总选","Election results"),16,Ink,true)));
            var results = new WrapPanel();
            foreach (var result in records)
            {
                var link = Tile(Row("Auto,Auto",Label(result.Year.ToString(),12,Muted),
                    Label("#"+result.Rank,14,Accent,true)), () => { sheet.Close(); showRanks(result); });
                link.Name="ProfileRank";
                link.Padding = new Thickness(10,7);
                link.Margin = new Thickness(0,0,7,6);
                ToolTip.SetTip(link,result.Theme);
                results.Children.Add(link);
            }
            details.Children.Add(results);
        }
        var fields = new StackPanel { Spacing=9 };
        foreach (var pair in profile)
        {
            if (pair[0] is "昵称" or "期数" or "身高") continue;
            var value = Paragraph(pair[1]);
            value.FontSize=13;
            value.LineHeight=20;
            fields.Children.Add(Row(Appearance.English ? "105,*" : "72,*",Label(Ui.L(pair[0]),13,Muted),value));
        }
        if (fields.Children.Count!=0)
        {
            details.Children.Add(Label(Text("基本资料","Profile"),16,Ink,true));
            details.Children.Add(fields);
        }
        if (member.Experience.Length>0)
        {
            details.Children.Add(Label(Text("成员经历","Highlights"),16,Ink,true));
            details.Children.Add(Paragraph(member.Experience,Muted));
        }

        void Move(int delta)
        {
            if ((uint)(index+delta)<order.Length) ShowCard(order,index+delta,delta);
        }
        var previous = Tool(Glyph.ChevronUp,Text("上一位成员  ↑","Previous member  ↑"),()=>Move(-1));
        var next = Tool(Glyph.ChevronDown,Text("下一位成员  ↓","Next member  ↓"),()=>Move(1));
        previous.Name="PreviousMember";
        next.Name="NextMember";
        previous.IsEnabled=index>0;
        next.IsEnabled=index<order.Length-1;
        var close = Tool(Glyph.Dismiss,Ui.L("关闭  Esc"),()=>sheet.Close());
        var header = Row("Auto,*,Auto,Auto,Auto,Auto",new Border { Background=color,Width=5,Height=20,CornerRadius=new CornerRadius(3) },
            Label(member.TeamLine.Length>0 ? member.TeamLine : Ui.L("成员资料"),17,Ink,true),
            Label($"{index+1} / {order.Length}",12,Muted),previous,next,close);
        var gallery = Gallery(member,color,out var turn);
        var body = Row("0.86*,1.4*",gallery,new ScrollViewer { Content=details });
        body.ColumnSpacing = 20;
        var card = PanelCard(Rows("Auto,*",header,body),20);
        card.KeyDown += (_,e) =>
        {
            if (e.KeyModifiers!=KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Up: Move(-1); break;
                case Key.Down: Move(1); break;
                case Key.Left: turn(-1); break;
                case Key.Right: turn(1); break;
                default: return;
            }
            e.Handled=true;
        };
        sheet.Show(card,close,706,wide:true);
        if (memberMotion)
        {
            Entrance.Animate(gallery,0,direction==0 ? 18 : direction*26,0,245,.45f);
            for (int i=0;i<Math.Min(6,details.Children.Count);i++)
                Entrance.Animate(details.Children[i],direction==0 ? 16 : 0,direction*13,15*i,190,.46f);
        }
    }

    private static string BirthdayDistance(string key)
    {
        var today=DateTime.Today;
        for (int year=today.Year; year<=today.Year+8; year++)
        {
            if (!DateTime.TryParseExact($"{year}-{key}","yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out var day) || day<today) continue;
            int days=(day-today).Days;
            return days==0 ? Ui.L("今天") : Text($"{days} 天",days==1 ? "Tomorrow" : $"{days} days");
        }
        return "";
    }

    private Control Gallery(Member member,SolidColorBrush color,out Action<int> turn)
    {
        var photos=member.Photos.Append(member.Avatar).Select(Images.Normalize).Where(x=>x.Length>0).Distinct().ToArray();
        var initial=Label(member.Initial,70,Ink,true);
        initial.HorizontalAlignment=HorizontalAlignment.Center;
        initial.Opacity=.42;
        var canvas=new Grid { Children={initial},ClipToBounds=true };
        var footer=Label("",12,Ink,true);
        footer.TextAlignment=TextAlignment.Center;
        var frame=new Border
        {
            Background=Skin.Surface, CornerRadius=new CornerRadius(17), ClipToBounds=true,
            BorderBrush=Tint(color,88), BorderThickness=new Thickness(1), Child=canvas
        };
        var strip=new StackPanel { Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Center };
        int current=0;
        bool failed=false;
        Image? shown=null, pending=null;
        var controls=Row("Auto,*,Auto",
            Tool(Glyph.ChevronLeft,Text("上一张  ←","Previous photo  ←"),()=>Change(-1)), strip,
            Tool(Glyph.ChevronRight,Text("下一张  →","Next photo  →"),()=>Change(1)));
        controls.IsVisible=photos.Length>1;
        var gallery=Rows("*,Auto,Auto",frame,footer,controls);
        gallery.RowSpacing=8;
        for(int i=0;i<photos.Length;i++)
        {
            int index=i;
            var link=ActionButton("",()=>Change(index-current));
            link.Classes.Add("cover");
            link.Content=new Border {Width=21,Height=6,CornerRadius=new CornerRadius(4)};
            link.Height=30;
            Avalonia.Automation.AutomationProperties.SetName(link,Text($"第 {i+1} 张",$"Photo {i+1}"));
            strip.Children.Add(link);
        }
        void Change(int delta)
        {
            if(photos.Length==0 || delta==0 && !failed && (shown!=null || pending!=null)) return;
            failed=false;
            current=(current+delta+photos.Length)%photos.Length;
            for(int i=0;i<strip.Children.Count;i++)
                ((Border)((Button)strip.Children[i]).Content!).Background=i==current ? color : Skin.Line;
            if(pending!=null) canvas.Children.Remove(pending);
            var next=new Image {Name="MemberPortrait",Stretch=Stretch.Uniform};
            pending=next;
            string count=$"{current+1}  /  {photos.Length}";
            footer.Text=count+"   …";
            canvas.Children.Add(next);
            Images.BindPhoto(next,photos[current],720,bitmap=>
            {
                next.Source=bitmap;
                if(bitmap==null || pending!=next) return;
                if(shown!=null) canvas.Children.Remove(shown);
                shown=next;
                pending=null;
                initial.IsVisible=false;
                footer.Text=count;
                if(memberMotion) Entrance.Animate(next,Math.Sign(delta)*20,0,0,210,.28f);
            },()=>
            {
                if(pending!=next) return;
                canvas.Children.Remove(next);
                pending=null;
                if(shown==null && current==0 && photos.Length>1 && photos[^1]==Images.Normalize(member.Avatar))
                    Change(photos.Length-1);
                else { failed=true; footer.Text=Text("图片加载失败，点击重试","Photo unavailable · Retry"); }
            });
        }
        footer.PointerPressed+=(_,_)=>{ if(failed) Change(0); };
        turn=Change;
        footer.IsVisible=photos.Length>0;
        Change(0);
        return gallery;
    }
}
