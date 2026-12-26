using System.Security.Cryptography;
using System.Text;

namespace Desktop48.Social;

// This is an optional display override relative to the EXIF-corrected bitmap.
// No chat text, addresses, signatures, IDs or image data are written here.
internal static class PhotoDirections
{
    private const int Limit = 1024;
    private static readonly string FileName = Path.Combine(AppState.DataFolder,"photo-directions.txt");
    private static Dictionary<string,int> saved = Read();

    private static string Key(ChatMessage row) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(FormattableString.Invariant($"{row.SenderId}|{row.Time}|{row.Id}"))));

    private static Dictionary<string,int> Read()
    {
        var result = new Dictionary<string,int>();
        try
        {
            if (new FileInfo(FileName) is { Exists:true, Length: <= 70000 })
                foreach (var line in File.ReadLines(FileName).Take(Limit))
                    if (line.Length == 65 && line[64] is >= '1' and <= '3')
                        result[line[..64]] = line[64]-'0';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }

    internal static int Get(ChatMessage row) => saved.Count == 0 ? 0 : saved.GetValueOrDefault(Key(row));

    internal static async Task<bool> Set(ChatMessage row,int turns)
    {
        var key = Key(row);
        var next = saved.Where(p => p.Key != key).TakeLast(turns == 0 ? Limit : Limit-1).ToDictionary();
        if (turns != 0) next.Add(key,turns);
        var temp = FileName + "." + Path.GetRandomFileName();
        try
        {
            await File.WriteAllLinesAsync(temp,next.Select(p => p.Key+(char)('0'+p.Value)));
            File.Move(temp,FileName,true);
            saved = next;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception err) when (err is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    internal static void ReloadForCheck()
    {
        if (StartupProbe.Active) saved = Read();
    }
}
