using System;
using System.IO;

namespace ModbusOpcServer;

internal static class ModbusAsciiFrame
{
    private const string Hex = "0123456789ABCDEF";
    private const int MaxData = 255;

    internal static byte[] Encode(byte unit, byte[] pdu)
    {
        var frame = new byte[3 + 2 * (pdu.Length + 2)];
        frame[0] = (byte)':';
        frame[frame.Length - 2] = (byte)'\r';
        frame[frame.Length - 1] = (byte)'\n';
        void Put(int position, byte value)
        {
            frame[position] = (byte)Hex[value >> 4];
            frame[position + 1] = (byte)Hex[value & 15];
        }
        Put(1, unit);
        var sum = (int)unit;
        for (var index = 0; index < pdu.Length; index++)
        {
            var value = pdu[index];
            Put(3 + index * 2, value);
            sum += value;
        }
        Put(frame.Length - 4, unchecked((byte)-sum));
        return frame;
    }

    internal static byte[] ReadReply(byte unit, byte function, Func<int> read)
    {
        var bytes = new byte[MaxData];
        var count = 0;
        var high = -1;
        var inFrame = false;
        var sawCr = false;
        while (true)
        {
            var current = read();
            if (current < 0) throw new EndOfStreamException("Modbus ASCII connection closed.");
            if (current == ':')
            {
                count = 0;
                high = -1;
                inFrame = true;
                sawCr = false;
                continue;
            }
            if (!inFrame) continue;
            if (sawCr)
            {
                if (current != '\n' || high >= 0 || count < 3)
                    throw new IOException("Invalid Modbus ASCII framing.");
                inFrame = false;
                if (bytes[0] != unit || bytes[1] != function && bytes[1] != (function | 0x80)) continue;
                var sum = 0;
                for (var index = 0; index < count; index++) sum += bytes[index];
                if ((sum & 255) != 0) throw new IOException("Invalid Modbus ASCII LRC.");
                var pdu = new byte[count - 2];
                Buffer.BlockCopy(bytes, 1, pdu, 0, pdu.Length);
                return pdu;
            }
            if (current == '\r') { sawCr = true; continue; }
            var nibble = current >= '0' && current <= '9' ? current - '0'
                : current >= 'A' && current <= 'F' ? current - 'A' + 10
                : current >= 'a' && current <= 'f' ? current - 'a' + 10 : -1;
            if (nibble < 0 || count == MaxData) throw new IOException("Invalid Modbus ASCII hex data or length.");
            if (high < 0) high = nibble;
            else
            {
                bytes[count++] = (byte)(high * 16 + nibble);
                high = -1;
            }
        }
    }
}
