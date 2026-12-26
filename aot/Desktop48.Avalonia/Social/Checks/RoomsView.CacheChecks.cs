using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Exercise the normal file reader, decoder and virtualized rows in the
    // isolated UI harness. A missing .thumb cannot fall back to HTTP in Sample.
    internal void CheckRoomMediaCache(Action<bool,string> check, Action layout, Action away, Action back)
    {
        if (!Sample || direct || !mounted || active == null || !SameSession || !FollowingLive)
            throw new InvalidOperationException("Expected an isolated member room.");
        const int rounds = 12, count = 50, width = 480;
        var first = active;
        var other = displayed.First(x => x.Peer.Id != first.Id).Peer;
        var previous = (Scope.SelectedIndex, sampleHistory, Recent: recent.ToArray(), showDetails);
        var label = "Full";
        string folder = Directory.CreateDirectory(Path.Combine(AppState.DataFolder, "thumbs")).FullName;
        string prefix = $"https://example.invalid/room-cache-{Guid.NewGuid():N}-";
        List<string> files = [];
        Dictionary<string,Bitmap> decoded = [];
        int requests = 0, changes = 0, empty = 0, loading = 0, blanks = 0, samples = 0;

        ChatMessage[] Page(Peer peer, int index)
        {
            var rows = new ChatMessage[count];
            for (int i = 0; i < count; i++)
            {
                var id = $"cache-{index}-{i}";
                bool photo = i >= count - 2;
                string url = photo ? prefix + id : "";
                int height = photo ? 160 + (index * 2 + i % 2) * 8 : 0;
                if (photo)
                {
                    string path = Path.Combine(folder, Images.TestThumbnailName(url,width));
                    using var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
                    using (var dc = bitmap.CreateDrawingContext())
                        dc.FillRectangle(index == 0 ? Brushes.Teal : Brushes.SteelBlue, new Rect(0,0,width,height));
                    files.Add(path);
                    bitmap.Save(path, new JpegBitmapEncoderOptions { Quality = 88 });
                }
                rows[i] = new ChatMessage(id, 1_720_000_000_000L + i * 1000L, peer.Name, peer.Id, "",
                    photo ? "" : "消息 " + i, "", url, "", "")
                {
                    ServerMessageId = (ulong)(20_000 + index * count + i),
                    ImageWidth = photo ? width : 0, ImageHeight = height
                };
            }
            return rows;
        }

        // Inspect the two actual image controls at the tail. Matching the URL
        // alone would miss a recycled row displaying the previous room's photo.
        bool Pictures(RoomLine[] rows, bool cold)
        {
            if (rows.Length != count) return false;
            for (int index = count - 2; index < count; index++)
            {
                var row = rows[index];
                var photo = Feed.ContainerFromIndex(index)?.GetVisualDescendants()
                    .OfType<RoomThumbnail>().FirstOrDefault(x => ReferenceEquals(x.DataContext, row));
                if (photo is not { IsEffectivelyVisible:true, Bounds.Height:>0, Source:Bitmap image } ||
                    image.PixelSize != new PixelSize(width, row.Message.ImageHeight)) return false;
                if (cold) decoded.TryAdd(row.Message.Picture, image);
                if (!ReferenceEquals(image, decoded.GetValueOrDefault(row.Message.Picture))) return false;
            }
            return true;
        }

        RoomLine[] Open(Peer peer, int index)
        {
            SelectMember(peer.Id);
            ClearMessages();
            var page = Page(peer, index);
            sampleHistory = (_,_) =>
            {
                requests++;
                return Task.FromResult(new HistoryPage(page, page[0].Time, page[0].Time, false));
            };
            _ = ReadAsync(0, threadSource!.Token, first:true);
            layout();
            var rows = messages.ToArray();
            long until = Environment.TickCount64 + 4000;
            while (!Pictures(rows, true) && Environment.TickCount64 < until)
            {
                System.Threading.Thread.Sleep(3);
                layout();
            }
            return rows;
        }

        void Changed(object? sender, NotifyCollectionChangedEventArgs e)
        {
            changes++;
            if (messages.Count == 0) empty++;
        }
        void Loading(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty && ThreadLoading.IsVisible) loading++;
        }
        void Inspect(Peer peer, RoomLine[] rows)
        {
            samples++;
            if (active?.Id != peer.Id || !mounted || !Feed.IsEffectivelyVisible || ThreadLoading.IsVisible ||
                !ReferenceEquals(Feed.ItemsSource, messages) || messages.Count != count ||
                !messages.SequenceEqual(rows, ReferenceEqualityComparer.Instance) || !Pictures(rows, false))
                blanks++;
        }
        void Switch(Peer peer, RoomLine[] rows)
        {
            SelectMember(peer.Id);
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Inspect(peer, rows);
            layout();
            Inspect(peer, rows);
        }

        try
        {
            // Test the chat width alone. The optional album uses a separate 150px key.
            showDetails = false;
            FitDetails();
            recent.Clear();
            Scope.SelectedIndex = (int)MessageScope.Member;
            BeginThread();
            layout();
            int reads = Images.TestDiskReads, decodes = Images.TestDecodeCount;
            var a = Open(first, 0);
            var b = Open(other, 1);
            int warmReads = Images.TestDiskReads, warmDecodes = Images.TestDecodeCount;
            check(requests == 2 && a.Length == count && b.Length == count && decoded.Count == 4 &&
                warmReads - reads == 4 && warmDecodes - decodes == 4,
                $"{label} two cold rooms with 50 rows each and four 480px photos, {requests} history pages, " +
                $"{warmReads-reads} local file reads, {warmDecodes-decodes} decodes");

            messages.CollectionChanged += Changed;
            ThreadLoading.PropertyChanged += Loading;
            for (int i = 0; i < rounds; i++)
            {
                Switch(first, a);
                Switch(other, b);
            }
            check(blanks == 0 && loading == 0 && empty == 0 && requests == 2 && changes == 2 * rounds &&
                Images.TestDiskReads == warmReads && Images.TestDecodeCount == warmDecodes,
                $"{label} {rounds} warm round trips reuse all 50 row objects per room, " +
                $"{blanks}/{samples} blank or mismatched views before paint and after layout, {empty} empty lists, " +
                $"{loading} loaders, {changes} list updates, {requests-2} extra pages, " +
                $"{Images.TestDiskReads-warmReads} extra reads, {Images.TestDecodeCount-warmDecodes} extra decodes");

            changes = samples = blanks = loading = empty = 0;
            away();
            layout();
            bool parked = !mounted && messages.SequenceEqual(b, ReferenceEqualityComparer.Instance);
            back();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            Inspect(other, b);
            layout();
            Inspect(other, b);
            check(parked && blanks == 0 && changes == 0 && loading == 0 && requests == 2 &&
                Images.TestDiskReads == warmReads && Images.TestDecodeCount == warmDecodes,
                $"{label} leaving and returning retains 50 rows, {blanks}/{samples} mismatched views, " +
                $"{changes} list updates, {requests-2} extra pages, {Images.TestDiskReads-warmReads} extra reads, " +
                $"{Images.TestDecodeCount-warmDecodes} extra decodes");

            // Production revalidates on return. Drive that same merge explicitly
            // with a delayed, freshly materialized copy of all server records.
            var reply = new TaskCompletionSource<HistoryPage>();
            sampleHistory = (_,_) => { requests++; return reply.Task; };
            var validation = ReadAsync(0, CancellationToken.None, first:true, refresh:true);
            layout();
            bool pending = reading && !validation.IsCompleted;
            Inspect(other, b);
            var duplicate = b.Select(row => row.Message with { }).ToArray();
            reply.SetResult(new HistoryPage(duplicate, duplicate[0].Time, duplicate[0].Time, false));
            layout();
            Inspect(other, b);
            check(pending && validation.IsCompletedSuccessfully && !reading && requests == 3 && blanks == 0 &&
                changes == 0 && loading == 0 && Images.TestDiskReads == warmReads && Images.TestDecodeCount == warmDecodes,
                $"{label} {requests-2} duplicate history validation of 50 fresh records keeps the same rows and photos, " +
                $"{changes} list updates, {loading} loaders, {Images.TestDiskReads-warmReads} extra reads, " +
                $"{Images.TestDecodeCount-warmDecodes} extra decodes");

            var missing = duplicate[^1] with { MissingPhoto = true, Picture = "", Body = Ui.L("[图片不可用]") };
            messages[^1] = Line(missing,duplicate[^2]);
            changes = 0;
            var repaired = missing with { Id = "history-alias", MissingPhoto = false, Body = "",
                Picture = "https://source.48.cn/room/attachment?sig=first" };
            sampleHistory = (_,_) => Task.FromResult(new HistoryPage([repaired],0,repaired.Time,false));
            _ = ReadAsync(0,CancellationToken.None,first:true,refresh:true);
            layout();
            var photo = messages[^1].Message;
            check(photo.Id == missing.Id && photo.IsPhoto && !photo.MissingPhoto && photo.Picture == repaired.Picture &&
                changes == 1 && messages.Count == count && messages[^2] == b[^2],
                $"{label} history repairs the missing photo of a push by server ID without duplicating its row");
            repaired = repaired with { Picture = "https://source.48.cn/room/attachment?sig=new%2B15" };
            _ = ReadAsync(0,CancellationToken.None,first:true,refresh:true);
            _ = ReadAsync(0,CancellationToken.None,first:true,refresh:true);
            layout();
            check(messages[^1].Message.Picture == repaired.Picture && changes == 2 &&
                UpdatedMedia(photo,repaired with { SenderId = "different" }) == null &&
                UpdatedMedia(photo,repaired with { Picture = "https://source.48.cn/different?sig=q" }) == null &&
                UpdatedMedia(duplicate[0],repaired) == null,
                $"{label} a renewed photo signature updates once and cannot replace a different sender, path or text");
        }
        finally
        {
            messages.CollectionChanged -= Changed;
            ThreadLoading.PropertyChanged -= Loading;
            sampleHistory = null;
            if (!mounted) back();
            SelectMember(first.Id);
            Scope.SelectedIndex = previous.SelectedIndex;
            BeginThread();
            recent.Clear();
            recent.AddRange(previous.Recent);
            sampleHistory = previous.sampleHistory;
            showDetails = previous.showDetails;
            FitDetails();
            layout();
            foreach (string file in files) File.Delete(file);
        }
    }
}
