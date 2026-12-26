using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;


namespace Desktop48;

/// <summary>Explicit opt-in, no visible top-level windows. The benchmark is always offline.</summary>
internal static class StartupProbe
{
    internal static bool Active { get; private set; }
    private static PageResult? online;
    private static bool previewMembers;
    internal static void EnablePublicPortraits() => previewMembers=true;
    internal static bool Preview => online != null || previewMembers;

    internal static Func<FeedQuery,string,CancellationToken,Task<PageResult>>? ShowPages { get; set; }
    internal static Func<FeedQuery,string,CancellationToken,Task<PageResult>>? MemberPages { get; set; }

    internal static async Task<PageResult> SamplePage(FeedQuery query, string cursor, CancellationToken token)
    {
        if (query.Shows && ShowPages is { } read) return await read(query, cursor, token);
        if (!query.Shows && MemberPages is { } readMember) return query.WithinDay(await readMember(query, cursor, token));
        // A network preview captures just one read. Never repeat its first page
        // or fetch extra metadata during an offline rendering measurement.
        return cursor == "0" ? online is { } page ? page with { Next = "0" } :
            query.WithinDay(Sample(query.Shows, query.Replay)) : new PageResult([], "0");
    }

    private static PageResult Sample(bool show, bool replay)
    {
        if (show)
        {
            string[] groups = ["SNH48 Team SII", "BEJ48 Team B", "GNZ48 Team G", "CKG48 Team K"];
            string[] titles = ["《星光派对》剧场公演", "《晚风》特别场", "《沿海公路》周末联合公演", "《花与海》剧场公演"];
            var samples = Enumerable.Range(0,40).Select(i => new Broadcast($"show-{i}",
                titles[i%4], groups[i%4] + $"  ·  第 {i+1} 场", "", "", "", replay ? "回放" : "未开始",
                replay ? "02:15:30" : "", 1778013480000L + 43200000L * i, true, false, !replay, false, groups[i%4]));
            return new(samples.ToArray(),"0");
        }
        var rows = Enumerable.Range(1, 40).Select(i => new Broadcast($"{i}", $"测试场次 {i}", $"SNH48-成员{i}",
            i.ToString(), "", "", replay ? "回放" : "直播中", replay ? "00:42:16" : "260 人气",
            1778013480000, show, !replay, false, false, "SNH48"));
        return new(rows.ToArray(), "0");
    }

    internal static void Testing(string path) { Active = true; AppState.UseTestFolder(path); }

    internal static int Run(bool preview = false, bool shows = false, bool replay = false, bool profile = false, bool members = false)
    {
        Active = true;
        using var process = Process.GetCurrentProcess();
        var path = Path.Combine(Path.GetTempPath(), "Desktop48-probe-" + process.Id);
        Directory.CreateDirectory(path);
        try
        {
            var folder = profile || members ? Directory.CreateDirectory(Path.Combine(path, Guid.NewGuid().ToString("N"))).FullName : path;
            AppState.UseTestFolder(folder);
            if (members)
            {
                previewMembers = true;
                AppState.Settings.Home = "People";
                Members.MemberDirectory.GetAsync().GetAwaiter().GetResult();
            }
            else if (preview)
            {
                if (shows) AppState.Settings.Home = "Shows";
                online = new FeedQuery(shows, replay).ReadAsync("0", default).GetAwaiter().GetResult();
                if (online.Items.Count == 0) throw new InvalidOperationException("当前无直播可预览。");
            }
            int w = shows ? 1920 : 1220, h = shows ? 1080 : 760;

            Program.Configure().SetupWithoutStarting();
            var window = new MainWindow();
            var root = (Control)window.Content!;
            window.Content = null;
            using var surface = new Avalonia.Controls.Embedding.EmbeddableControlRoot { Content = root, Width = w, Height = h };
            surface.Prepare();
            if (shows)
            {
                if (replay) ((FeedView)window.ActivePage!).Mode(true,false);
                root.Width = 1070;
                root.Height = 650;
                root.Measure(new Size(1070,650));
                root.Arrange(new Rect(0,0,1070,650));
                Dispatcher.UIThread.RunJobs();
                root.UpdateLayout();
            }
            root.Width = w;
            root.Height = h;
            root.Measure(new Size(w,h));
            root.Arrange(new Rect(0,0,w,h));
            Dispatcher.UIThread.RunJobs();
            root.UpdateLayout();
            if (members)
                ((Members.MembersView)window.ActivePage!).PreviewProfiles(root,path);
            else if (preview)
            {
                var elapsed = Stopwatch.StartNew();
                while (elapsed.ElapsedMilliseconds < 8000)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(25);
                }
                root.UpdateLayout();
            }
            using var bitmap = new RenderTargetBitmap(new PixelSize(w,h));
            bitmap.Render(root);

            var ms = (DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds;
            process.Refresh();
            var stats = FormattableString.Invariant($"{ms:F1},{process.WorkingSet64/1048576.0:F1},{process.PrivateMemorySize64/1048576.0:F1}");
            if (profile)
            {
                ExerciseThumbnailCache(surface);
                process.Refresh();
                stats += FormattableString.Invariant($",{Images.CachedBytes/1048576d:F2},{process.WorkingSet64/1048576.0:F1},{process.PrivateMemorySize64/1048576.0:F1}");
            }
            if (profile)
            {
                Images.SetBackground(true);
                long idle = Images.CachedBytes;
                if (idle > Images.MemoryBudget) throw new InvalidOperationException("Background cache exceeds budget.");
                File.WriteAllText(Path.Combine(path, "background.csv"), FormattableString.Invariant($"{idle/1048576d:F2}"));
                Images.SetBackground(false);
            }
            File.WriteAllText(Path.Combine(path, "stats.csv"), stats);
            var imagePath = Path.Combine(path, "render.png");

            bitmap.Save(imagePath, PngBitmapEncoderOptions.Default);

            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(path, "error.txt"), ex.ToString());
            return 1;
        }
    }

    // Use 80 local covers. Unmount each group before the next,
    // exercising the real decoder, shared LRU, pin/release and eviction paths.
    private static void ExerciseThumbnailCache(Avalonia.Controls.Embedding.EmbeddableControlRoot surface)
    {
        const int width = 288, count = 80;
        var folder = Directory.CreateDirectory(Path.Combine(AppState.DataFolder, "thumbs")).FullName;
        using var payload = new MemoryStream();
        using (var cover = new RenderTargetBitmap(new PixelSize(width, width)))
        {
            using (var context = cover.CreateDrawingContext())
                context.FillRectangle(Skin.Accent, new Rect(0,0,width,width));
            cover.Save(payload, PngBitmapEncoderOptions.Default);
        }
        var bytes = payload.ToArray();
        var panel = new Canvas();
        surface.Content = panel;
        for (int index = 0; index < count; ++index)
        {
            var url = $"https://example.invalid/{index}.png";
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(width + "|" + url))) + ".thumb";
            File.WriteAllBytes(Path.Combine(folder, name), bytes);
            panel.Children.Add(Images.Create(url, width));
            if ((index + 1) % 10 != 0) continue;
            var clock = Stopwatch.StartNew();
            while (panel.Children.Cast<Image>().Any(i => i.Source is null))
            {
                if (clock.Elapsed.TotalSeconds > 5) throw new TimeoutException("Offline cover decode");
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }
            panel.Children.Clear();
            Dispatcher.UIThread.RunJobs();
        }
        long size = 4L * width * width;
        if (Images.CachedBytes != Math.Min(count, Images.MemoryBudget / size) * size)
            throw new InvalidOperationException($"Unexpected decoded cache usage {Images.CachedBytes}");
        surface.Content = null;
    }

    internal static int CheckApi()
    {
        // No local session, playback or media request. Check read-only JSON endpoints only.
        var file = Path.Combine(Path.GetTempPath(), $"Desktop48-api-{Environment.ProcessId}.txt");
        try
        {
            AppState.UseTestFolder(Path.Combine(Path.GetTempPath(), $"Desktop48-api-{Environment.ProcessId}"));
            foreach (var query in new FeedQuery[] { new(false, false), new(false, true), new(true, false), new(true, true) })
            {
                var page = query.ReadAsync("0", default).GetAwaiter().GetResult();
                File.AppendAllText(file, $"{query.Shows},{query.Replay},{page.Items.Count},{page.Next != "0"}\n");
            }
            return 0;
        }
        catch (Exception ex)
        {
            File.AppendAllText(file, ex.Message);
            return 1;
        }
    }
}
