using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Desktop48.Media;

// Win32 NativeControlHost has a holder HWND AND a child HWND. Clipping only the
// child exposes an opaque holder above the Avalonia seek bar. Arrange both at
// the visible height and keep an independent, full-size decoder just inside.
// The OS clips children at their parent's client edge, including VLC and comments.
public sealed class VideoHost : Decorator
{
    private readonly Viewport viewport = new();
    private int inset;
    public VideoHost()
    {
        Child = viewport;
        viewport.SizeChanged += (_, _) => ViewportChanged?.Invoke();
    }
    internal event Action? ViewportChanged;
    internal Task<nint> Ready => viewport.Ready;
    internal bool ReplaceStalledSurface(Task release) => viewport.ReplaceStalledSurface(release);
    internal int InsetPixels
    {
        get => inset;
        set
        {
            if (inset == value) return;
            inset = value;
            InvalidateArrange();
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double visible = Math.Max(1 / scale, finalSize.Height - inset / scale);
        viewport.Arrange(new Rect(0, 0, finalSize.Width, visible));
        viewport.Resize(PixelSize.FromSize(finalSize, scale));
        return finalSize;
    }

    internal static nint CreateSurface(nint holder, int width, int height)
    {
        const uint child = 0x40000000, visible = 0x10000000, clipChildren = 0x02000000, clipSiblings = 0x04000000;
        return VideoLayer.CreateWindowExW(0, "STATIC", "", child | visible | clipChildren | clipSiblings,
            0, 0, width, height, holder, 0, 0, 0);
    }

    private sealed class Viewport : NativeControlHost
    {
        private TaskCompletionSource<nint> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<nint> Ready => ready.Task;
        private PixelSize size = new(2, 2);
        private nint surface, holder, retiring;
        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            var clip = base.CreateNativeControlCore(parent);
            holder = clip.Handle;
            surface = CreateSurface(clip.Handle, size.Width, size.Height);
            if (surface == 0) ready.TrySetException(new Win32Exception());
            else ready.TrySetResult(surface);
            return clip;
        }

        // A blocked HTTP read can hold VLC 3's Stop for many seconds. Never
        // give two decoders the same HWND. Keep at most one retired surface.
        internal bool ReplaceStalledSurface(Task release)
        {
            if (surface == 0 || retiring != 0 || holder == 0) return false;
            var fresh = CreateSurface(holder,size.Width,size.Height);
            if (fresh == 0) return false;
            retiring = surface;
            VideoLayer.ShowWindow(retiring,0);
            surface = fresh;
            ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ready.SetResult(fresh);
            _ = RemoveRetiredAsync(release,retiring);
            return true;
        }

        private async Task RemoveRetiredAsync(Task release, nint previous)
        {
            await release;
            // The parent destroys all its children on close. Don't touch an
            // HWND the OS may have reused since that close.
            if (retiring != previous) return;
            retiring = 0;
            VideoLayer.DestroyWindow(previous);
        }

        internal void Resize(PixelSize target)
        {
            if (target == size || target.Width <= 0 || target.Height <= 0) return;
            if (surface == 0 || VideoLayer.SetWindowPos(surface, 0, 0, 0, target.Width, target.Height,
                    0x0010 | 0x0002 | 0x0004)) size = target;
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            // DestroyWindow on the viewport destroys its children synchronously.
            surface = retiring = holder = 0;
            base.DestroyNativeControlCore(control);
        }
    }
}
