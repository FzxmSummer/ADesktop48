using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Desktop48;

internal static class OrientedBitmap
{
    internal static bool SwapsAxes(SKEncodedOrigin origin) => origin is
        SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    // Apply EXIF exactly once after subsampling. Cached JPEGs contain upright
    // pixels, so a disk hit takes the identity path without an extra surface.
    internal static Bitmap Create(SKBitmap pixels, SKEncodedOrigin origin)
    {
        static Bitmap Copy(SKBitmap source) => new(PixelFormat.Bgra8888, AlphaFormat.Premul, source.GetPixels(),
            new PixelSize(source.Width,source.Height),new Vector(96,96),source.RowBytes);

        int w = pixels.Width, h = pixels.Height;
        if (origin == SKEncodedOrigin.TopLeft) return Copy(pixels);
        SKMatrix matrix = origin switch
        {
            SKEncodedOrigin.TopRight    => new(-1, 0, w,  0, 1, 0, 0,0,1),
            SKEncodedOrigin.BottomRight => new(-1, 0, w,  0,-1, h, 0,0,1),
            SKEncodedOrigin.BottomLeft  => new( 1, 0, 0,  0,-1, h, 0,0,1),
            SKEncodedOrigin.LeftTop     => new( 0, 1, 0,  1, 0, 0, 0,0,1),
            SKEncodedOrigin.RightTop    => new( 0,-1, h,  1, 0, 0, 0,0,1),
            SKEncodedOrigin.RightBottom => new( 0,-1, h, -1, 0, w, 0,0,1),
            SKEncodedOrigin.LeftBottom  => new( 0, 1, 0, -1, 0, w, 0,0,1),
            _ => SKMatrix.Identity
        };
        bool swap = SwapsAxes(origin);
        using var upright = new SKBitmap(swap ? h : w,swap ? w : h,SKColorType.Bgra8888,SKAlphaType.Premul);
        using (var canvas = new SKCanvas(upright))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(pixels,0,0);
        }
        return Copy(upright);
    }
}
