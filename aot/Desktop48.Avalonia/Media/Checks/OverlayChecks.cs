using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desktop48.Social;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // Alongside the public online test signal, use synthetic chat to exercise
    // placement without saving other viewers' messages or making purchases.
    private static void CheckOverlays(StreamWriter log)
    {
        var dir=Path.GetDirectoryName(((FileStream)log.BaseStream).Name)!;
        void Check(bool ok,string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            log.WriteLine("PASS "+label);
        }

        void Sample(BulletFeed feed,string file,long time,int width=1100,int height=620)
        {
            double scale=file.StartsWith("Frame") ? 1 : 1.5;
            using var shot=new RenderTargetBitmap(new PixelSize((int)(width*scale),(int)(height*scale)));
            using (var dc=shot.CreateDrawingContext(true))
            using (dc.PushTransform(Matrix.CreateScale(scale,scale)))
            {
                var scene=new Fixture();
                scene.Measure(new Size(width,height));
                scene.Arrange(new Rect(0,0,width,height));
                scene.Render(dc);
                double h=feed.Top ? feed.BandHeight : Math.Min(285,height*.49);
                var bounds=new Rect(0,feed.Top ? 0 : height-h,feed.Top ? width : Math.Min(width,430),h);
                using var clip=dc.PushClip(bounds);
                using var offset=dc.PushTransform(Matrix.CreateTranslation(0,bounds.Y));
                feed.Next(time);
                feed.Draw(dc,bounds.Size,time);
            }
            shot.Save(Path.Combine(dir,file+".png"),PngBitmapEncoderOptions.Default);
        }

        var card=new BulletFeed { Animate=true,Rows=4,Font=16 };
        card.Add("晚风","这个灯光好美啊",false,0);
        card.Add("小满","今晚的造型好好看！",false,400);
        card.Add("橘子汽水","这首歌终于等到了",false,900);
        card.Add("星野","一起挥手吧 💜",false,1800);
        void Gift(string id,string name,long units,long price,long time)
        {
            var notice=new GiftNotice("GIFT_NORMAL",id,name,units.ToString(),"101",time.ToString(),"");
            card.AddGift("小羽",$"送出 {name} × {units}",new LiveChatPanel.Message(Gift:notice,UnitPrice:price),time);
        }
        Gift("22","荧光棒-E",1,1,1300);
        Gift("22","荧光棒-E",47,1,1880);
        Check(card.Combo==48 && !card.Premium,"Same sender and product accumulate in one banner");
        Sample(card,"Comments",2700);
        Gift("33","荧光棒-E",1,1,2730);
        Check(card.Combo==1,"Same display name, distinct sender IDs do not merge");
        Gift("33","星光",2,500,2900);
        Check(card.Combo==2 && card.Premium,"Separate product starts a new banner with reported unit value");
        card.Rows=3;
        card.Portrait=true;
        card.Add("小满","这段编舞真的特别好看，期待下次还能在剧场见到你！",false,3000);
        Sample(card,"Portrait",3650,365,650);
        card.Gifts=false;
        card.Next(3670);
        Check(card.Combo==0 && card.Next(13501)==0 && card.Empty,"Gift switch clears banner and idle timer sleeps after expiry");

        var stage=new BulletFeed { Stage=true,Animate=true };
        stage.Add("晚风","今天的舞台好漂亮",false,0);
        stage.Add("拾光","这个转场太惊艳了！",false,700);
        stage.Add("小满","好喜欢这首歌 💜",false,1200);
        Sample(stage,"Show",1900);

        var top=new BulletFeed { Top=true,Animate=true,Font=17 };
        var flight=top.Flight;
        string[] messages=["这段好好听！","来了来了","前方高能","今晚的舞台好漂亮","这个镜头绝了！","全场一起唱","太棒了","好喜欢这个转场"];
        for (int i=0;i<messages.Length;i++)
        {
            long now=i*825L;
            top.Add("观众",messages[i],false,now);
            flight.Arrange(new Size(1100,top.BandHeight),now,17,4,true);
        }
        Sample(top,"Bilibili",7140);
        Check(flight.Active.Count>=6 && flight.Active[0].X<400,"Multiple lanes scroll right to left at a shared velocity");
        for (int i=0;i<420;i++)
        {
            long now=7200+i*45L;
            top.Add("观众",i%2==0 ? "短" : new string('测',65),false,now);
            top.Next(now);
            flight.Arrange(new Size(i<120 || i>=280 ? 1100 : 368,150),now,17,4,true);
            if (flight.Active.Count>20) throw new InvalidOperationException("Flight list over capacity");
            foreach (var lane in flight.Active.GroupBy(a=>a.Lane))
            {
                double edge=double.NegativeInfinity;
                foreach (var item in lane)
                {
                    if (item.X<edge+35.9) throw new InvalidOperationException("Same-lane collision");
                    edge=item.Right;
                }
            }
        }
        Check(top.Next(50000)==0 && top.Empty,"420 mixed-width arrivals, resize, no collisions and no residual frames");
        top.Animate=false;
        for (int i=0;i<12;i++) top.Add("观众","测试",false,50100);
        flight.Arrange(new Size(620,115),50100,17,3,false);
        Check(flight.Active.Count==3 && flight.Active.All(item=>item.X==12) && top.Next(50100)>4000,
            "Reduced motion uses stationary top rows without animation ticks");
        top.Clear();

        // Opt-in sample reel from the actual drawing code; no capture of the broadcast.
        if (Environment.GetEnvironmentVariable("ADESKTOP48_OVERLAY_PREVIEW")!="1") return;
        card=new BulletFeed { Animate=true,Rows=4,Font=17 };
        top.Animate=true;
        for (int frame=0;frame<300;frame++)
        {
            long t=frame*1000/30;
            switch (frame)
            {
                case 0: card.Add("晚风","这个灯光好美啊",false,t); break;
                case 18: card.Add("小满","今晚的造型好好看！",false,t); break;
                case 36: Gift("22","荧光棒-E",1,1,t); break;
                case 49: card.Add("橘子汽水","这首歌终于等到了",false,t); break;
                case 60: Gift("22","荧光棒-E",9,1,t); break;
                case 71: Gift("22","荧光棒-E",38,1,t); break;
                case 84: card.Add("星野","一起挥手吧 💜",false,t); break;
                case 107: card.Add("芋圆","满场都是荧光棒",false,t); break;
            }
            if (frame>=132 && frame%17==13)
                top.Add("观众",messages[(frame-132)/17%messages.Length],false,t);
            Sample(frame<132 ? card : top,$"Frame{frame:D3}",t,960,540);
        }
    }
}
