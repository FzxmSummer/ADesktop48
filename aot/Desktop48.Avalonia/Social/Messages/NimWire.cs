using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Desktop48.Social;

internal sealed record NimPacket(int Service, int Command, int Serial, int Status, byte[] Body);
internal sealed class NimException(int status) : IOException($"云信请求未通过（{status}）")
{
    internal int Status { get; } = status;
}

/// <summary>Commonlink codec shared by live chat (13) and QChat (24/25). See nim-common.ts.</summary>
internal static class NimWire
{
    internal const int MaxFrame = 4 * 1024 * 1024;
    private const string PublicKey =
        "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQCBxLuL8+xpQSddSnSvPkvNOHdcr5Euqw+kkOSzO/buDMheCfFILRC/v5+nv8BsL7/YZWVpDA8sIBTxfNRqSCu0uLjlbJqT/sMnPT1xxdQrkb1HSnuSyTbZbqaInQ13tBE2SfcAhsQZJJ1hKQSE2QyKOMxQPhP583qcsIhDbdExvwIDAQAB";

    internal static byte[] Varint(int n)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        Span<byte> buf = stackalloc byte[5];
        int len = 0;
        while (n >= 128)
        {
            buf[len++] = (byte)((n & 127) | 128);
            n >>= 7;
        }
        buf[len++] = (byte)n;
        return buf[..len].ToArray();
    }

    internal static int ReadVarint(byte[] bytes, ref int offset)
    {
        int value = 0;
        for (int shift = 0; shift < 32 && (uint)offset < bytes.Length; shift += 7)
        {
            var b = bytes[offset++];
            if (shift == 28 && b > 7) break;
            value |= (b & 127) << shift;
            if (b < 128) return value;
        }
        throw new InvalidDataException("云信数据长度无效。");
    }

    internal static byte[] Encode(params (int Key, object Value)[] items)
    {
        var fields = items.Where(x => x.Value is not (null or "")).OrderBy(x => x.Key).ToArray();
        using var stream = new MemoryStream();
        stream.Write(Varint(fields.Length));
        foreach (var (key, value) in fields)
        {
            byte[] data = value as byte[] ?? Encoding.UTF8.GetBytes(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
            stream.Write(Varint(key));
            stream.Write(Varint(data.Length));
            stream.Write(data);
        }
        return stream.ToArray();
    }

    internal static Dictionary<int, byte[]> Decode(byte[] bytes)
    {
        int offset = 0;
        return Decode(bytes, ref offset);
    }

    internal static Dictionary<int, byte[]> Decode(byte[] bytes, ref int offset)
    {
        int count = ReadVarint(bytes, ref offset);
        if (count > 4096) throw new InvalidDataException("云信属性数量超限。");
        var result = new Dictionary<int, byte[]>(count);
        for (var i = 0; i < count; i++)
        {
            int key = ReadVarint(bytes, ref offset);
            int length = ReadVarint(bytes, ref offset);
            if (length > bytes.Length - offset) throw new InvalidDataException("云信属性长度无效。");
            result[key] = bytes.AsSpan(offset, length).ToArray();
            offset += length;
        }
        return result;
    }

    internal static string Text(this Dictionary<int, byte[]> props, int key) =>
        props.TryGetValue(key, out var value) ? Encoding.UTF8.GetString(value).Trim() : "";

    internal static byte[] Packet(byte service, byte command, int serial, byte[] body)
    {
        byte[] size = Varint(body.Length + 5);
        byte[] result = new byte[size.Length + 5 + body.Length];
        size.CopyTo(result, 0);
        result[size.Length] = service;
        result[size.Length + 1] = command;
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(size.Length + 2), checked((short)serial));
        body.CopyTo(result, size.Length + 5);
        return result;
    }

    // The outer length has already been removed by the streaming reader.
    internal static NimPacket Unpack(byte[] payload, int offset = 0, bool embedded = false)
    {
        if (payload.Length - offset < 5) throw new InvalidDataException("云信数据包过短。");
        byte service = payload[offset], command = payload[offset + 1], tag = payload[offset + 4];
        int serial = BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(offset + 2));
        offset += 5;
        int status = 200;
        if ((tag & 2) != 0)
        {
            if (payload.Length - offset < 2) throw new InvalidDataException("缺少云信状态码。");
            status = BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(offset));
            offset += 2;
        }
        byte[] body;
        if ((tag & 1) != 0)
        {
            if (payload.Length - offset < 4) throw new InvalidDataException("缺少云信数据长度。");
            int size = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset));
            if (size < 0 || size > MaxFrame) throw new InvalidDataException("云信解压长度超限。");
            using var compressed = new MemoryStream(payload, offset + 4, payload.Length - offset - 4);
            using var decoder = new ZLibStream(compressed, CompressionMode.Decompress);
            body = new byte[size];
            decoder.ReadExactly(body);
            if (decoder.ReadByte() != -1) throw new InvalidDataException("云信解压长度不符。");
        }
        else body = payload[offset..];
        if (!embedded && service == 4 && command is 1 or 2 or 10 or 11 && body.Length > 8)
        {
            int inner = 8;
            _ = ReadVarint(body, ref inner);
            return Unpack(body, inner, true);
        }
        return new NimPacket(service, command, serial, status, body);
    }

    internal static byte[] Handshake(byte[] key, byte[] login)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        byte[] data = [.. Varint(key.Length), .. key, .. login];
        try
        {
            using var body = new MemoryStream();
            body.Write(new byte[4]); // protocol key version 0
            int size = rsa.KeySize / 8 - 11;
            for (int offset = 0; offset < data.Length; offset += size)
                body.Write(rsa.Encrypt(data.AsSpan(offset, Math.Min(size, data.Length - offset)), RSAEncryptionPadding.Pkcs1));
            return Packet(1, 1, 0, body.ToArray());
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    // Compatibility with the server's legacy stream format. Each direction has its own state.
    internal sealed class Rc4Stream
    {
        private readonly byte[] state = new byte[256];
        private int x, y;

        internal Rc4Stream(byte[] key)
        {
            for (int i = 0; i < state.Length; i++) state[i] = (byte)i;
            int j = 0;
            for (int i = 0; i < state.Length; i++)
            {
                j = (j + state[i] + key[i % key.Length]) & 255;
                (state[i], state[j]) = (state[j], state[i]);
            }
        }

        internal void Transform(Span<byte> data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                x = (x + 1) & 255;
                y = (y + state[x]) & 255;
                (state[x], state[y]) = (state[y], state[x]);
                data[i] ^= state[(state[x] + state[y]) & 255];
            }
        }
    }
}
