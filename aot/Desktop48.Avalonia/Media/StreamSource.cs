using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Media;

internal sealed record StreamSource(string Title, Uri Address, bool Live, Uri? Referer = null, string? Cover = null,
    Uri? Comments = null, bool PreferHighQuality = false)
{
    internal const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/132.0.0.0 Safari/537.36";
    internal Func<CancellationToken,Task<Uri?>>? RenewAddress { get; init; }
    internal Func<bool>? CanReopen { get; init; }
    internal string? PhotoMember { get; init; }
    internal string? BroadcastKey { get; init; }
    internal long BiliRoom { get; init; }
    internal Broadcast? MemberLive { get; init; }
    internal Broadcast? Show { get; init; }
    internal bool HasBiliComments => Live && (BiliRoom>0 || Show is { IsShow:true, IsLive:true });
    internal bool RoomVideo { get; init; }

    internal bool HasQualityModes => PreferHighQuality && Address.Scheme is ("http" or "https") &&
        (Address.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
         Address.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase));

    public VlcMedia Open(LibVLC engine, bool adaptive = false)
    {
        var media = new VlcMedia(engine, Address);
        try
        {
            if (Referer != null)
                media.AddOption($":http-referrer={Referer.AbsoluteUri}");
            media.AddOption(Live ? ":network-caching=1200" : ":network-caching=1000");
            // This setting affects adaptive manifests only. A single-rendition playlist
            // retains its original resolution. Never force the setting on other players.
            if (HasQualityModes && !adaptive) media.AddOption(":adaptive-logic=highest");
            media.AddOption(":no-input-slave");
            return media;
        }
        catch { media.Dispose(); throw; }
    }

    public static StreamSource? FromNetwork(string title, string url, string? referer, bool live, string? cover = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "rtmp" or "rtmps") || string.IsNullOrEmpty(uri.Host))
        {
            MediaHub.Notify("没有可用的媒体地址，请刷新列表后重试。");
            return null;
        }
        Uri.TryCreate(referer, UriKind.Absolute, out var origin);
        if (origin?.Scheme is not ("http" or "https")) origin = null;
        return new StreamSource(string.IsNullOrWhiteSpace(title) ? "口袋48" : title, uri,
            live || uri.Scheme is "rtmp" or "rtmps", origin, cover);
    }
}
