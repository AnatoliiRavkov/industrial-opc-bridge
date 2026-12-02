using System;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Net.Sockets;

namespace ModbusOpcServer;

internal sealed class ModbusReplyException : IOException
{
    internal ModbusReplyException(byte code) : base($"Modbus exception 0x{code:X2}") { }
}

internal sealed class ModbusDriver : IDeviceDriver, IBlockReadDriver
{
    private readonly DeviceConfiguration configuration;
    private TcpClient tcp;
    private SerialPort serial;
    private ushort transaction;
    private int timeout = 1000;

    internal ModbusDriver(DeviceConfiguration configuration)
    {
        this.configuration = configuration;
    }

    public void SetTimeout(int milliseconds)
    {
        if (timeout == milliseconds) return;
        timeout = milliseconds;
        if (tcp != null)
        {
            tcp.ReceiveTimeout = timeout;
            tcp.SendTimeout = timeout;
        }
        if (serial != null)
        {
            serial.ReadTimeout = timeout;
            serial.WriteTimeout = timeout;
        }
    }

    public object Read(byte unit, TagConfiguration tag)
    {
        var bit = Drivers.IsBit(configuration, tag);
        var type = TagCodec.Resolve(configuration, tag);
        var byteCount = TagCodec.WireBytes(type, tag.StringLength, false);
        var quantity = bit ? 1 : byteCount / 2;
        var values = ReadBlock(unit, tag.Function, tag.Address, (ushort)quantity);
        if (bit) return (values[0] & 1) != 0;
        return TagCodec.Decode(type, tag, values, false);
    }

    public byte[] ReadBlock(byte unit, byte function, ushort start, ushort quantity)
    {
        var pdu = new[] { function, (byte)(start >> 8), (byte)start, (byte)(quantity >> 8), (byte)quantity };
        var reply = Exchange(unit, pdu);
        var byteCount = function <= 2 ? (quantity + 7) / 8 : quantity * 2;
        if (reply.Length != 2 + byteCount || reply[0] != function || reply[1] != byteCount)
        {
            throw new IOException("Unexpected Modbus response.");
        }
        var values = new byte[byteCount];
        Buffer.BlockCopy(reply, 2, values, 0, values.Length);
        return values;
    }

    public void Write(byte unit, TagConfiguration tag, object value)
    {
        var coil = tag.Function == 1;
        var bytes = coil ? new[] { (byte)((bool)value ? 0xFF : 0), (byte)0 }
            : TagCodec.Encode(TagCodec.Resolve(configuration, tag), tag, value, false);
        var multiple = bytes.Length > 2;
        var request = multiple ? new byte[6 + bytes.Length] : new byte[5];
        request[0] = (byte)(coil ? 5 : multiple ? 16 : 6);
        request[1] = (byte)(tag.Address >> 8);
        request[2] = (byte)tag.Address;
        if (multiple)
        {
            request[4] = (byte)(bytes.Length / 2);
            request[5] = (byte)bytes.Length;
        }
        Buffer.BlockCopy(bytes, 0, request, multiple ? 6 : 3, bytes.Length);
        var reply = Exchange(unit, request);
        if (!reply.AsSpan().SequenceEqual(request.AsSpan(0, 5)))
        {
            throw new IOException("Modbus write response does not match the request.");
        }
    }

    private byte[] Exchange(byte unit, byte[] pdu)
    {
        var reply = configuration.Mode switch
        {
            "RTU" => ExchangeSerial(unit, pdu),
            "ASCII" => ExchangeAscii(unit, pdu),
            _ => ExchangeTcp(unit, pdu),
        };
        if (reply.Length == 2 && reply[0] == (pdu[0] | 0x80))
            throw new ModbusReplyException(reply[1]);
        return reply;
    }

    private byte[] ExchangeTcp(byte unit, byte[] pdu)
    {
        if (tcp == null)
        {
            tcp = new TcpClient { NoDelay = true, ReceiveTimeout = timeout, SendTimeout = timeout };
            var connection = tcp.ConnectAsync(configuration.Endpoint, configuration.Port);
            if (!connection.Wait(timeout))
            {
                throw new TimeoutException("Modbus TCP connection timed out.");
            }
        }
        var stream = tcp.GetStream();
        var id = unchecked(++transaction);
        var request = new byte[7 + pdu.Length];
        request[0] = (byte)(id >> 8);
        request[1] = (byte)id;
        request[5] = (byte)(pdu.Length + 1);
        request[6] = unit;
        Buffer.BlockCopy(pdu, 0, request, 7, pdu.Length);
        stream.Write(request, 0, request.Length);
        var header = ReadBytes(stream, 7);
        var length = (header[4] << 8) | header[5];
        if (header[0] != request[0] || header[1] != request[1] || header[2] != 0 || header[3] != 0
            || header[6] != unit || length < 2 || length > 254)
        {
            throw new IOException("Invalid Modbus TCP header.");
        }
        return ReadBytes(stream, length - 1);
    }

    private void OpenSerial(int dataBits)
    {
        if (serial == null)
        {
            serial = new SerialPort(configuration.Endpoint, configuration.Baud,
                (Parity)Enum.Parse(typeof(Parity), configuration.Parity), dataBits, (StopBits)configuration.StopBits)
            {
                ReadTimeout = timeout, WriteTimeout = timeout,
            };
            serial.Open();
        }
    }

    private byte[] ExchangeAscii(byte unit, byte[] pdu)
    {
        OpenSerial(7);
        var request = ModbusAsciiFrame.Encode(unit, pdu);
        serial.Write(request, 0, request.Length);
        var elapsed = Stopwatch.StartNew();
        try
        {
            return ModbusAsciiFrame.ReadReply(unit, pdu[0], () =>
            {
                var remaining = timeout - (int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0) throw new TimeoutException("Modbus ASCII response timed out.");
                if (serial.BytesToRead == 0) serial.ReadTimeout = remaining;
                return serial.ReadByte();
            });
        }
        finally { serial.ReadTimeout = timeout; }
    }

    private byte[] ExchangeSerial(byte unit, byte[] pdu)
    {
        OpenSerial(8);
        var stream = serial.BaseStream;
        var request = new byte[pdu.Length + 3];
        request[0] = unit;
        Buffer.BlockCopy(pdu, 0, request, 1, pdu.Length);
        var crc = Crc(request, request.Length - 2);
        request[request.Length - 2] = (byte)crc;
        request[request.Length - 1] = (byte)(crc >> 8);
        var bitsPerCharacter = 9 + configuration.StopBits + (configuration.Parity == "None" ? 0 : 1);
        var gap = configuration.Baud > 19200 ? 2 : (int)Math.Ceiling(3500.0 * bitsPerCharacter / configuration.Baud);
        System.Threading.Thread.Sleep(gap);
        stream.Write(request, 0, request.Length);
        var prefix = ReadBytes(stream, 3);
        var exception = prefix[1] == (pdu[0] | 0x80);
        var write = pdu[0] == 5 || pdu[0] == 6 || pdu[0] == 16;
        var quantity = (pdu[3] << 8) | pdu[4];
        var readBytes = pdu[0] <= 2 ? (quantity + 7) / 8 : quantity * 2;
        if (prefix[0] != unit || !exception
            && (prefix[1] != pdu[0] || !write && prefix[2] != readBytes))
        {
            throw new IOException("Invalid Modbus RTU header.");
        }
        var dataLength = exception ? 0 : write ? 3 : prefix[2];
        var tail = ReadBytes(stream, dataLength + 2);
        var frame = new byte[3 + dataLength + 2];
        Buffer.BlockCopy(prefix, 0, frame, 0, prefix.Length);
        Buffer.BlockCopy(tail, 0, frame, 3, tail.Length);
        if (Crc(frame, frame.Length - 2) != (tail[dataLength] | tail[dataLength + 1] << 8))
        {
            throw new IOException("Invalid Modbus RTU CRC.");
        }
        var reply = new byte[2 + dataLength];
        Buffer.BlockCopy(frame, 1, reply, 0, reply.Length);
        return reply;
    }

    private static byte[] ReadBytes(Stream stream, int size)
    {
        var bytes = new byte[size];
        for (var offset = 0; offset < size;)
        {
            var count = stream.Read(bytes, offset, size - offset);
            if (count == 0) throw new EndOfStreamException("Modbus connection closed.");
            offset += count;
        }
        return bytes;
    }

    private static ushort Crc(byte[] frame, int length)
    {
        var crc = 0xFFFF;
        for (var index = 0; index < length; index++)
        {
            crc ^= frame[index];
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xA001 : 0);
            }
        }
        return (ushort)crc;
    }

    public void Dispose()
    {
        tcp?.Dispose();
        serial?.Dispose();
        tcp = null;
        serial = null;
    }
}
