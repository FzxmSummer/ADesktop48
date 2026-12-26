using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;

namespace Desktop48;

internal sealed record AppearancePreferences(bool English, bool Dark, string FontName);

[JsonSerializable(typeof(AppearancePreferences))]
internal partial class AppearanceJson : JsonSerializerContext;

// Language stays fixed for this session. Theme and font changes apply immediately.
internal static class Appearance
{
    internal const string DefaultFont = "Microsoft YaHei UI";
    private static string FilePath => Path.Combine(AppState.DataFolder, "appearance.json");
    private static AppearancePreferences current = Read(FilePath);
    private static FontFamily? font;

    internal static bool English { get; } = current.English;
    internal static bool NextEnglish => current.English;
    internal static bool Dark => current.Dark;
    internal static FontFamily Font => font ??= new FontFamily(
        current.FontName == DefaultFont || FontManager.Current.SystemFonts.TryGetFamilyTypefaces(current.FontName, out _)
            ? current.FontName : DefaultFont);
    internal static event Action? Changed;

    internal static bool SetLanguage(bool english) => Save(current with { English = english });
    internal static bool SetDark(bool dark) => Save(current with { Dark = dark });
    internal static bool SetFont(string name) => ValidFamily(name) &&
        (name == DefaultFont || FontManager.Current.SystemFonts.TryGetFamilyTypefaces(name, out _)) &&
        Save(current with { FontName = name });

    private static string[]? fontNames;
    internal static string[] FontNames()
    {
        if (fontNames != null) return fontNames;
        // Enumerate once when opening Settings, never on the initial launch path.
        string[] preferred = [DefaultFont, "Microsoft YaHei", "DengXian", "SimSun", "Segoe UI", "Arial"];
        var names = FontManager.Current.SystemFonts.Select(f => f.Name)
            .Where(ValidFamily).Append(DefaultFont).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return fontNames = preferred.Where(names.Contains).Concat(names.Except(preferred, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }

    // Only system family names are accepted, not asset or file font sources.
    private static bool ValidFamily(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 160 &&
        name.IndexOfAny([':', '/', '\\', '#', ',', '@']) < 0 && !name.Any(char.IsControl);

    internal static AppearancePreferences Read(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 4096 &&
                JsonSerializer.Deserialize(File.ReadAllBytes(path), AppearanceJson.Default.AppearancePreferences) is { } options)
                return ValidFamily(options.FontName) ? options : options with { FontName = DefaultFont };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(false, false, DefaultFont);
    }

    private static bool Save(AppearancePreferences next)
    {
        if (current == next) return true;
        try
        {
            Directory.CreateDirectory(AppState.DataFolder);
            var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next, AppearanceJson.Default.AppearancePreferences));
                File.Move(temp, FilePath, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        bool immediate = current.Dark != next.Dark || current.FontName != next.FontName;
        if (current.FontName != next.FontName) font = null;
        current = next;
        if (immediate) Changed?.Invoke();
        return true;
    }
}
