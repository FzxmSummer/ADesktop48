using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desktop48.Social;

internal class RoomPhoto : Image
{
    protected override Type StyleKeyOverride => typeof(Image);
    public static readonly StyledProperty<string?> FailureProperty =
        AvaloniaProperty.Register<RoomPhoto,string?>(nameof(Failure));
    public string? Failure
    {
        get => GetValue(FailureProperty);
        internal set => SetValue(FailureProperty,value);
    }
    public string RetryLabel => Appearance.English ? "Retry" : "点击重试";
}

// Rotate only the drawing. The message slot and virtualized list extent stay fixed.
internal class PhotoTile : RoomPhoto
{
    private int turns;
    public PhotoTile()
    {
        RenderTransformOrigin = RelativePoint.Center;
        SizeChanged += (_,_) => { if (turns != 0) ApplyDirection(); };
        PropertyChanged += (_,change) =>
        {
            if (change.Property == SourceProperty && turns != 0) ApplyDirection();
        };
        AttachedToVisualTree += (_,_) => RefreshDirection();
        DataContextChanged += (_,_) => RefreshDirection();
    }

    internal void RefreshDirection()
    {
        int value = DataContext is RoomLine { Message: { IsPhoto:true } row } ? PhotoDirections.Get(row) : 0;
        if (value == turns) return;
        turns = value;
        ApplyDirection();
    }

    private void ApplyDirection()
    {
        if (turns == 0 || Source is not { } source) { RenderTransform = null; return; }
        double scale = 1;
        if (turns % 2 != 0 && Stretch == Stretch.Uniform && Bounds.Width > 0 && Bounds.Height > 0 &&
            source.Size.Width > 0 && source.Size.Height > 0)
        {
            double upright = Math.Min(Bounds.Height/source.Size.Width,Bounds.Width/source.Size.Height);
            double original = Math.Min(Bounds.Width/source.Size.Width,Bounds.Height/source.Size.Height);
            scale = upright/original;
        }
        RenderTransform = new MatrixTransform(Matrix.CreateRotation(turns*Math.PI/2)*Matrix.CreateScale(scale,scale));
    }
}

// Measuring from Source makes recycled rows alternate between placeholder and
// decoded heights. A different extent can cause the virtualizer to recycle the
// same row again. Reserve the slot for the message, even on a cache miss.
internal sealed class RoomThumbnail : PhotoTile
{
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        Slot((DataContext as RoomLine)?.Message, availableSize);

    // Image.ArrangeOverride normally shrinks the control to its source. Let
    // Stretch.Uniform letterbox inside the same clickable region instead.
    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    internal static Size Slot(ChatMessage? message, Size available)
    {
        if (message is not { HasAttachment: true }) return default;
        var width = Math.Min(available.Width, 298);
        var height = Math.Min(available.Height, 260);
        if (message.ImageWidth < 1 || message.ImageHeight < 1)
            return new Size(Math.Min(width, 212), Math.Min(height, message.HasPlayableCover ? 120 : 162));
        double scale = Math.Min(1, Math.Min(width / message.ImageWidth, height / message.ImageHeight));
        return new Size(Math.Round(message.ImageWidth * scale, MidpointRounding.AwayFromZero),
            Math.Round(message.ImageHeight * scale, MidpointRounding.AwayFromZero));
    }
}
