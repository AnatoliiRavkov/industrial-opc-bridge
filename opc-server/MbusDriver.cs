using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;

namespace ModbusOpcServer;

internal sealed class MbusRecordException : IOException
{
    internal MbusRecordException(ushort index) : base(UiLanguage.T($"Запись M-Bus {index} отсутствует или не является числом.",
        $"M-Bus record {index} is missing or nonnumeric.")) { }
}

internal sealed class MbusDriver : IDeviceDriver, IBlockReadDriver
{
    internal const string Protocol = "M-Bus";
    private readonly DeviceConfiguration device;
    private readonly Dictionary<byte, bool> counters = new();
    private TcpClient client;
    private int timeout;
    private const int RecordSize = sizeof(double) + 1;

    internal MbusDriver(DeviceConfiguration device) => this.device = device;
    public void SetTimeout(int milliseconds) => timeout = milliseconds;

    public object Read(byte unit, TagConfiguration tag) => Decode(ReadBlock(unit, 0, 0, 0), tag.Address, device.MbusScaleValues);
    public void Write(byte unit, TagConfiguration tag, object value) => throw new InvalidOperationException("The M-Bus driver is read-only.");

    internal static double Decode(byte[] snapshot, ushort index, bool scale)
    {
        var offset = index * RecordSize;
        if (offset + RecordSize > snapshot.Length) throw new MbusRecordException(index);
        var number = BitConverter.ToDouble(snapshot, offset);
        if (double.IsNaN(number) || double.IsInfinity(number)) throw new MbusRecordException(index);
        return scale ? number * PrimaryFactor(snapshot[offset + sizeof(double)]) : number;
    }

    private static double PrimaryFactor(byte vif)
    {
        var exponent = vif switch
        {
            <= 0x07 or >= 0x18 and <= 0x1F or >= 0x28 and <= 0x2F or >= 0x50 and <= 0x57 => (vif & 7) - 3,
            >= 0x08 and <= 0x0F or >= 0x30 and <= 0x37 => vif & 7,
            >= 0x10 and <= 0x17 or >= 0x38 and <= 0x3F => (vif & 7) - 6,
            >= 0x40 and <= 0x47 => (vif & 7) - 7,
            >= 0x48 and <= 0x4F => (vif & 7) - 9,
            >= 0x58 and <= 0x6B => (vif & 3) - 3,
            _ => 0,
        };
        return Math.Pow(10, exponent);
    }

    public byte[] ReadBlock(byte unit, byte function, ushort start, ushort quantity)
    {
        if (client == null)
        {
            client = new TcpClient { NoDelay = true };
            if (!client.ConnectAsync(device.Endpoint, device.Port).Wait(timeout))
                throw new TimeoutException("M-Bus TCP connection timed out.");
        }
        client.ReceiveTimeout = client.SendTimeout = timeout;
        var stream = client.GetStream();
        if (!counters.TryGetValue(unit, out var fcb))
        {
            SendShort(stream, 0x40, unit);
            if (ReadByte(stream) != 0xE5) throw new IOException("M-Bus meter did not acknowledge SND_NKE.");
            fcb = true;
        }
        var records = new List<(double value, byte vif)>();
        for (var page = 0; page < 16; page++)
        {
            SendShort(stream, fcb ? (byte)0x7B : (byte)0x5B, unit);
            var first = ReadByte(stream);
            if (first == 0xE5 && page != 0)
            {
                counters[unit] = !fcb;
                return Pack(records);
            }
            var more = ReadFrame(stream, first, unit, records);
            fcb = !fcb;
            counters[unit] = fcb;
            if (!more) return Pack(records);
        }
        throw new IOException("Too many M-Bus continuation frames.");
    }

    private static byte[] Pack(List<(double value, byte vif)> records)
    {
        var bytes = new byte[records.Count * RecordSize];
        for (var index = 0; index < records.Count; index++)
        {
            var offset = index * RecordSize;
            Buffer.BlockCopy(BitConverter.GetBytes(records[index].value), 0, bytes, offset, sizeof(double));
            bytes[offset + sizeof(double)] = records[index].vif;
        }
        return bytes;
    }

    private static void SendShort(NetworkStream stream, byte control, byte meter)
    {
        var frame = new[] { (byte)0x10, control, meter, unchecked((byte)(control + meter)), (byte)0x16 };
        stream.Write(frame, 0, frame.Length);
    }

    private static byte ReadByte(Stream stream)
    {
        var value = stream.ReadByte();
        if (value < 0) throw new EndOfStreamException("The M-Bus gateway closed the TCP connection.");
        return (byte)value;
    }

    private static bool ReadFrame(Stream stream, byte first, byte meter, List<(double value, byte vif)> records)
    {
        if (first != 0x68) throw new IOException("Expected an M-Bus long frame.");
        var length = ReadByte(stream);
        if (length < 15 || ReadByte(stream) != length || ReadByte(stream) != 0x68)
            throw new IOException("Invalid M-Bus long frame header.");
        var body = new byte[length];
        for (var offset = 0; offset < length;)
        {
            var count = stream.Read(body, offset, length - offset);
            if (count == 0) throw new EndOfStreamException("Incomplete M-Bus long frame.");
            offset += count;
        }
        var checksum = 0;
        foreach (var value in body) checksum += value;
        if (ReadByte(stream) != (byte)(checksum & 255) || ReadByte(stream) != 0x16)
            throw new IOException("Invalid M-Bus frame checksum or delimiter.");
        if ((body[0] & 0xCF) != 0x08 || body[1] != meter || body[2] is not (0x72 or 0x76))
            throw new IOException("M-Bus requires a variable-data response from the selected meter.");
        return ParseRecords(body,15,body[2]==0x76,records);
    }

    internal static bool ParseRecords(byte[] body,int position,bool highFirst,List<(double value,byte vif)> records)
    {
        byte Take()
        {
            if (position >= body.Length) throw new IOException("Truncated M-Bus variable-data record.");
            return body[position++];
        }
        void Skip(int count)
        {
            if (count > body.Length - position) throw new IOException("Truncated M-Bus variable-data record.");
            position += count;
        }
        while (position < body.Length)
        {
            var dif = Take();
            if (dif == 0x2F) continue;
            if (dif is 0x0F or 0x1F) return dif == 0x1F;
            var extension = dif;
            while ((extension & 0x80) != 0) extension = Take();
            var vif = Take();
            if ((vif & 0x7F) == 0x7C) Skip(Take());
            extension = vif;
            while ((extension & 0x80) != 0) extension = Take();
            var code = dif & 15;
            var bcd = code is >= 9 and <= 12 or 14;
            var integer = code is >= 1 and <= 4 or 6 or 7;
            var real = code == 5;
            var negative = false;
            var count = code switch
            {
                0 or 8 => 0, >= 1 and <= 4 => code, 5 => 4, 6 => 6, 7 => 8,
                >= 9 and <= 12 => code - 8, 14 => 6, 13 => 0,
                _ => throw new IOException("Unsupported M-Bus DIF."),
            };
            if (code == 13)
            {
                var variable = Take();
                if (variable <= 0xBF) count = variable;
                else if (variable <= 0xEF)
                {
                    count = variable & 15;
                    bcd = variable < 0xE0;
                    negative = variable is >= 0xD0 and < 0xE0;
                    integer = !bcd && count is > 0 and <= 8;
                }
                else if (variable <= 0xFA)
                {
                    count = variable & 15;
                    real = count is 4 or 8;
                }
                else throw new IOException("Unsupported M-Bus variable data length.");
            }
            var offset = position;
            Skip(count);
            var plainVif = vif & 0x7F;
            var numeric = (dif & 0x30) != 0x30 && plainVif is not (0x6C or 0x6D or 0x7F) && count > 0;
            var value = !numeric ? double.NaN : bcd ? ReadBcd(body, offset, count, highFirst, negative)
                : real ? ReadReal(body, offset, count, highFirst)
                : integer ? ReadInteger(body, offset, count, highFirst) : double.NaN;
            records.Add((value, vif));
        }
        return false;
    }

    private static double ReadBcd(byte[] bytes, int offset, int count, bool highFirst, bool negative)
    {
        double value = 0;
        for (var index = 0; index < count; index++)
        {
            var b = bytes[offset + (highFirst ? index : count - 1 - index)];
            var high = b >> 4;
            var low = b & 15;
            if (index == 0 && high == 15) { negative = true; high = 0; }
            if (high > 9 || low > 9) return double.NaN;
            value = value * 100 + high * 10 + low;
        }
        return negative ? -value : value;
    }

    private static long ReadInteger(byte[] bytes, int offset, int count, bool highFirst)
    {
        var value = (long)(sbyte)bytes[offset + (highFirst ? 0 : count - 1)];
        for (var index = 1; index < count; index++)
            value = (value << 8) | bytes[offset + (highFirst ? index : count - 1 - index)];
        return value;
    }

    private static double ReadReal(byte[] bytes, int offset, int count, bool highFirst)
    {
        var raw = new byte[count];
        for (var index = 0; index < count; index++) raw[index] = bytes[offset + (highFirst ? count - 1 - index : index)];
        return count == 4 ? BitConverter.ToSingle(raw, 0) : BitConverter.ToDouble(raw, 0);
    }

    public void Dispose() => client?.Dispose();
}
