using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Desktop48;

public static partial class Images
{
    private static void CheckOrientations(Action<bool,string> check)
    {
        // Four distinct corners distinguish mirrored orientations from rotations.
        using var pixels = new SKBitmap(120,80);
        var colors = new[] { SKColors.Red,SKColors.Lime,SKColors.Blue,SKColors.White };
        for (int y=0;y<80;y++)
            for (int x=0;x<120;x++) pixels.SetPixel(x,y,colors[(x>=60?1:0)+(y>=40?2:0)]);
        using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg,95);
        var jpeg = encoded.ToArray();
        string[] order = ["0123","1032","3210","2301","0213","2031","3120","1302"];
        static bool Matches(Bitmap image,PixelSize expected,string layout)
        {
            if (image.PixelSize != expected) return false;
            using var buffer = new MemoryStream();
            image.Save(buffer,PngBitmapEncoderOptions.Default);
            using var decoded = SKBitmap.Decode(buffer.ToArray());
            for (int i=0;i<4;i++)
            {
                var pixel = decoded.GetPixel((i%2*2+1)*expected.Width/4,(i/2*2+1)*expected.Height/4);
                int index = pixel.Red>180 ? pixel.Green>180 ? 3 : 0 : pixel.Green>180 ? 1 : 2;
                if (index != layout[i]-'0') return false;
            }
            return true;
        }
        string local = Path.Combine(AppState.DataFolder,"orientation.jpg");
        var key = new Key("https://example.invalid/orientation.jpg",480);
        var cached = Path.Combine(Folder,DiskName(key));
        for (int i=1;i<=8;i++)
        {
            byte[] sample = [255,216,255,225,0,34,69,120,105,102,0,0,73,73,42,0,8,0,0,0,
                1,0,18,1,3,0,1,0,0,0,(byte)i,0,0,0,0,0,0,0,..jpeg.AsSpan(2)];
            var size = i<=4 ? new PixelSize(120,80) : new PixelSize(80,120);
            using var result = Decode(new MemoryStream(sample),480,default);
            Save(result,cached,CacheGeneration,default);
            using var again = Decode(File.OpenRead(cached),480,default);
            File.WriteAllBytes(local,sample);
            using var resource = LocalPhotos.ReadAsync(local,2560,default).GetAwaiter().GetResult();
            using var small = Decode(new MemoryStream(sample),60,default);
            check(Matches(result,size,order[i-1]) && Matches(again,size,order[i-1]) &&
                resource != null && Matches(resource,size,order[i-1]) &&
                Matches(small,new PixelSize(60,i<=4?40:90),order[i-1]),
                $"EXIF {i} keeps four corners and dimensions in chat, scaled preview, disk hit and local resources");
        }
        File.Delete(local);
        File.Delete(cached);
    }
}
