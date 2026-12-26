using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48.Media;

// Read-only guest session based on Desktop48.app's bilibili/danmaku-session.ts,
// wbi.ts and danmaku-protocol.ts (MIT, Copyright (c) 2026 Zack).
internal static class BiliDanmaku
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseCookies=false, AllowAutoRedirect=false, ConnectTimeout=TimeSpan.FromSeconds(8),
        AutomaticDecompression=System.Net.DecompressionMethods.All
    }) { Timeout=TimeSpan.FromSeconds(12), MaxResponseContentBufferSize=512*1024 };
    private const int MaxFrame=1024*1024;
    private static readonly int[] Order=[46,47,18,2,53,8,23,32,15,50,10,31,58,3,45,35,27,43,5,49,33,9,42,19,29,28,14,39,12,38,41,13];
    internal sealed class Unavailable(string message):IOException(message);

    private static async Task<JsonElement> Read(string url,long id,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Referrer=new Uri($"https://live.bilibili.com/{id}");
        request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
        using var response=await Client.SendAsync(request,ct).ConfigureAwait(false);
        if((int)response.StatusCode is 412 or 429 or 403) throw new Unavailable("HTTP "+(int)response.StatusCode);
        response.EnsureSuccessStatusCode();
        return JsonElement.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
    }

    private static async Task<JsonElement> Ticket(long id,CancellationToken ct)
    {
        var nav=await Read("https://api.bilibili.com/x/web-interface/nav",id,ct);
        var images=nav.At("data").At("wbi_img");
        string names=Path.GetFileNameWithoutExtension(images.Str("img_url"))+
            Path.GetFileNameWithoutExtension(images.Str("sub_url"));
        if(names.Length<64) throw new Unavailable("No WBI metadata");
        string query=FormattableString.Invariant($"id={id}&type=0&wts={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
        var key=new string(Order.Select(index=>names[index]).ToArray());
        string rid=Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(query+key)));
        var info=await Read("https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?"+query+"&w_rid="+rid,id,ct);
        if(info.Str("code")!="0" || info.At("data").Str("token").Length==0)
            throw new Unavailable("Bilibili status "+info.Num("code"));
        return info.At("data");
    }

    private static byte[] Packet(int op,string body)
    {
        var buffer=new byte[16+Encoding.UTF8.GetByteCount(body)];
        BinaryPrimitives.WriteInt32BigEndian(buffer,buffer.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4),16);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(6),1);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(8),op);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(12),1);
        Encoding.UTF8.GetBytes(body,buffer.AsSpan(16));
        return buffer;
    }

    internal static async Task Listen(long room,Action ready,Action<string,string> line,CancellationToken ct,int attempt=0)
    {
        if(room<=0) throw new ArgumentOutOfRangeException(nameof(room));
        using var life=CancellationTokenSource.CreateLinkedTokenSource(ct);
        life.CancelAfter(TimeSpan.FromSeconds(35));
        var token=life.Token;
        var ticket=await Ticket(room,token);
        var hosts=ticket.At("host_list").Items().Select(x=>x.Str("host"))
            .Where(h=>h.EndsWith(".bilibili.com",StringComparison.OrdinalIgnoreCase) &&
                Uri.CheckHostName(h)==UriHostNameType.Dns).ToArray();
        if(hosts.Length==0) throw new Unavailable("No chat server");
        var device=await Read("https://api.bilibili.com/x/frontend/finger/spi",room,token);
        var body=new JsonObject { ["uid"]=0,["roomid"]=room,["protover"]=3,["platform"]="web",["type"]=2,
            ["buvid"]=device.At("data").Str("b_3"),["key"]=ticket.Str("token") };
        using var ws=new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin","https://live.bilibili.com");
        ws.Options.SetRequestHeader("User-Agent",StreamSource.Agent);
        await ws.ConnectAsync(new Uri($"wss://{hosts[attempt%hosts.Length]}/sub"),token);
        await ws.SendAsync(Packet(7,body.ToJsonString()).AsMemory(),WebSocketMessageType.Binary,true,token);
        Task? heartbeat=null;
        async Task Heartbeat()
        {
            var ping=Packet(2,"[object Object]");
            try
            {
                while(true)
                {
                    await ws.SendAsync(ping.AsMemory(),WebSocketMessageType.Binary,true,token);
                    await Task.Delay(24000,token);
                }
            }
            finally { life.Cancel(); }
        }
        bool accepted=false;
        void Accepted()
        {
            if(accepted) return;
            accepted=true;
            heartbeat=Heartbeat();
            ready();
        }
        var chunk=new byte[16384];
        using var frame=new MemoryStream();
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                frame.SetLength(0);
                ValueWebSocketReceiveResult part;
                do
                {
                    part=await ws.ReceiveAsync(chunk.AsMemory(),token);
                    if(part.MessageType!=WebSocketMessageType.Binary || frame.Length+part.Count>MaxFrame)
                        throw new InvalidDataException("Invalid chat frame");
                    frame.Write(chunk,0,part.Count);
                } while(!part.EndOfMessage);
                int budget=4*MaxFrame;
                Parse(frame.GetBuffer(),(int)frame.Length,Accepted,line,ref budget);
                if(accepted) life.CancelAfter(TimeSpan.FromSeconds(65));
            }
        }
        finally
        {
            life.Cancel();
            ws.Abort();
            if(heartbeat!=null)
            {
                try { await heartbeat; }
                catch(OperationCanceledException) when(token.IsCancellationRequested) { }
                catch(WebSocketException) when(ct.IsCancellationRequested) { }
            }
        }
    }

    private static void Parse(byte[] bytes,int length,Action ready,Action<string,string> line,ref int budget,int level=0)
    {
        for(int start=0;start+16<=length;)
        {
            var data=bytes.AsSpan(start,length-start);
            int size=BinaryPrimitives.ReadInt32BigEndian(data);
            int header=BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
            int version=BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
            int op=BinaryPrimitives.ReadInt32BigEndian(data[8..]);
            if(header<16 || size<header || size>data.Length) throw new InvalidDataException("Bad packet length");
            int offset=start+header, count=size-header;
            start+=size;
            if(version is 2 or 3)
            {
                if(level>=1) throw new InvalidDataException("Nested compressed chat");
                using var input=new MemoryStream(bytes,offset,count);
                using Stream decoder=version==3 ? new BrotliStream(input,CompressionMode.Decompress) : new ZLibStream(input,CompressionMode.Decompress);
                using var plain=new MemoryStream();
                var block=new byte[8192];
                int n;
                while((n=decoder.Read(block))>0)
                {
                    if((budget-=n)<0) throw new InvalidDataException("Chat payload too large");
                    plain.Write(block,0,n);
                }
                Parse(plain.GetBuffer(),(int)plain.Length,ready,line,ref budget,level+1);
            }
            else if(op is 5 or 8 && count is >0 and <131072)
            {
                using var doc=JsonDocument.Parse(bytes.AsMemory(offset,count));
                var value=doc.RootElement;
                if(op==8)
                {
                    if(value.Str("code")!="0") throw new Unavailable("Subscription denied");
                    ready();
                }
                else if(value.ValueKind==JsonValueKind.Array)
                    foreach(var item in value.EnumerateArray()) Comment(item,line);
                else Comment(value,line);
            }
        }
    }

    // Explicit test against a public room. Never persist message bodies or credentials.
    internal static async Task<int> Probe(long id)
    {
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),$"Desktop48-chat-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(dir);
        using var output=new StreamWriter(Path.Combine(dir,"chat.txt")) { AutoFlush=true };
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(43));
        int count=0;
        bool joined=false;
        try
        {
            var room=await BiliLiveApi.RoomAsync(id,null,stop.Token);
            output.WriteLine($"room={room.Id} live={room.Live}");
            if(!room.Live) return 3;
            await Listen(room.Id,()=> { joined=true; output.WriteLine("PASS Chat subscription"); stop.CancelAfter(16000); },
                (_,_)=> { if(++count>=8) stop.Cancel(); },stop.Token);
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested && joined) { }
        catch(Exception ex)
        {
            output.WriteLine("FAIL "+ex.GetType().Name+" "+(ex is Unavailable ? ex.Message : ex.InnerException?.GetType().Name));
            return 2;
        }
        output.WriteLine($"PASS Received {count} public comments, closed connection");
        return joined ? 0 : 1;
    }

    private static void Comment(JsonElement item,Action<string,string> line)
    {
        var cmd=item.Str("cmd");
        if(cmd!="DANMU_MSG" && !cmd.StartsWith("DANMU_MSG:",StringComparison.Ordinal)) return;
        var info=item.At("info");
        if(info.ValueKind!=JsonValueKind.Array || info.GetArrayLength()<3 ||
            info[2].ValueKind!=JsonValueKind.Array || info[2].GetArrayLength()<2) return;
        string text=info[1].Str(), name=info[2][1].Str();
        if(text.Length is >0 and <=512 && name.Length<=128) line(name,text);
    }
}
