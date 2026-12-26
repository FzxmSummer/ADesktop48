using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.Embedding;
using Avalonia.Threading;

namespace Desktop48;

internal sealed partial class FeedView
{
    // Explicit --check-shows only. Real public metadata, no cookies, posters, account or streams.
    // Load subsequent pages exclusively through ScrollViewer, without calling LoadNext directly.
    internal static int CheckPublicShows()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Desktop48-shows-{Environment.ProcessId}"));
        StartupProbe.Testing(dir.FullName);
        using var log = new StreamWriter(Path.Combine(dir.FullName,"shows.txt")) { AutoFlush = true };
        try
        {
            Program.Configure().SetupWithoutStarting();
            int page = 0, archivePages = 0;
            StartupProbe.ShowPages = async (query, cursor, ct) =>
            {
                if (++page > 12) throw new InvalidOperationException("Page limit exceeded");
                var data = await query.ReadAsync(cursor, ct);
                if (query.Replay && data.Items.Count > 0) archivePages++;
                if (!query.Replay)
                    log.WriteLine($"Public schedule: {data.Items.Count(s=>s.IsLive)} live, {data.Items.Count(s=>s.ShowGroup>0)} with group ID");
                log.WriteLine($"Request {page}: {(query.Replay ? "archive" : "schedule")}, items={data.Items.Count}, more={data.Next != "0"}");
                return data;
            };
            var view = new FeedView(true) { Width = 1120, Height = 570 };
            using var host = new EmbeddableControlRoot { Width = view.Width, Height = view.Height, Content = view };
            host.Prepare();
            void Settle(Func<bool> ready)
            {
                var clock = Stopwatch.StartNew();
                do
                {
                    view.Measure(new Size(view.Width, view.Height));
                    view.Arrange(new Rect(0, 0, view.Width, view.Height));
                    for (int j = 0; j < 3; ++j) { view.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
                    if (view.session.Error.Length > 0) throw new IOException(view.session.Error);
                    if (!view.session.Busy && ready()) return;
                    Thread.Sleep(10);
                } while (clock.Elapsed.TotalSeconds < 24);
                throw new TimeoutException("No complete page after scrolling");
            }
            for (int tab = 0; tab < 2; tab++)
            {
                if (tab == 1) { archivePages = 0; view.Mode(true, false); }
                Settle(() => view.session.Entries.Count > 0);
                var entries = view.session.Entries;
                var scroll = view.Scroller ?? throw new InvalidOperationException("Scroll viewer missing");
                var initial = entries.Count;
                while (archivePages < 3)
                {
                    int requested = page;
                    scroll.ScrollToEnd();
                    Settle(() => page > requested);
                    log.WriteLine($"After scroll: {entries.Count} cards, offset={scroll.Offset.Y:0}");
                    if (!view.session.CanAppend && archivePages < 3) throw new InvalidDataException("Archive ended early");
                }
                if (entries.Count <= initial || entries.DistinctBy(item => item.Id).Count() != entries.Count ||
                    view.pageAction.IsVisible || scroll.Offset.Y <= 0) throw new InvalidDataException("Invalid page or scroll state");
                log.WriteLine($"PASS {(tab == 0 ? "Schedule to history" : "Standalone replay")} reached {archivePages} archive pages, {entries.Count} unique cards, nonzero offset and no load button");
            }
            return 0;
        }
        catch (Exception ex) { log.WriteLine("FAIL " + ex.Message); return 1; }
        finally { StartupProbe.ShowPages = null; }
    }
}
