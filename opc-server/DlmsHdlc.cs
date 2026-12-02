using System;
using System.IO;
using System.IO.Ports;
using System.Linq;

namespace ModbusOpcServer;

internal sealed class DlmsHdlc : IDisposable
{
    private readonly SerialPort port;
    private readonly Stream stream;
    private readonly byte[] client, server;
    private int sent, received;

    internal DlmsHdlc(DeviceConfiguration device, int timeout)
    {
        if (device.DlmsClient is < 1 or > 127 || device.DlmsServer is < 1 or > 16383)
            throw new InvalidOperationException("HDLC addresses: client 1–127, server 1–16383.");
        client = Address(device.DlmsClient);
        server = Address(device.DlmsServer);
        port = new SerialPort(device.Endpoint, device.Baud, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = timeout, WriteTimeout = timeout,
        };
        try
        {
            port.Open();
            stream = port.BaseStream;
            Start();
        }
        catch { port.Dispose(); throw; }
    }

    internal DlmsHdlc(Stream stream, ushort clientAddress, ushort serverAddress)
    {
        this.stream = stream;
        client = Address(clientAddress);
        server = Address(serverAddress);
        Start();
    }

    internal void SetTimeout(int milliseconds)
    {
        if (port == null) return;
        port.ReadTimeout = milliseconds;
        port.WriteTimeout = milliseconds;
    }

    private void Start()
    {
        Send(0x93, null);
        var answer = Read();
        if ((answer.control & 0xEF) != 0x63) throw new IOException("DLMS HDLC did not acknowledge SNRM (check the COM port, baud rate and HDLC addresses).");
    }

    internal byte[] Exchange(byte[] payload)
    {
        if (payload.Length > 125) throw new IOException("DLMS HDLC request exceeds a single 128-byte information frame.");
        Send((byte)((received << 5) | 0x10 | (sent << 1)), new byte[] { 0xE6, 0xE6, 0 }.Concat(payload).ToArray());
        sent = (sent + 1) & 7;
        using var data = new MemoryStream();
        for (var index = 0; index < 1024; index++)
        {
            var frame = Read();
            if ((frame.control & 1) != 0 || ((frame.control >> 5) & 7) != sent ||
                ((frame.control >> 1) & 7) != received)
                throw new IOException("Unexpected DLMS HDLC sequence or control.");
            received = (received + 1) & 7;
            var offset = index == 0 ? 3 : 0;
            if (frame.data.Length < offset || offset != 0 &&
                (frame.data[0] != 0xE6 || frame.data[1] != 0xE7 || frame.data[2] != 0))
                throw new IOException("Invalid DLMS HDLC LLC header.");
            data.Write(frame.data, offset, frame.data.Length - offset);
            if (!frame.more) return data.ToArray();
            Send((byte)((received << 5) | 0x11), null);
        }
        throw new IOException("Too many DLMS HDLC segments.");
    }

    private void Send(byte control, byte[] information)
    {
        var frame = CreateFrame(server, client, control, information);
        stream.Write(frame, 0, frame.Length);
    }

    internal static byte[] CreateFrame(byte[] destination, byte[] source, byte control, byte[] information, bool more = false)
    {
        var header = 3 + destination.Length + source.Length;
        var length = header + 2 + (information == null ? 0 : 2 + information.Length);
        var frame = new byte[length + 2];
        frame[0] = frame[frame.Length - 1] = 0x7E;
        frame[1] = (byte)(0xA0 | (more ? 8 : 0) | (length >> 8));
        frame[2] = (byte)length;
        Buffer.BlockCopy(destination, 0, frame, 3, destination.Length);
        Buffer.BlockCopy(source, 0, frame, 3 + destination.Length, source.Length);
        frame[header] = control;
        if (information != null)
        {
            PutCrc(frame, header + 1);
            Buffer.BlockCopy(information, 0, frame, header + 3, information.Length);
        }
        PutCrc(frame, frame.Length - 3);
        return frame;
    }

    private (byte control, byte[] data, bool more) Read()
    {
        var searched = 0;
        while (Take() != 0x7E)
            if (++searched > 4096) throw new IOException("DLMS HDLC frame delimiter not found.");
        byte first;
        do { first = Take(); }
        while (first == 0x7E && ++searched <= 4096);
        if ((first & 0xF0) != 0xA0) throw new IOException("Invalid DLMS HDLC frame format.");
        var second = Take();
        var length = (first & 7) * 256 + second;
        if (length < 7) throw new IOException("Invalid DLMS HDLC frame length.");
        var frame = new byte[length + 2];
        frame[1] = first;
        frame[2] = second;
        for (var index = 3; index < frame.Length; index++) frame[index] = Take();
        if (frame[frame.Length - 1] != 0x7E || !CheckCrc(frame, frame.Length - 3))
            throw new IOException("Invalid DLMS HDLC frame checksum.");
        var header = 3;
        bool Match(byte[] address)
        {
            var value = 0;
            var expected = 0;
            foreach (var part in address) expected = (expected << 7) | part >> 1;
            for (var i = 0; i < 4 && header < frame.Length - 3; i++)
            {
                var part = frame[header++];
                value = (value << 7) | part >> 1;
                if ((part & 1) != 0) return value == expected;
            }
            return false;
        }
        if (!Match(client) || !Match(server) || header >= frame.Length - 3)
            throw new IOException("Unexpected DLMS HDLC address.");
        var control = frame[header++];
        var size = frame.Length - 3 - header;
        if (size == 0) return (control, Array.Empty<byte>(), false);
        if (size < 2 || !CheckCrc(frame, header)) throw new IOException("Invalid DLMS HDLC header checksum.");
        return (control, frame.Skip(header + 2).Take(size - 2).ToArray(), (first & 8) != 0);
    }

    private byte Take()
    {
        var value = stream.ReadByte();
        if (value < 0) throw new EndOfStreamException("DLMS HDLC connection closed.");
        return (byte)value;
    }

    private static byte[] Address(ushort value) => value < 128
        ? new[] { (byte)(value * 2 + 1) }
        : new[] { (byte)((value >> 7) << 1), (byte)((value & 127) * 2 + 1) };

    private static ushort Crc(byte[] bytes, int end)
    {
        int crc = 0xFFFF;
        for (var index = 1; index < end; index++)
        {
            crc ^= bytes[index];
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0x8408 : 0);
        }
        return (ushort)~crc;
    }

    private static bool CheckCrc(byte[] bytes, int end) => Crc(bytes, end) == (bytes[end] | bytes[end + 1] << 8);
    private static void PutCrc(byte[] bytes, int end)
    {
        var value = Crc(bytes, end);
        bytes[end] = (byte)value;
        bytes[end + 1] = (byte)(value >> 8);
    }

    public void Dispose() => port?.Dispose();
}
