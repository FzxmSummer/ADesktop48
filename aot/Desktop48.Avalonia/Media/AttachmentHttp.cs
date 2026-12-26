using System.Net;
using Desktop48.Social;

namespace Desktop48.Media;

// Keep redirects opt-in for media only. In particular, never forward a
// Pocket API token, cookies or the previous request's headers to a CDN.
internal static class AttachmentHttp
{
    internal static bool Trusted(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme is "http" or "https" && uri.IsDefaultPort &&
        !uri.IsLoopback && uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0 &&
        ChatMessage.MediaUrl(uri.AbsoluteUri,true).Length != 0;

    internal static async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri source,
        CancellationToken token, bool video = false, bool audio = false)
    {
        bool trusted = Trusted(source);
        var address = source;
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,address);
            request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
            request.Headers.TryAddWithoutValidation("Accept",
                audio ? "audio/*,application/octet-stream;q=0.9,*/*;q=0.5" :
                video ? "video/mp4,video/*;q=0.9,*/*;q=0.5" : "image/webp,image/png,image/jpeg,image/*;q=0.9,*/*;q=0.5");
            var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return response;
            using (response)
            {
                if (hop >= 5 || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(address,location,out var next) || next.AbsoluteUri.Length > 8192 ||
                    next.Scheme is not ("http" or "https") || !next.IsDefaultPort ||
                    next.UserInfo.Length != 0 || next.IsLoopback || next.HostNameType != UriHostNameType.Dns ||
                    address.Scheme == "https" && next.Scheme == "http" ||
                    !(trusted ? Trusted(next) : next.IdnHost == source.IdnHost))
                    throw new InvalidDataException("Invalid attachment redirect.");
                address = next;
            }
        }
    }
}
