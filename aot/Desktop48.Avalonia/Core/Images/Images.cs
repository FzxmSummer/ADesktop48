using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Desktop48.Media;
using Desktop48.Social;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace Desktop48;

/// <summary>Bindings, subscriber lists and decoded thumbnails belong to the UI thread.
/// HTTP, file access, decoding and JPEG encoding run on workers.</summary>
public static partial class Images
{
    private const int MaxDownload = 12 * 1024 * 1024;
    private const int MaxRoomPhoto = 40 * 1024 * 1024;
    // Keep live readers pinned. Only idle bitmaps are trimmed in the background.
    private static bool _background;
    internal static long MemoryBudget => (_background ? 2L : 12L) * 1024 * 1024;
    private static int EntryLimit => _background ? 64 : 384;

    internal static void SetBackground(bool hidden)
    {
        if (_background == hidden) return;
        _background = hidden;
        if (hidden) Evict(); // Never drop a bitmap still in use by a window.
    }
    internal static long CachedBytes => _bytes;
    private static readonly string Folder = Path.Combine(AppState.DataFolder, "thumbs");
    private static readonly HttpClient Client = Pocket.NewClient(18, 12);
    private static readonly SemaphoreSlim DiskReads = new(2, 2);
    private static readonly SemaphoreSlim Network = new(4, 4);
    private static readonly SemaphoreSlim Decoders = new(2, 2);
    private static readonly ConditionalWeakTable<Control, Binding> Sources = new();
    private static readonly Dictionary<Key, Request> Pending = new();
    private static readonly Dictionary<Key, Entry> Cache = new();
    private static readonly LinkedList<Entry> Idle = new();
    private static long _bytes;
    private static int _generation;
    internal static int CacheGeneration => Volatile.Read(ref _generation);
    private static readonly object DiskCommit = new();
    private static volatile Task _clearing = Task.CompletedTask;
    internal static Task PendingClear => _clearing;

    private readonly record struct Key(string Url, int Width, string? RoomOwner = null)
    {
        // A smaller control may borrow a nearby larger bitmap. Never pin a full
        // photo in the gallery or upscale a thumbnail for a larger display.
        public bool Covers(Key target) => Width >= target.Width && Width * 2 <= target.Width * 3 &&
            RoomOwner == target.RoomOwner && Url == target.Url;

        // Single additional disk candidate on an exact miss. Map the list/player,
        // grid and gallery sizes actually used by the app. The account prefix
        // stays part of every lookup, and the disk format remains compatible.
        public int DiskAlternative => RoomOwner != null ? 0 : Width switch
        {
            70 or 76 => 188, 72 => 148, 90 => 108, 108 => 212,
            116 => 132, 132 => 148, 148 => 188, 188 => 208, 208 => 248,
            150 => 480, 480 => 1440,
            288 or 300 or 360 => 400, 400 => 544, 544 => 720,
            _ => 0
        };
    }

    // Bounded dictionary probes instead of walking the LRU on every scroll.
    private static ReadOnlySpan<int> SharedWidths =>
        [70, 72, 76, 84, 90, 96, 104, 108, 116, 128, 132, 148, 150, 160, 188, 208, 212, 248, 288, 300, 340, 360, 400, 480, 544, 720];

    private static T? Find<T>(Dictionary<Key,T> table, Key target, bool largerOnly = false) where T : class
    {
        if (!largerOnly && table.TryGetValue(target, out var exact)) return exact;
        if (target.RoomOwner != null) return null;
        foreach (int width in SharedWidths)
        {
            if (width <= target.Width) continue;
            if (width * 2 > target.Width * 3) break;
            if (table.TryGetValue(target with { Width = width }, out var larger)) return larger;
        }
        return null;
    }

    // Only unreferenced entries can be evicted. Clearing the cache never disposes an image on screen.
    private sealed class Entry(Key key, Bitmap bitmap)
    {
        public readonly Key Key = key;
        public readonly Bitmap Bitmap = bitmap;
        public readonly long Bytes = 4L * bitmap.PixelSize.Width * bitmap.PixelSize.Height;
        public int Pins;
        public bool Removed;
        public LinkedListNode<Entry>? Node;
    }

    private sealed class Request(Key key)
    {
        public readonly Key Key = key;
        public string? Failure;
        public readonly HashSet<Binding> Readers = [];
        public readonly CancellationTokenSource Cancel = new();
        public readonly int Generation = _generation;
    }

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8192) return "";
        string path = raw.Trim();
        if (path.StartsWith("//", StringComparison.Ordinal)) path = "https:" + path;
        else if (!path.Contains("://")) path = "https://source.48.cn/" + path.TrimStart('/');
        if (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !uri.IsDefaultPort || uri.IsLoopback || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns) return "";
        return uri.AbsoluteUri;
    }

    public static Image Create(string? url, int width = 300)
    {
        var image = new Image();
        SetUrl(image, url, width);
        return image;
    }

    public static void SetUrl(Image image, string? url, int width = 300) =>
        Sources.GetValue(image, static target => new Binding(target)).Reset(url, width, null);

    internal static void PreviewPhoto(Image image,string url,int width)
    {
        // Pin the visible message thumbnail until a higher-resolution decode
        // arrives. An expired original must not erase the photo we already have.
        var key = new Key(Normalize(url),width);
        if (Find(Cache,key) == null)
        {
            if (Find(Cache,key with { Width = 480 }) != null) SetUrl(image,url,480);
            else if (Find(Cache,key with { Width = 150 }) != null) SetUrl(image,url,150);
        }
        SetUrl(image,url,width);
    }

    // Room server icons are private to one account. The sidebar and header share
    // the same 96px bitmap, including after an application restart.
    internal static void SetRoomIcon(Image image, string? url, string? owner) =>
        Sources.GetValue(image, static target => new Binding(target))
            .Reset(string.IsNullOrEmpty(owner) ? null : url, 96, null, owner);

    /// <summary>Borrow a bitmap for a custom-drawn control. Drop the reference on null. Do not dispose it.</summary>
    public static void Bind(Control owner, string? url, int width, Action<Bitmap?> update) =>
        Sources.GetValue(owner, static target => new Binding(target)).Reset(url, width, update);

    internal static void BindPhoto(Image owner,string url,int width,Action<Bitmap?> update,Action failed)
    {
        var binding=Sources.GetValue(owner,static target=>new Binding(target));
        binding.Failed=failed;
        binding.Reset(url,width,update);
    }

    private sealed class Binding
    {
        internal Action? Failed;
        private readonly Control _owner;
        private Action<Bitmap?>? _update;
        private Key _key = new("", 0);
        private Entry? _current;
        private Request? _request;

        public Binding(Control owner)
        {
            _owner = owner;
            owner.AttachedToVisualTree += (_, _) => Start();
            owner.DetachedFromVisualTree += (_, _) => Stop();
        }

        public void Reset(string? url, int width, Action<Bitmap?>? update, string? roomOwner = null)
        {
            var key = new Key(Normalize(url), Math.Clamp(width, 32, 1440), roomOwner);
            bool same = _key == key;
            if (!same || !Equals(_update, update))
            {
                if (_owner is RoomPhoto { Failure: not null } photo) photo.Failure = null;
                // Rebinding a recycled image to another warm URL should be
                // one Source change, without a transient placeholder. Pin the
                // new entry before releasing the old one under memory pressure.
                if (update == null && _update == null && key.Url.Length > 0 &&
                    _owner.IsAttachedToVisualTree() && Find(Cache, key) is { } hit)
                {
                    Stop(keepImage:true);
                    _key = key;
                    Accept(hit);
                    return;
                }
                // A DPI or grid-column change may request another size of the same cover.
                // Keep displaying the first one until the replacement is actually available.
                Stop(keepImage: _key.Url == key.Url && _key.RoomOwner == key.RoomOwner && Equals(_update, update));
                _update = update;
                _key = key;
            }
            if (_owner.IsAttachedToVisualTree()) Start();
        }

        private void Display(Bitmap? bitmap)
        {
            if (_update != null) _update(bitmap);
            else if (_owner is Image image) image.Source = bitmap;
        }

        private void Stop(bool keepImage = false)
        {
            if (_request is { } request)
            {
                _request = null;
                request.Readers.Remove(this);
                // Rebuilding a virtualized row can detach and reattach the same URL in one turn.
                if (request.Readers.Count == 0)
                    Dispatcher.UIThread.Post(() => CancelIfUnused(request), DispatcherPriority.Background);
            }
            if (keepImage || _current is not { } entry) return;
            _current = null;
            Display(null);
            Release(entry);
        }

        private void Start(bool exactRequest = false)
        {
            if (_key.Url.Length == 0 || _current?.Key.Covers(_key) == true || _request != null) return;
            if (_owner is RoomPhoto { Failure: not null } photo) photo.Failure = null;
            if (Find(Cache, _key) is { } hit)
            {
                Accept(hit);
                return;
            }

            var pending = exactRequest ? Pending.GetValueOrDefault(_key) : Find(Pending, _key);
            bool start = pending == null;
            var request = pending ?? (Pending[_key] = new Request(_key));
            _request = request;
            request.Readers.Add(this);
            if (start) _ = FetchAsync(request);
        }

        public void Complete(Request request, Entry? result)
        {
            if (_request != request) return;
            _request = null;
            if (result != null) Accept(result);
            // A larger request can fail offline while the exact file still exists.
            else if (request.Key != _key && request.Generation == _generation)
                Start(exactRequest: true);
            else if (request.Generation == _generation && _owner is RoomPhoto { Source: null } photo)
                photo.Failure = request.Failure;
            else if (request.Generation == _generation) Failed?.Invoke();
        }

        private void Accept(Entry entry)
        {
            if (entry.Node != null)
            {
                Idle.Remove(entry.Node);
                entry.Node = null;
            }
            entry.Pins++;
            var previous = _current;
            _current = entry;
            Display(entry.Bitmap);
            if (previous != null) Release(previous);
        }
    }

    private static void CancelIfUnused(Request request)
    {
        if (request.Readers.Count != 0 || !Pending.TryGetValue(request.Key, out var current) || current != request) return;
        Pending.Remove(request.Key);
        request.Cancel.Cancel();
    }

    private static void Release(Entry entry)
    {
        if (--entry.Pins != 0) return;
        if (entry.Removed) entry.Bitmap.Dispose();
        else if (Find(Cache, entry.Key, largerOnly: true) != null) Drop(entry);
        else
        {
            entry.Node = Idle.AddFirst(entry);
            Evict();
        }
    }

    private static void Drop(Entry entry)
    {
        if (entry.Node != null) Idle.Remove(entry.Node);
        Cache.Remove(entry.Key);
        _bytes -= entry.Bytes;
        entry.Bitmap.Dispose();
    }

    private static void Evict()
    {
        while ((_bytes > MemoryBudget || Cache.Count > EntryLimit) && Idle.Last is { } node)
            Drop(node.Value);
    }
}
