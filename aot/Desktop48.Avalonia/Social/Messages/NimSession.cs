using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Desktop48.Social;

/// <summary>One Commonlink transport. Login, heartbeats, replies and pushes share the same stream.</summary>
internal sealed class NimSession : IDisposable
{
    internal const string AppKey = "632feff1f4c838541ab75195d1ceb3fa";
    internal const int SdkVersion = 92012;
    internal const string PackageName = "com.pocket.snh48.activity";
    internal const string SdkHuman = "9.20.12";
    internal const string SdkAgent = "Native/9.20.12.13893";
    private readonly TcpClient client = new() { NoDelay = true };
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<(int, int, int), TaskCompletionSource<byte[]>> pending = new();
    private CancellationTokenRegistration registration;
    private NetworkStream outbound = null!;
    private BufferedStream inbound = null!;
    private NimWire.Rc4Stream encoder = null!, decoder = null!;
    private int serial = 1, disposed, started;
    internal event Action<NimPacket>? Received;
    internal Task Completion => ended.Task;

    internal static async Task<(string Account, string Token)> CredentialsAsync(CancellationToken ct)
    {
        var login = Account.Token;
        if (login.Length == 0) throw new InvalidOperationException("请先登录口袋48。");
        var response = await Pocket.PostAsync("/im/api/v1/im/userinfo", new JsonObject(), ct, login).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        string account = response.Str("accid", "accId", "imUserId"), token = response.Str("pwd", "token", "imPwd");
        if (Account.Token != login || string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("未取得当前账号的云信授权。");
        return (account, token);
    }

    internal async Task ConnectAsync(string address, byte loginService, byte loginCommand, byte[] loginBody, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("连接不能重复初始化。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        byte[] key = RandomNumberGenerator.GetBytes(16);
        var login = NimWire.Packet(loginService, loginCommand, 1, loginBody);
        try
        {
            int split = address.LastIndexOf(':');
            if (split <= 0 || !int.TryParse(address[(split + 1)..], out var port) || port is <= 0 or > 65535)
                throw new InvalidDataException("云信接入地址无效。");
            var host = address[..split].Trim('[', ']');
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new InvalidDataException("云信接入主机无效。");
            var resolved = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
            var remote = resolved.Where(IsPublic).ToArray();
            if (remote.Length == 0) throw new InvalidDataException("无可用云信地址。");
            await client.ConnectAsync(remote, port, token).ConfigureAwait(false);
            outbound = client.GetStream();
            inbound = new BufferedStream(outbound, 16384);
            encoder = new(key);
            decoder = new(key);
            await outbound.WriteAsync(NimWire.Handshake(key, login), token).ConfigureAwait(false);
            bool resent = false;
            while (true)
            {
                var packet = await ReceiveAsync(token).ConfigureAwait(false);
                if (packet.Status != 200) throw new NimException(packet.Status);
                if (packet.Service == loginService && packet.Command == loginCommand) break;
                if (!resent && packet.Service == 1 && packet.Command == 1)
                {
                    resent = true;
                    encoder.Transform(login);
                    await outbound.WriteAsync(login, token).ConfigureAwait(false);
                }
            }
            registration = ct.Register(Dispose);
            token.ThrowIfCancellationRequested();
            _ = Task.Run(ReadLoop);
            _ = Task.Run(Heartbeat);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(login);
        }
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return false;
        var b = address.GetAddressBytes();
        if (b.Length == 16) return !address.IsIPv6LinkLocal && !address.IsIPv6Multicast && !address.IsIPv6UniqueLocal;
        return b[0] is not (0 or 10 or 127) && b[0] < 224 && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 172 && b[1] is >= 16 and <= 31) && !(b[0] == 192 && b[1] == 168);
    }

    private async Task<NimPacket> ReceiveAsync(CancellationToken ct)
    {
        var prefix = new byte[5];
        for (var i = 0; i < prefix.Length; i++)
        {
            await inbound.ReadExactlyAsync(prefix.AsMemory(i, 1), ct).ConfigureAwait(false);
            decoder.Transform(prefix.AsSpan(i, 1));
            if (prefix[i] >= 128) continue;
            int start = 0, count = NimWire.ReadVarint(prefix, ref start);
            if (count < 5 || count > NimWire.MaxFrame) break;
            byte[] body = new byte[count];
            await inbound.ReadExactlyAsync(body, ct).ConfigureAwait(false);
            decoder.Transform(body);
            return NimWire.Unpack(body);
        }
        throw new InvalidDataException("云信帧长度越界。");
    }

    private async Task ReadLoop()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                var packet = await ReceiveAsync(idle.Token).ConfigureAwait(false);
                var key = (packet.Service, packet.Command, packet.Serial);
                if (pending.TryRemove(key, out var response))
                {
                    if (packet.Status == 200) response.TrySetResult(packet.Body);
                    else response.TrySetException(new NimException(packet.Status));
                }
                else Received?.Invoke(packet);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* The owner observes Completion and reconnects. */ }
        finally { Dispose(); }
    }

    private async Task Heartbeat()
    {
        try
        {
            using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(15));
            while (await ticker.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
                await SendAsync(1, 2, [], stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Dispose(); }
    }

    private int NextSerial() => (int)((uint)(Interlocked.Increment(ref serial) - 2) % 32766) + 2;

    internal async Task<byte[]> RequestAsync(byte service, byte command, byte[] body, CancellationToken ct, int timeoutMs = 12000)
    {
        var id = NextSerial();
        var key = ((int)service, (int)command, id);
        var response = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(key, response)) throw new InvalidOperationException("云信请求过多。");
        try
        {
            await WriteAsync(NimWire.Packet(service, command, id, body), ct).ConfigureAwait(false);
            return await response.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct).ConfigureAwait(false);
        }
        finally { pending.TryRemove(key, out _); }
    }

    internal Task SendAsync(byte service, byte command, byte[] body, CancellationToken ct) =>
        WriteAsync(NimWire.Packet(service, command, NextSerial(), body), ct);

    private async Task WriteAsync(byte[] packet, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await writes.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            // Serialize both encryption and the write. A partial write invalidates stream state.
            timeout.Token.ThrowIfCancellationRequested();
            encoder.Transform(packet);
            await outbound.WriteAsync(packet, timeout.Token).ConfigureAwait(false);
        }
        catch { Dispose(); throw; }
        finally { writes.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        registration.Unregister();
        stop.Cancel();
        client.Dispose();
        foreach (var entry in pending)
            if (pending.TryRemove(entry.Key, out var completion)) completion.TrySetCanceled();
        ended.TrySetResult();
    }
}
