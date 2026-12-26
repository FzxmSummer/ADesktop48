using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Desktop48.Media;

// The encrypted payload remains compatible with earlier releases. Values are
// deliberately never sent to an image host, streaming CDN or external player.
internal sealed class BiliSession
{
    private static readonly HashSet<string> Permitted =
        ["SESSDATA", "DedeUserID", "DedeUserID__ckMd5", "bili_jct", "buvid3", "buvid4"];
    private readonly string file;
    private bool remember, pendingWrite;
    internal string Header { get; private set; } = "";

    internal BiliSession()
    {
        file = Path.Combine(AppState.DataFolder,"bili.session");
        try
        {
            if (new FileInfo(file) is not { Exists:true, Length:>0 and <=65536 }) return;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            try
            {
                Header = Format(Parse(Encoding.UTF8.GetString(bytes)));
                remember = Header.Length > 0;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { }
    }

    private static bool Valid(string name,string value) => Permitted.Contains(name) && value.Length is > 0 and < 4096 &&
        !value.Any(ch=>ch < '!' || ch > '~' || ch == ';');

    private static Dictionary<string,string> Parse(string text)
    {
        var fields = new Dictionary<string,string>(StringComparer.Ordinal);
        if (text.Length is 0 or >= 16384 || text.Any(char.IsControl)) return fields;
        foreach (var part in text.Split(';',StringSplitOptions.TrimEntries))
        {
            int sep = part.IndexOf('=');
            if (sep > 0 && Valid(part[..sep],part[(sep+1)..])) fields[part[..sep]] = part[(sep+1)..];
        }
        return fields;
    }

    private static string Format(Dictionary<string,string> fields)
    {
        if (!fields.ContainsKey("SESSDATA")) return "";
        string header = string.Join("; ",fields.Select(item=>item.Key+"="+item.Value));
        return header.Length < 16384 ? header : "";
    }

    internal static string Select(IEnumerable<Cookie> cookies,string previous = "")
    {
        var fields = Parse(previous);
        foreach (var cookie in cookies)
        {
            if (cookie.Expired || !Valid(cookie.Name,cookie.Value)) continue;
            if (cookie.Name == "DedeUserID" && fields.TryGetValue(cookie.Name,out var uid) && uid != cookie.Value)
                return previous;
            fields[cookie.Name] = cookie.Value;
        }
        return Format(fields);
    }

    internal static string Received(Uri origin,IEnumerable<string> headers,string previous)
    {
        var jar = new CookieContainer();
        foreach (var header in headers)
        {
            // Optional tracking cookies can use unsupported formats. A single
            // malformed field must not invalidate the rest of a successful scan.
            try { jar.SetCookies(origin,header); }
            catch (CookieException) { }
        }
        // Reuse only root-domain credentials the browser can send to the live
        // API as well as the official login-status endpoint.
        return Select(jar.GetCookies(new Uri("https://api.live.bilibili.com/")).Cast<Cookie>()
            .Where(c=>c.Domain.TrimStart('.').Equals("bilibili.com",StringComparison.OrdinalIgnoreCase)),previous);
    }

    internal void Set(string value,bool persist)
    {
        string next = Format(Parse(value));
        if (next.Length == 0) throw new IOException(Ui.L("未获得 B 站授权，请重新扫码。"));
        if (persist) Save(next);
        else if (File.Exists(file)) File.Delete(file);
        Header = next;
        remember = persist;
        pendingWrite = false;
    }

    internal void Update(string previous,string next)
    {
        if (Header != previous) return;
        if (next.Length > 0 && next != previous)
        {
            Header = next;
            pendingWrite = remember;
        }
        if (!pendingWrite) return;
        // A temporarily unavailable profile must not sign out a working
        // in-memory session or overwrite the last complete protected file.
        // Retry on the next authenticated reply, even without Set-Cookie.
        try { Save(Header); pendingWrite = false; }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { }
    }

    internal void Clear(bool confirmedExpired = false)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception ex) when (confirmedExpired && ex is IOException or UnauthorizedAccessException) { }
        Header = "";
        remember = pendingWrite = false;
    }

    private void Save(string header)
    {
        var bytes = Encoding.UTF8.GetBytes(header);
        try
        {
            var encrypted = ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var staging = file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllBytes(staging,encrypted);
                File.Move(staging,file,true);
            }
            finally { File.Delete(staging); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
