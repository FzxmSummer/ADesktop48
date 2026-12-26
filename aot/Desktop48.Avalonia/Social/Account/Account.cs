using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48.Social;

public static class Account
{
    private sealed record Session
    {
        public string Token { get; init; } = "";
        public string Name { get; init; } = "";
        public string Id { get; init; } = "";
        public string Avatar { get; init; } = "";
    }

    private static string FilePath => Path.Combine(AppState.DataFolder, "pocket48.session");
    private static volatile Session current = Load();
    public static string Token => current.Token;
    public static string Name => current.Name;
    internal static string Avatar => current.Avatar;
    internal static event Action? AvatarChanged;

    internal static string PortraitOf(JsonElement user) =>
        Images.Normalize(user.Str("avatar", "avatarUrl", "userAvatar", "headImg"));

    // An image update must not invalidate room caches or restart account subscriptions.
    internal static void RefreshPortrait(string token, JsonElement user)
    {
        var saved = current;
        if (saved.Token.Length == 0 || saved.Token != token || saved.Id.Length == 0 ||
            user.Str("userId", "id") != saved.Id) return;
        var url = PortraitOf(user);
        if (url.Length == 0 || url == saved.Avatar) return;
        var next = saved with { Avatar = url };
        if (Remembered)
        {
            try { Persist(next); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { }
        }
        current = next;
        AvatarChanged?.Invoke();
    }
    public static string UserId => current.Id;
    internal static bool Remembered { get; private set; }
    public static event Action? Changed;

    private static Session Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            try
            {
                using var document = JsonDocument.Parse(plain);
                var root = document.RootElement;
                var session = new Session { Token = root.Str("Token"), Id = root.Str("Id"), Name = root.Str("Name"), Avatar = Images.Normalize(root.Str("Avatar")) };
                if (string.IsNullOrWhiteSpace(session.Token)) return new();
                Remembered = true;
                return session;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            // Another Windows profile or a damaged file should not prevent launching the app.
            return new();
        }
    }

    internal static void Activate(string token, JsonElement profile, bool remember)
    {
        var user = UserRecord(profile);
        var name = user.Str("nickname", "nickName", "userName");
        var session = new Session
        {
            Token = token,
            Id = user.Str("userId", "id"),
            Avatar = PortraitOf(user),
            Name = string.IsNullOrWhiteSpace(name) ? "口袋48 用户" : name
        };
        if (remember) Persist(session);
        else if (File.Exists(FilePath)) File.Delete(FilePath);
        Remembered = remember;
        current = session;
        Changed?.Invoke();
    }

    private static void Persist(Session session)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("Token", session.Token);
            writer.WriteString("Id", session.Id);
            writer.WriteString("Name", session.Name);
            writer.WriteString("Avatar", session.Avatar);
            writer.WriteEndObject();
        }
        var plain = buffer.ToArray();
        CryptographicOperations.ZeroMemory(buffer.GetBuffer());
        try
        {
            var saved = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(AppState.DataFolder);
            var staging = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(staging, saved);
                File.Move(staging, FilePath, true);
            }
            finally { File.Delete(staging); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static void SignOut() => TrySignOut();

    internal static bool TrySignOut()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        Remembered = false;
        current = new();
        Changed?.Invoke();
        return true;
    }

    internal static JsonElement UserRecord(JsonElement data) =>
        data.At("userInfo").ValueKind == JsonValueKind.Object ? data.At("userInfo") :
        data.At("user").ValueKind == JsonValueKind.Object ? data.At("user") : data;

    internal static Task<JsonElement> ProfileAsync(string token, CancellationToken ct) =>
        Pocket.PostAsync("/user/api/v1/user/info/reload", new JsonObject { ["from"] = "appstart" }, ct, token);

    internal static JsonNode ApiId(string id) =>
        long.TryParse(id, out var n) && n is > 0 and <= 9007199254740991 ? n : id;

    // The existing Pocket48 MOBILE_PWD wire format, used only in transit over HTTPS.
    internal static string PasswordPayload(string password)
    {
        using var aes = Aes.Create();
        aes.Key = "7yy4tjcw12aipo2c"u8.ToArray();
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try { return Convert.ToBase64String(aes.EncryptEcb(bytes, PaddingMode.PKCS7)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
