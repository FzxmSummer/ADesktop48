using System.Security.Cryptography;

namespace Desktop48.Media;

// The installer owns these files. Neither discovery nor conversion needs the
// network, the working directory, PATH, or any credentials from the account.
internal static partial class FfmpegTools
{
    internal static readonly string Folder = Path.Combine(AppContext.BaseDirectory,"ffmpeg","9.1");
    private static readonly (string Name,long Bytes,string Sha256)[] Payload =
    [
        ("ffmpeg.exe",110590976,"ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07"),
        ("ffprobe.exe",110374912,"DF0199F606FAA88E9AD192732A7C3987ACFB647663534C297772E17730611A08"),
        ("LICENSE.txt",35147,"8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903"),
        ("README.txt",43002,"693A04EB542211FCEB84169B073578311C0FED751D716FF90806E0818C71E780")
    ];

    internal static bool Installed => Payload.All(item =>
    {
        var file = new FileInfo(Path.Combine(Folder,item.Name));
        return file.Exists && file.Length == item.Bytes && (file.Attributes & FileAttributes.ReparsePoint) == 0;
    });

    internal static Task<FileStream> OpenConverterAsync(CancellationToken ct) => OpenVerifiedAsync(Payload[0],ct);

    internal static Task<FileStream> OpenProbeAsync(CancellationToken ct) => OpenVerifiedAsync(Payload[1],ct);

    // Hash only when a tool is requested, off the UI thread. Retain the
    // read handle through process launch so the file cannot be swapped out.
    private static async Task<FileStream> OpenVerifiedAsync((string Name,long Bytes,string Sha256) item,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(Folder,item.Name);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
        var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (file.Length != item.Bytes || Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false)) != item.Sha256)
                throw new InvalidDataException("Invalid bundled FFmpeg file.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
