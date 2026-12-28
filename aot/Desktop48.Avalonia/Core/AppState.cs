using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Desktop48;

public sealed class Preferences
{
    public string Device { get; set; } = Guid.NewGuid().ToString("N")[..16];
    public string Downloads { get; set; } = "";
    public List<string> ResourceFolders { get; set; } = [];
    public bool AutoRefresh { get; set; } = true;
    public bool ShowRoomDetails { get; set; } = true;
    public bool FollowAlerts { get; set; }
    public bool AlertVideo { get; set; } = true;
    public bool AlertRadio { get; set; } = true;
    public bool AlertMic { get; set; } = true;
    public bool AlertSound { get; set; }
    public bool PreferBiliStage { get; set; }
    public bool ArchiveComments { get; set; }
    public bool Compact { get; set; }
    public string Home { get; set; } = "Live";
    public double Width { get; set; } = 1312;
    public double Height { get; set; } = 868;
    public bool Maximized { get; set; }
    public bool TrayOnClose { get; set; } = true;
    public List<long> BiliRooms { get; set; } = [];
}

[JsonSerializable(typeof(Preferences))]
internal partial class PreferenceJson : JsonSerializerContext;

public static partial class AppState
{
    public static string DataFolder { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Desktop48.Avalonia");
    internal static void UseTestFolder(string path)
    {
        DataFolder = path;
        Settings = new Preferences();
    }
    private static string SettingsFile => Path.Combine(DataFolder, "settings.json");
    // The diagnostic entry points select their own profile before the first read.
    private static Preferences? settings;
    public static Preferences Settings
    {
        get => LazyInitializer.EnsureInitialized(ref settings, Load);
        private set => settings = value;
    }
    public static string DownloadFolder => string.IsNullOrWhiteSpace(Settings.Downloads)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Desktop48")
        : Settings.Downloads;

    private static Preferences Load()
    {
        try
        {
            if (File.Exists(SettingsFile) && JsonSerializer.Deserialize(File.ReadAllBytes(SettingsFile), PreferenceJson.Default.Preferences) is { } p)
            {
                if (p.Device is not { Length: 16 } || !p.Device.All(Uri.IsHexDigit))
                    p.Device = Guid.NewGuid().ToString("N")[..16];
                p.Home = p.Home switch { "Albums" => "Resources", "Ranks" => "People", _ => p.Home };
                p.BiliRooms ??= [];
                p.ResourceFolders ??= [];
                return p;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new Preferences();
    }

    public static bool Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(Settings, PreferenceJson.Default.Preferences));
            File.Move(tmp, SettingsFile, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = Path.GetFullPath(path), UseShellExecute = true });
        }
        catch (Exception e)
        {
            Notify($"无法打开目录。{e.Message}");
        }
    }
}
