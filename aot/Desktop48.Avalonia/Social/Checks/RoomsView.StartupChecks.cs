using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Members;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Use the same virtualized sidebar and row templates as the application,
    // with an isolated directory, missing rooms and a delayed preview batch.
    internal static void CheckStartupRows(Action<bool,string> check, string output)
    {
        if (!Sample) throw new InvalidOperationException();
        const int w = 2100, h = 1040;
        foreach (bool interrupt in new[] { true, false })
        {
            var page = new RoomsView { Width = w, Height = h };
            page.AttachedToVisualTree += (_,_) =>
            {
                page.pins = new(initial:["1001","1002","1003"]);
                foreach ((string id, string name) in new[] { ("1011","陈夏"), ("1012","周珊"), ("1013","沈晴") })
                {
                    page.directoryById[id] = new Member
                    {
                        UserId=id, Name=name, Group="SNH48", Team="Team NII", TeamColor="C979B6"
                    };
                    page.peers.Add(new Peer(id, id, name, "", "SNH48  TEAM NII") { IsRoom=true });
                }
                page.ApplySearch();
            };
            using var surface = new EmbeddableControlRoot { Width=w, Height=h, Content=page };
            surface.Prepare();
            void Layout()
            {
                page.Measure(new Size(w,h));
                page.Arrange(new Rect(0,0,w,h));
                page.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                page.UpdateLayout();
            }
            var list = page.People;
            bool Readable()
            {
                var rows = list.GetRealizedContainers().Where(x => x.IsEffectivelyVisible).ToArray();
                return rows.Length == 13 && rows.All(row =>
                    row.Opacity == 1 && row.IsEnabled &&
                    (ElementComposition.GetElementVisual(row) is not { } layer ||
                        layer.Opacity == 1 && layer.Translation == default) &&
                    row.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                        t.Classes.Contains("peerName") && t.Opacity == 1 && t.IsEffectivelyVisible &&
                        t.Bounds.Height > 0 && !string.IsNullOrWhiteSpace(t.Text)));
            }
            bool Settled() => list.GetVisualDescendants().OfType<Border>()
                .Count(b => b.Classes.Contains("entranceWash") && b.Opacity == 1) == 13;
            Layout();
            check(Entrance.Count(list)==13 && Readable(), "All 13 room rows including two without previews are readable from the first layout");
            if (!interrupt)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(550));
                Dispatcher.UIThread.MainLoop(timeout.Token);
                Layout();
                check(Readable() && Settled(), "Uninterrupted entrance restores all 13 team backgrounds without fading the row");
                continue;
            }
            page.sortOnPreview = true;
            page.ReceivePreviews(new Dictionary<string,ChatMessage>
            {
                ["1011"] = new ChatMessage("late",page.peers.Max(p=>p.Updated)+5000,"陈夏","1011","","晚点见～","","","","")
            });
            page.ApplySearch();
            Layout();
            check(Readable() && Settled() && page.displayed[3].Peer.Id=="1011" &&
                page.displayed.Take(3).All(e=>e.Pinned) && page.displayed.Count(e=>e.Peer.Updated==0)==2,
                "A delayed preview reorders rows during entry, keeps the three pins and leaves unavailable rows fully visible");
            page.Search.Text = "1011";
            page.ApplySearch();
            Layout();
            bool filtered = list.ItemCount==1;
            page.Search.Clear();
            page.ApplySearch();
            page.SetPageActive(false);
            page.SetPageActive(true);
            Layout();
            check(filtered && Readable() && Settled(), "Search, row recycling and a parked room page never inherit partial opacity");
            var card = page.Sidebar;
            using var image = new RenderTargetBitmap(new PixelSize((int)card.Bounds.Width,(int)card.Bounds.Height));
            image.Render(card);
            image.Save(Path.Combine(output,"Room-restart.png"), PngBitmapEncoderOptions.Default);
        }
    }
}
