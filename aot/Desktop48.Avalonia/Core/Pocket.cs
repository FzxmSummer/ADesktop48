using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desktop48.Social;

namespace Desktop48;

public static class JsonFields
{
    public static JsonElement At(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    public static string Str(this JsonElement value, params string[] keys)
    {
        if (keys.Length == 0) return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(), // Keep 64-bit live IDs exact.
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        };
        foreach (var key in keys)
            if (value.At(key).Str() is { Length: > 0 } s) return s;
        return "";
    }

    public static long Num(this JsonElement value, string key) => long.TryParse(value.At(key).Str(), out var n) ? n : 0;
    public static IEnumerable<JsonElement> Items(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}

public sealed class PocketException(string message, long status) : Exception(message)
{
    public long Status { get; } = status;
    // Set only before dispatch or for a definitive rejection in a validated API envelope.
    internal bool NotProcessed { get; init; }
}

public static class Pocket
{
    private static readonly Uri Origin = new("https://pocketapi.48.cn/");
    private static readonly HttpClient Client = NewClient(16, 16);
    private static long _retryAfter;

    // Each request captures the session before dispatch. A response arriving after sign-out
    // can only update the discarded session, even if the same account signs in again.
    internal sealed class ImSession(string token)
    {
        private volatile string _key = "";
        internal string Read(string requestToken) => token == requestToken ? _key : "";

        internal void Update(string requestToken, string? header)
        {
            if (token.Length > 0 && token == requestToken && header?.Split('|') is { Length: >= 2 } parts &&
                !string.IsNullOrWhiteSpace(parts[^2])) _key = parts[^2];
        }
    }

    private static class ActiveIm
    {
        internal static volatile ImSession Current;
        static ActiveIm()
        {
            Account.Changed += () => Current = new(Account.Token);
            Current = new(Account.Token);
        }
    }

    internal static string ImKeyFor(string token) => ActiveIm.Current.Read(token);

    internal static HttpClient NewClient(int seconds, int maxMB) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(6), MaxConnectionsPerServer = 6,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(seconds), MaxResponseContentBufferSize = maxMB * 1024 * 1024 };

    private sealed record ProfileKey(string Key, string Version);
    private static volatile ProfileKey _profile = new("ejrw9u345h32u@#&%^#G", "2021060901");

    // Wire format shared with src/main/pocket48/{client-profile,pa-sign}.ts.
    private static void AddClientHeaders(HttpRequestMessage request, string token)
    {
        var seine = request.RequestUri!.AbsolutePath.StartsWith("/im/api/seine/", StringComparison.Ordinal);
        var device = AppState.Settings.Device;
        var appVersion = seine ? "1.3.4" : "7.1.44";
        const string model = "23013RK75C";
        var info = new JsonObject
        {
            ["IMEI"] = device, ["appBuild"] = seine ? JsonValue.Create(26092001) : JsonValue.Create("26092001"),
            ["appName"] = seine ? "seine48" : "pocket48", ["appVersion"] = appVersion, ["deviceId"] = device,
            ["deviceName"] = model, ["osType"] = "android", ["osVersion"] = "14", ["phoneName"] = model,
            ["phoneSystemVersion"] = "14", ["vendor"] = "Xiaomi"
        };
        var key = _profile;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var uuid = Guid.NewGuid().ToString("N");
        var hash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes($"{ts}{uuid}{key.Key}")));
        request.Headers.Add("pa", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ts},{uuid},{hash},{key.Version}")));
        request.Headers.Add("appInfo", info.ToJsonString());
        request.Headers.TryAddWithoutValidation("User-Agent", $"PocketFans201807/{appVersion}_26092001 ({model}:Android 14;Xiaomi UKQ1.231003.002 release-keys)");
        if (seine) request.Headers.Add("X-Custom-Device-Type", "ANDROID");
        else request.Headers.Add("source_from", "pocket");
        if (!string.IsNullOrEmpty(token)) request.Headers.Add("token", token);
    }

    public static Task<JsonElement> PostAsync(string url, JsonObject body, CancellationToken ct = default, string? token = null) =>
        SendAsync(url, body, ct, token ?? Account.Token, strict: false);

    internal static Task<JsonElement> PostVerifiedAsync(string url, JsonObject body, CancellationToken ct, string token) =>
        SendAsync(url, body, ct, token, strict: true);

    private static bool Confirmed(JsonElement root) =>
        root.At("status") is { ValueKind: JsonValueKind.Number } code && code.TryGetInt32(out var status) && status == 200 &&
        root.At("success").ValueKind is JsonValueKind.Undefined or JsonValueKind.True;

    internal static JsonElement ReadEnvelope(JsonElement root, bool strict)
    {
        var content = root.At("content");
        var success = root.At("success").ValueKind;
        var status = root.Num("status");
        if (strict ? !Confirmed(root) : success == JsonValueKind.False || status is not (0 or 200))
        {
            bool rejected = strict && root.At("status").ValueKind == JsonValueKind.Number &&
                content.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && (status switch
                {
                    400 or 403 or 404 or 422 => success == JsonValueKind.False,
                    401003 or 401004 or 401005 => success is JsonValueKind.False or JsonValueKind.Undefined,
                    _ => false
                });
            throw new PocketException(root.Str("message", "msg") is { Length: > 0 } m ? m : $"请求失败（{status}）", status)
                { NotProcessed = rejected };
        }
        if (content.ValueKind == JsonValueKind.Undefined && success != JsonValueKind.True && status != 200)
            throw new InvalidDataException("接口返回的数据不完整。");
        return content;
    }

    internal static void CheckRateLimit(long delay)
    {
        if (delay > 0) throw new PocketException($"请求频繁，请在 {(delay + 999) / 1000} 秒后重试。", 429)
            { NotProcessed = true };
    }

    private static async Task<JsonElement> SendAsync(string url, JsonObject body, CancellationToken ct, string token, bool strict)
    {
        var uri = new Uri(Origin, url);
        if (uri.Scheme != Origin.Scheme || uri.Host != Origin.Host || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
            throw new ArgumentException("口袋48 接口地址无效。", nameof(url));
        CheckRateLimit(Interlocked.Read(ref _retryAfter) - Environment.TickCount64);
        var session = token.Length == 0 ? null : ActiveIm.Current;
        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        request.Content.Headers.ContentType!.CharSet = "UTF-8";
        AddClientHeaders(request, token);
        try
        {
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var duration = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(60);
                Interlocked.Exchange(ref _retryAfter, Environment.TickCount64 + (long)Math.Max(1000, duration.TotalMilliseconds));
                throw new PocketException("请求过于频繁，请稍后重试。", 429);
            }
            if (!response.IsSuccessStatusCode || strict && response.StatusCode != HttpStatusCode.OK)
                throw new PocketException($"口袋48 服务返回 HTTP {(int)response.StatusCode}，请稍后重试。", (int)response.StatusCode);
            if (response.Headers.TryGetValues("klbrsk", out var values) && values.FirstOrDefault()?.Split('|') is { Length: >= 2 } parts &&
                parts[^2].Trim() is { Length: > 0 } k && parts[^1].Trim() is { Length: > 0 } v) _profile = new(k, v);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = !strict }, ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var content = ReadEnvelope(root, strict);
            if (session != null && response.Headers.TryGetValues("klbrmk", out var imValues) && Confirmed(root))
                session.Update(token, imValues.FirstOrDefault());
            return content.ValueKind == JsonValueKind.Undefined ? default : content.Clone();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("连接口袋48 超时，请稍后重试。"); }
        catch (HttpRequestException ex) { throw new IOException("无法连接口袋48，请检查网络连接。", ex); }
        catch (JsonException ex) { throw new InvalidDataException("口袋48 暂时未返回有效数据。", ex); }
    }
}
