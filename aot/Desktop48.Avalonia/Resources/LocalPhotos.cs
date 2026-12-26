using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal static class LocalPhotos
{
    // Local files never enter the URL normalizer or the network thumbnail cache.
    private static readonly SemaphoreSlim Decoders = new(2, 2);

    private static Bitmap? Decode(string path, int edge, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!DownloadIndex.Local(path) || DownloadIndex.Classify(path) != FileKind.Photo) return null;
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0) return null;
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 32768, FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > 67_108_864) return null;
        using var codec = SKCodec.Create(stream);
        if (codec == null) return null;
        var origin = codec.EncodedOrigin;
        var original = codec.Info;
        if (original.Width is < 1 or > 32768 || original.Height is < 1 or > 32768 ||
            (long)original.Width * original.Height > 160_000_000) return null;
        double scale = Math.Min(1d, edge / (double)Math.Max(original.Width, original.Height));
        var size = codec.GetScaledDimensions((float)scale);
        // PNG and GIF decoders may require a full-size buffer even for a small preview.
        if (size.Width < 1 || size.Height < 1 || (long)size.Width * size.Height > 12_582_912) return null;
        ct.ThrowIfCancellationRequested();
        using var decoded = SKBitmap.Decode(codec,
            new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (decoded == null) return null;
        ct.ThrowIfCancellationRequested();
        int w = Math.Max(1, (int)Math.Round(original.Width * scale));
        int h = Math.Max(1, (int)Math.Round(original.Height * scale));
        using var resized = size.Width == w && size.Height == h ? null :
            decoded.Resize(new SKSizeI(w,h), new SKSamplingOptions(SKFilterMode.Linear));
        if (resized == null && (size.Width != w || size.Height != h)) return null;
        ct.ThrowIfCancellationRequested();
        return OrientedBitmap.Create(resized ?? decoded,origin);
    }

    internal static async Task<Bitmap?> ReadAsync(string path, int edge, CancellationToken ct)
    {
        try
        {
            // Release the slot on the worker even while the UI thread is busy
            // laying out a newly opened folder or a rapidly scrolling grid.
            await Decoders.WaitAsync(ct).ConfigureAwait(false);
            try { return await Task.Run(() => Decode(path, edge, ct), ct).ConfigureAwait(false); }
            finally { Decoders.Release(); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    internal static Control Thumbnail(string path,SavedMedia? video=null)
    {
        var image = new Image { Stretch=Stretch.UniformToFill,Name=video==null ? "LocalThumbnail" : "VideoCover" };
        var fallback = Symbol(video==null ? Glyph.ImageStack : Glyph.VideoClip,video==null ? 30 : 22,video==null ? Muted : Accent);
        var tile = new Grid { ClipToBounds = true, Background = Skin.Soft, Children = { fallback, image } };
        Rect? viewport = null;
        CancellationTokenSource? current = null;
        bool attempted = false;
        void Release()
        {
            current?.Cancel();
            current = null;
            attempted = false;
            if (image.Source is Bitmap bitmap) { image.Source = null; bitmap.Dispose(); }
            fallback.IsVisible = true;
        }
        async void Check()
        {
            if (!tile.IsAttachedToVisualTree() || tile.Bounds.Width <= 0 || tile.Bounds.Height <= 0 ||
                viewport is not { } rect ||
                !rect.Intersects(new Rect(tile.Bounds.Size)))
            {
                if (attempted) Release();
                return;
            }
            if (attempted) return;
            attempted = true;
            using var own = current = new CancellationTokenSource();
            int edge = (int)Math.Clamp(tile.Bounds.Width * (TopLevel.GetTopLevel(tile)?.RenderScaling ?? 1), 256, 512);
            var result = video==null ? await ReadAsync(path,edge,own.Token)
                : await Task.Run(()=>VideoCovers.ReadAsync(video,own.Token));
            if (current != own || own.IsCancellationRequested) { result?.Dispose(); return; }
            current = null;
            image.Source = result;
            fallback.IsVisible = result == null;
            if(video!=null && result!=null && !StartupProbe.Active && MainWindow.MotionAllowed())
                Entrance.Animate(image,0,3,0,175,.18f);
        }
        tile.EffectiveViewportChanged += (_, e) => { viewport = e.EffectiveViewport; Check(); };
        // A preview may cover the entire list without scrolling it. Keep the
        // same visible cells alive and re-evaluate after a virtualized reattach.
        tile.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!tile.IsAttachedToVisualTree() || viewport != null) return;
            Control? clip = tile.FindAncestorOfType<ScrollViewer>() ?? (Control?)TopLevel.GetTopLevel(tile);
            if (clip?.TranslatePoint(default, tile) is not { } origin) return;
            viewport = new Rect(origin, clip.Bounds.Size);
            Check();
        }, DispatcherPriority.Loaded);
        tile.SizeChanged += (_, _) => Check();
        tile.DetachedFromVisualTree += (_, _) => { viewport = null; Release(); };
        return tile;
    }
}

internal sealed class LocalPhotoPreview : Border
{
    private static readonly Cursor DragCursor = new(StandardCursorType.SizeAll);
    private readonly string[] paths;
    private readonly Image picture = new() { Name = "LocalPicture", Stretch = Stretch.Uniform };
    private readonly Canvas viewport = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly MatrixTransform transform = new();
    private readonly TextBlock title = Label("", 15, Ink, true), count = Label("", 13, Muted),
        status = Label("", 14, Muted), percent = Label("100%", 13, Ink, true);
    private readonly Button previous, next, less, more, fit;
    private int index;
    private double scale = 1;
    private Vector pan, limits;
    private Point last;
    private IPointer? pointer;
    private CancellationTokenSource? loading;

    internal LocalPhotoPreview(string[] paths, int startIndex, Action close)
    {
        this.paths = paths;
        index = Math.Clamp(startIndex, 0, Math.Max(0, paths.Length - 1));
        bool en = Appearance.English;
        Background = Skin.Canvas;
        Padding = new Thickness(12,8);
        Focusable = true;
        ClipToBounds = true;
        picture.RenderTransform = transform;
        picture.RenderTransformOrigin = RelativePoint.Center;
        RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.HighQuality);
        viewport.Children.Add(picture);
        Button Command(string name, Glyph glyph, string tip, Action execute)
        {
            var button = Tool(glyph, tip, execute);
            button.Name = name;
            button.Width = button.Height = 38;
            button.CornerRadius = new CornerRadius(19);
            button.VerticalAlignment = VerticalAlignment.Center;
            return button;
        }
        previous = Command("LocalPrevious", Glyph.ChevronLeft, en ? "Previous   ←" : "上一张   ←", () => Move(-1));
        next = Command("LocalNext", Glyph.ChevronRight, en ? "Next   →" : "下一张   →", () => Move(1));
        less = Command("LocalZoomOut", Glyph.ZoomOut, en ? "Zoom out   −" : "缩小   −", () => Zoom(scale / 1.25));
        more = Command("LocalZoomIn", Glyph.ZoomIn, en ? "Zoom in   +" : "放大   +", () => Zoom(scale * 1.25));
        fit = Command("LocalFit", Glyph.ZoomFit, en ? "Fit to window   0" : "适应窗口   0", Reset);
        var dismiss = Command("LocalClose", Glyph.Dismiss, en ? "Close   Esc" : "关闭   Esc", close);
        percent.Width = 54;
        percent.TextAlignment = TextAlignment.Center;
        status.HorizontalAlignment = HorizontalAlignment.Center;
        var bar = Row("Auto,Auto,Auto,Auto", less, percent, more, fit);
        bar.ColumnSpacing = 2;
        var tools = new Border
        {
            Background = Skin.Surface, BorderBrush = Skin.Line, BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(23),
            Padding = new Thickness(6,2), Child = bar
        };
        var stage = new Grid { ClipToBounds = true, Children = { viewport,status } };
        var body = Rows("Auto,*,Auto", Row("*,Auto,Auto",title,count,dismiss), Row("Auto,*,Auto",previous,stage,next), tools);
        body.RowSpacing = 8;
        Child = body;
        viewport.SizeChanged += (_, _) => ArrangePicture();
        viewport.PointerWheelChanged += (_, e) =>
        {
            Zoom(scale * Math.Pow(1.2, Math.Clamp(e.Delta.Y,-6,6)), e.GetPosition(viewport));
            e.Handled = true;
        };
        viewport.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(viewport).Properties.IsLeftButtonPressed || picture.Source == null) return;
            last = e.GetPosition(viewport);
            if (e.ClickCount == 2) { if (scale == 1) Zoom(2, last); else Reset(); }
            else if (limits.X > 0 || limits.Y > 0) { pointer = e.Pointer; pointer.Capture(viewport); }
            e.Handled = true;
        };
        viewport.PointerMoved += (_, e) =>
        {
            if (pointer != e.Pointer) return;
            var at = e.GetPosition(viewport);
            pan += new Vector(at.X - last.X, at.Y - last.Y);
            last = at;
            Apply();
            e.Handled = true;
        };
        viewport.PointerReleased += (_, e) => { if (e.Pointer == pointer) ReleasePointer(); };
        viewport.PointerCaptureLost += (_, _) => pointer = null;
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
            switch (e.Key)
            {
                case Key.Left: Move(-1); break;
                case Key.Right: Move(1); break;
                case Key.Add or Key.OemPlus: Zoom(scale * 1.25); break;
                case Key.Subtract or Key.OemMinus: Zoom(scale / 1.25); break;
                case Key.NumPad0 or Key.D0: Reset(); break;
                case Key.Escape: close(); break;
                default: return;
            }
            e.Handled = true;
        };
        AttachedToVisualTree += (_, _) =>
        {
            Load();
            Dispatcher.UIThread.Post(() => { if (this.IsAttachedToVisualTree()) Focus(); }, DispatcherPriority.Loaded);
        };
        DetachedFromVisualTree += (_, _) => Clear();
    }

    private void Move(int delta)
    {
        if (index + delta < 0 || index + delta >= paths.Length) return;
        index += delta;
        Load();
    }

    private void Clear()
    {
        loading?.Cancel();
        loading = null;
        ReleasePointer();
        if (picture.Source is Bitmap bitmap) { picture.Source = null; bitmap.Dispose(); }
    }

    private async void Load()
    {
        Clear();
        previous.IsEnabled = index > 0;
        next.IsEnabled = index + 1 < paths.Length;
        less.IsEnabled = more.IsEnabled = fit.IsEnabled = false;
        percent.Text = "100%";
        count.Text = $"{(paths.Length == 0 ? 0 : index+1)} / {paths.Length}";
        string path = paths.Length == 0 ? "" : paths[index];
        title.Text = Path.GetFileName(path);
        ToolTip.SetTip(title,title.Text);
        status.IsVisible = true;
        status.Text = Appearance.English ? "Loading photo…" : "正在加载图片…";
        using var own = loading = new CancellationTokenSource();
        var result = await LocalPhotos.ReadAsync(path, 2560, own.Token);
        if (loading != own || own.IsCancellationRequested) { result?.Dispose(); return; }
        loading = null;
        if (result == null)
        {
            status.Text = Appearance.English ? "The file is unavailable, unsupported or too large." : "图片无法读取、格式不支持或尺寸过大";
            return;
        }
        picture.Source = result;
        status.IsVisible = false;
        fit.IsEnabled = true;
        Reset();
    }

    private void ReleasePointer()
    {
        if (pointer?.Captured == viewport) pointer.Capture(null);
        pointer = null;
    }

    private void Reset()
    {
        ReleasePointer();
        scale = 1;
        pan = default;
        ArrangePicture();
    }

    private void Zoom(double value, Point? at = null)
    {
        if (picture.Source == null || !double.IsFinite(value)) return;
        double target = Math.Clamp(value, .25, 8);
        double x = at?.X - viewport.Bounds.Width / 2 ?? 0;
        double y = at?.Y - viewport.Bounds.Height / 2 ?? 0;
        pan = new Vector(x - (x-pan.X)*target/scale, y - (y-pan.Y)*target/scale);
        scale = target;
        ArrangePicture();
    }

    private void ArrangePicture()
    {
        var size = viewport.Bounds.Size;
        if (picture.Source is not { } image || size.Width <= 0 || size.Height <= 0) return;
        double factor = Math.Min(size.Width / image.Size.Width, size.Height / image.Size.Height);
        picture.Width = image.Size.Width * factor;
        picture.Height = image.Size.Height * factor;
        Canvas.SetLeft(picture, (size.Width - picture.Width) / 2);
        Canvas.SetTop(picture, (size.Height - picture.Height) / 2);
        limits = new Vector(Math.Max(0, (picture.Width * scale - size.Width) / 2),
            Math.Max(0, (picture.Height * scale - size.Height) / 2));
        percent.Text = $"{Math.Round(scale * 100)}%";
        less.IsEnabled = scale > .25;
        more.IsEnabled = scale < 8;
        viewport.Cursor = limits.X > 0 || limits.Y > 0 ? DragCursor : null;
        Apply();
    }

    private void Apply()
    {
        pan = new Vector(Math.Clamp(pan.X, -limits.X, limits.X), Math.Clamp(pan.Y, -limits.Y, limits.Y));
        transform.Matrix = Matrix.CreateScale(scale,scale) * Matrix.CreateTranslation(pan);
    }
}
