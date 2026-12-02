using System;
using System.IO;
using System.Net.Sockets;

namespace ModbusOpcServer;

public enum McArea : byte
{
    D = 0xA8, M = 0x90, X = 0x9C, Y = 0x9D, B = 0xA0, W = 0xB4, R = 0xAF,
}

internal sealed class McReplyException : IOException
{
    internal McReplyException(int code) : base($"Mitsubishi MC/SLMP end code 0x{code:X4}.") { }
}

internal sealed class McDriver : IDeviceDriver, IBlockReadDriver
{
    internal const string Protocol = "MC/SLMP";
    private readonly DeviceConfiguration device;
    private TcpClient client;
    private int timeout;

    internal McDriver(DeviceConfiguration device) => this.device = device;

    internal static bool IsBit(McArea area) => area is McArea.M or McArea.X or McArea.Y or McArea.B;

    internal static bool UsesHexadecimalAddress(McArea area) => area is McArea.X or McArea.Y or McArea.B or McArea.W;

    public void SetTimeout(int milliseconds) => timeout = milliseconds;

    public object Read(byte unit, TagConfiguration tag)
    {
        var type = TagCodec.Resolve(device, tag);
        var bits = IsBit(tag.McArea);
        var count = bits ? 1 : TagCodec.WireBytes(type, tag.StringLength, false) / 2;
        var data = ReadBlock(unit, (byte)tag.McArea, tag.Address, (ushort)count);
        return bits ? (object)(data[0] != 0) : TagCodec.Decode(type, tag, data, false);
    }

    public byte[] ReadBlock(byte unit, byte function, ushort start, ushort quantity)
    {
        var area = (McArea)function;
        var bits = IsBit(area);
        var data = Exchange(area, start, quantity, null, bits ? (quantity + 1) / 2 : quantity * 2);
        if (!bits)
        {
            SwapWordBytes(data);
            return data;
        }
        var packed = new byte[(quantity + 7) / 8];
        for (var index = 0; index < quantity; index++)
        {
            var nibble = (data[index / 2] >> (index % 2 == 0 ? 4 : 0)) & 0x0F;
            if (nibble > 1) throw new IOException("Invalid MC/SLMP bit response.");
            if (nibble == 1) packed[index / 8] |= (byte)(1 << (index % 8));
        }
        return packed;
    }

    public void Write(byte unit, TagConfiguration tag, object value)
    {
        if (tag.McArea == McArea.X) throw new InvalidOperationException("Mitsubishi X inputs are read-only.");
        if (IsBit(tag.McArea))
        {
            Exchange(tag.McArea, tag.Address, 1, new[] { (byte)((bool)value ? 0x10 : 0) }, 0);
            return;
        }
        var data = TagCodec.Encode(TagCodec.Resolve(device, tag), tag, value, false);
        SwapWordBytes(data);
        Exchange(tag.McArea, tag.Address, (ushort)(data.Length / 2), data, 0);
    }

    private byte[] Exchange(McArea area, ushort start, ushort count, byte[] write, int responseBytes)
    {
        if (client == null)
        {
            client = new TcpClient { NoDelay = true };
            if (!client.ConnectAsync(device.Endpoint, device.Port).Wait(timeout))
                throw new TimeoutException("MC/SLMP TCP connection timed out.");
        }
        client.ReceiveTimeout = client.SendTimeout = timeout;
        var stream = client.GetStream();
        var request = new byte[21 + (write?.Length ?? 0)];
        request[0] = 0x50;
        request[2] = device.McNetwork;
        request[3] = device.McStation;
        PutWord(request, 4, device.McModuleIo);
        request[6] = device.McMultidropStation;
        PutWord(request, 7, request.Length - 9);
        PutWord(request, 9, (timeout + 249) / 250);
        PutWord(request, 11, write == null ? 0x0401 : 0x1401);
        request[13] = (byte)(IsBit(area) ? 1 : 0);
        PutWord(request, 15, start);
        request[18] = (byte)area;
        PutWord(request, 19, count);
        if (write != null) Buffer.BlockCopy(write, 0, request, 21, write.Length);
        stream.Write(request, 0, request.Length);

        var header = ReadBytes(stream, 9);
        if (header[0] != 0xD0 || header[1] != 0)
            throw new IOException("Invalid binary 3E response header.");
        for (var index = 2; index <= 6; index++)
            if (header[index] != request[index]) throw new IOException("Unexpected MC/SLMP response route.");
        var length = header[7] | header[8] << 8;
        if (length < 2 || length > 2048) throw new IOException("Invalid binary 3E response length.");
        var response = ReadBytes(stream, length);
        var code = response[0] | response[1] << 8;
        if (code != 0) throw new McReplyException(code);
        if (length != 2 + responseBytes) throw new IOException("Unexpected MC/SLMP payload length.");
        var result = new byte[responseBytes];
        Buffer.BlockCopy(response, 2, result, 0, result.Length);
        return result;
    }

    private static void PutWord(byte[] bytes, int offset, int value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + 1] = (byte)(value >> 8);
    }

    private static void SwapWordBytes(byte[] data)
    {
        for (var index = 0; index < data.Length; index += 2)
            (data[index], data[index + 1]) = (data[index + 1], data[index]);
    }

    private static byte[] ReadBytes(NetworkStream stream, int length)
    {
        var result = new byte[length];
        for (var offset = 0; offset < length;)
        {
            var count = stream.Read(result, offset, length - offset);
            if (count == 0) throw new EndOfStreamException("MC/SLMP connection closed.");
            offset += count;
        }
        return result;
    }

    public void Dispose() => client?.Dispose();
}
