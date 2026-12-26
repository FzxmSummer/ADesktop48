using System.Text.Json;
using System.Text.Json.Serialization;

namespace Desktop48.Media;

// Optional constructor defaults also apply to fields absent in older profiles under
// source-generated Native AOT deserialization. Gift effects never grant spending permission.
internal sealed record PlayerPreferences(
    double Volume = 65, int FontSize = 15, int Rows = 3, int OpacityPercent = 100,
    bool Gifts = true, bool AllowGiftSending = false, float ReplayRate = 1,
    bool LiveComments = true, bool ReplayComments = true, bool? AutoRows = null, int MicVolume = 90);

[JsonSerializable(typeof(PlayerPreferences))]
internal partial class PlayerJson : JsonSerializerContext;

// UI thread only. Edit a single shared snapshot so closing a second window can't restore stale values.
// Persist toggles immediately and coalesce slider changes. Window shutdown always flushes.
internal static class PlayerSettings
{
    private static string FilePath => Path.Combine(AppState.DataFolder, "player.json");
    private static PlayerPreferences saved = Read();
    private static PlayerPreferences current = saved;
    internal static event Action? GiftSendingChanged;
    internal static event Action? CommentVisibilityChanged;
    private static Avalonia.Threading.DispatcherTimer? pending;
    internal static int GiftPermissionRevision { get; private set; }
    internal static string GiftSendingLabel => Appearance.English ? "Allow gift sending" : "允许送礼";
    internal static string GiftDisabledMessage => Appearance.English
        ? "Gift sending is off. To send a gift, open Settings and turn on “Allow gift sending”."
        : "送礼功能已关闭。如需送礼，请前往「设置」开启「允许送礼」。";

    internal static PlayerPreferences Current
    {
        get => current;
        set
        {
            bool changed = current.AllowGiftSending != value.AllowGiftSending;
            bool visibility = current.LiveComments != value.LiveComments || current.ReplayComments != value.ReplayComments;
            current = value;
            if (visibility) CommentVisibilityChanged?.Invoke();
            if (!changed) return;
            ++GiftPermissionRevision;
            GiftSendingChanged?.Invoke();
        }
    }

    internal static bool SetGiftSending(bool allow)
    {
        var next = Current with { AllowGiftSending = allow };
        bool persisted = Save(next);
        // Fail closed. An unsuccessful write cannot grant permission, and disabling
        // still takes effect in this process even if the settings folder is read-only.
        if (persisted || !allow) Current = next;
        return persisted;
    }

    internal static PlayerPreferences Read()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length <= 4096 &&
                JsonSerializer.Deserialize(File.ReadAllBytes(FilePath), PlayerJson.Default.PlayerPreferences) is { } p)
            {
                return p with
                {
                    Volume = Math.Clamp(p.Volume, 0, 100),
                    MicVolume = Math.Clamp(p.MicVolume, 0, 100),
                    FontSize = Math.Clamp(p.FontSize, 12, 21),
                    Rows = Math.Clamp(p.Rows, 1, 5),
                    OpacityPercent = Math.Clamp(p.OpacityPercent, 35, 100),
                    ReplayRate = p.ReplayRate is .75f or 1.25f or 1.5f or 2 ? p.ReplayRate : 1
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal static bool SetComments(bool live, bool enabled)
    {
        Current = live ? Current with { LiveComments = enabled } : Current with { ReplayComments = enabled };
        return Save(Current);
    }

    internal static void SaveSoon()
    {
        if (pending == null)
        {
            pending = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            pending.Tick += (_, _) => Flush();
        }
        pending.Stop();
        pending.Start();
    }

    internal static void Flush()
    {
        pending?.Stop();
        Save(Current);
    }

    private static bool Save(PlayerPreferences next)
    {
        if (saved == next) return true;
        try
        {
            Directory.CreateDirectory(AppState.DataFolder);
            var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next, PlayerJson.Default.PlayerPreferences));
                File.Move(temp, FilePath, true);
                saved = next;
                return true;
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
