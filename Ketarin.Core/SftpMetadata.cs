using System.Buffers.Binary;
using System.Text;

internal static class SftpMetadata
{
    private const byte Init = 1, Version = 2, Stat = 17, Status = 101, Attributes = 105;

    internal static async Task<(long? Size, DateTimeOffset? Modified)> ReadAsync(
        Stream input, Stream output, string path, CancellationToken token)
    {
        await WriteAsync(input, [Init, 0, 0, 0, 3], token);
        var version = await ReadPacketAsync(output, token);
        if (version[0] != Version || ReadUInt32(version, 1) != 3)
            throw new InvalidDataException("The SSH server does not support SFTP version 3 metadata.");

        var name = Encoding.UTF8.GetBytes(path);
        var request = new byte[name.Length + 9];
        request[0] = Stat;
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(1), 1);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(5), (uint)name.Length);
        name.CopyTo(request, 9);
        await WriteAsync(input, request, token);

        var result = await ReadPacketAsync(output, token);
        if (ReadUInt32(result, 1) != 1)
            throw new InvalidDataException("The SSH server returned mismatched file metadata.");
        if (result[0] == Status)
            throw new HttpRequestException($"SCP metadata request failed (SFTP status {ReadUInt32(result, 5)}).");
        if (result[0] != Attributes)
            throw new InvalidDataException("The SSH server returned an unexpected metadata response.");

        var flags = ReadUInt32(result, 5);
        int offset = 9;
        long? size = null;
        if ((flags & 1) != 0)
        {
            var bytes = (ulong)ReadUInt32(result, offset) << 32 | ReadUInt32(result, offset + 4);
            if (bytes <= long.MaxValue)
                size = (long)bytes;
            offset += 8;
        }
        if ((flags & 2) != 0)
            offset += 8; // UID and GID
        if ((flags & 4) != 0)
        {
            var mode = ReadUInt32(result, offset);
            if ((mode & 0xF000) == 0x4000)
                throw new InvalidDataException("The SCP URL points to a directory.");
            offset += 4;
        }
        DateTimeOffset? modified = (flags & 8) == 0 ? null
            : DateTimeOffset.FromUnixTimeSeconds(ReadUInt32(result, offset + 4));
        return (size, modified);
    }

    internal static async Task<string> ListAsync(Stream input, Stream output, string path, CancellationToken token)
    {
        await WriteAsync(input, [Init, 0, 0, 0, 3], token);
        var version = await ReadPacketAsync(output, token);
        if (version[0] != Version || ReadUInt32(version, 1) != 3)
            throw new InvalidDataException("The SSH server does not support SFTP version 3.");
        async Task<byte[]> Request(byte command, uint id, byte[] argument)
        {
            var packet = new byte[9 + argument.Length];
            packet[0] = command;
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1), id);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(5), (uint)argument.Length);
            argument.CopyTo(packet, 9);
            await WriteAsync(input, packet, token);
            var response = await ReadPacketAsync(output, token);
            if (ReadUInt32(response, 1) != id) throw new InvalidDataException("Mismatched SFTP listing response.");
            return response;
        }
        var opened = await Request(11, 1, Encoding.UTF8.GetBytes(path)); // OPENDIR
        if (opened[0] != 102) throw new HttpRequestException("SFTP could not open the directory.");
        var offset = 5;
        var handle = ReadString(opened, ref offset);
        var result = new StringBuilder();
        uint id = 2;
        while (true)
        {
            var response = await Request(12, id++, handle); // READDIR
            if (response[0] == Status && ReadUInt32(response, 5) == 1) break; // EOF
            if (response[0] != 104) throw new HttpRequestException("SFTP directory listing failed.");
            var count = ReadUInt32(response, 5);
            offset = 9;
            if (count == 0) throw new InvalidDataException("Empty SFTP listing response.");
            for (uint i = 0; i < count; i++)
            {
                var name = Encoding.UTF8.GetString(ReadString(response, ref offset));
                var line = Encoding.UTF8.GetString(ReadString(response, ref offset));
                var flags = ReadUInt32(response, offset); offset += 4;
                if ((flags & 1) != 0) offset += 8;
                if ((flags & 2) != 0) offset += 8;
                if ((flags & 4) != 0) offset += 4;
                if ((flags & 8) != 0) offset += 8;
                if ((flags & 0x80000000) != 0)
                {
                    var extensions = ReadUInt32(response, offset); offset += 4;
                    for (uint e = 0; e < extensions; e++) { ReadString(response, ref offset); ReadString(response, ref offset); }
                }
                if (offset > response.Length) throw new InvalidDataException("Incomplete SFTP listing attributes.");
                if (name is not ("." or "..")) result.AppendLine(line.Length == 0 ? name : line);
                if (result.Length > 2 * 1024 * 1024) throw new InvalidDataException("SFTP directory listing exceeds 2 MiB.");
            }
        }
        var closed = await Request(4, id, handle); // CLOSE
        if (closed[0] != Status || ReadUInt32(closed, 5) != 0) throw new HttpRequestException("SFTP could not close the directory.");
        return result.ToString();
    }

    private static byte[] ReadString(byte[] packet, ref int offset)
    {
        var length = ReadUInt32(packet, offset); offset += 4;
        if (length > packet.Length - offset) throw new InvalidDataException("Incomplete SFTP string.");
        var value = packet.AsSpan(offset, (int)length).ToArray(); offset += (int)length;
        return value;
    }

    private static async Task WriteAsync(Stream stream, byte[] packet, CancellationToken token)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, packet.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(packet, token);
        await stream.FlushAsync(token);
    }

    private static async Task<byte[]> ReadPacketAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is < 5 or > 256 * 1024)
            throw new InvalidDataException("The SSH server sent an invalid metadata packet length.");
        var packet = new byte[length];
        await stream.ReadExactlyAsync(packet, token);
        return packet;
    }

    private static uint ReadUInt32(byte[] packet, int offset) => offset <= packet.Length - 4
        ? BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(offset, 4))
        : throw new InvalidDataException("The SSH server sent incomplete file metadata.");
}

