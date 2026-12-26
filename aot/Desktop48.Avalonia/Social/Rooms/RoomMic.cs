using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48.Social;

// This is a room listener. Never use the viewer's voiceChat permission as an on-air signal.
internal static class RoomMic
{
    internal static async Task<Uri?> QueryAsync(RoomChannel channel,string member,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (StartupProbe.Active || Account.Token.Length==0) return null;
        var response=await Pocket.PostAsync("/im/api/v1/team/voice/operate",Request(channel),ct);
        return Address(response,member);
    }

    // Keep the numeric wire format, including channel IDs beyond JavaScript's safe integer range.
    internal static JsonObject Request(RoomChannel channel) => new()
    {
        ["channelId"]=long.Parse(channel.Id), ["serverId"]=long.Parse(channel.ServerId), ["operateCode"]=2
    };

    internal static Uri? Address(JsonElement data,string member)
    {
        if (member is "" or "0" || !Uri.TryCreate(data.Str("streamUrl"),UriKind.Absolute,out var url)
            || url.Scheme is not ("rtmp" or "rtmps" or "https" or "http")
            || url.Host.Length==0 || url.UserInfo.Length>0 || url.IsLoopback) return null;
        var users=data.At("voiceUserList");
        // Some streams only have a URL. If a roster is supplied, require this host to be active.
        if (users.ValueKind!=JsonValueKind.Undefined && !users.Items().Any(u=>
                u.Str("userId")==member && u.Str("voiceStatus") is "true" or "1")) return null;
        return url;
    }

    internal static bool IsSignal(string raw)
    {
        if (!raw.Contains("TEAM_VOICE",StringComparison.Ordinal) &&
            !raw.Contains("VOICE_OPERATE",StringComparison.Ordinal)) return false;
        try
        {
            var body=JsonElement.Parse(raw);
            return body.Str("messageType","msgType") is "TEAM_VOICE" or "VOICE_OPERATE";
        }
        catch (JsonException) { return false; }
    }
}
