using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using Opc.Ua;

namespace ModbusOpcServer;

internal sealed class Iec104Driver : IDeviceDriver
{
    internal const string Protocol = "IEC-104";

    internal sealed class Point
    {
        internal object Value { get; }
        internal StatusCode Quality { get; }
        internal DateTime Timestamp { get; }

        internal Point(object value, StatusCode quality, DateTime timestamp)
        {
            Value = value;
            Quality = quality;
            Timestamp = timestamp;
        }
    }

    private readonly DeviceConfiguration device;
    private readonly Dictionary<int, Point> points = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private TcpClient client;
    private NetworkStream stream;
    private int timeout;
    private int sendSequence, receiveSequence, acknowledged;
    private long lastReceive, lastInterrogation, outstandingSince, testSent = -1;
    internal bool InterrogationFinished { get; private set; }
    private long lastCounterPoll = -1;

    internal Iec104Driver(DeviceConfiguration device) => this.device = device;
    public void SetTimeout(int milliseconds) => timeout = milliseconds;
    public object Read(byte unit, TagConfiguration tag) => ReadPoints().TryGetValue(tag.IecIoa, out var point) ? point.Value : null;
    public void Write(byte unit, TagConfiguration tag, object value) => throw new InvalidOperationException("IEC-104 telemetry is read-only.");

    internal IReadOnlyDictionary<int, Point> ReadPoints()
    {
        if (client == null) Connect();
        client.ReceiveTimeout = client.SendTimeout = timeout;
        for (var frames = 0; frames < 256 && client.Client.Poll(0, SelectMode.SelectRead); frames++)
            Receive();
        var now = clock.ElapsedMilliseconds;
        if ((sendSequence != acknowledged && now - outstandingSince >= timeout) ||
            (testSent >= 0 && now - testSent >= timeout))
            throw new TimeoutException("IEC-104 acknowledgement timed out.");
        if (device.IecInterrogationSeconds > 0 && now - lastInterrogation >= device.IecInterrogationSeconds * 1000L && sendSequence == acknowledged)
            Interrogate();
        if (device.IecCounterSeconds > 0 && InterrogationFinished && sendSequence == acknowledged &&
            (lastCounterPoll < 0 || now - lastCounterPoll >= device.IecCounterSeconds * 1000L))
        {
            SendInterrogation(101, 5);
            lastCounterPoll = now;
        }
        if (testSent < 0 && now - lastReceive >= 20000)
        {
            SendU(0x43);
            testSent = now;
        }
        return points;
    }

    internal IReadOnlyDictionary<int, Point> ReadInterrogation()
    {
        var started = Stopwatch.StartNew();
        do
        {
            ReadPoints();
            if (InterrogationFinished) break;
            System.Threading.Thread.Sleep(50);
        }
        while (started.ElapsedMilliseconds < Math.Max(5000, timeout));
        return points;
    }

    private void Connect()
    {
        client = new TcpClient { NoDelay = true, ReceiveTimeout = timeout, SendTimeout = timeout };
        if (!client.ConnectAsync(device.Endpoint, device.Port).Wait(timeout)) throw new TimeoutException("IEC-104 connection timed out.");
        stream = client.GetStream();
        SendU(0x07);
        var reply = ReadFrame();
        if (reply.Length != 4 || reply[0] != 0x0B || reply[1] != 0 || reply[2] != 0 || reply[3] != 0)
            throw new IOException("IEC-104 station did not confirm STARTDT.");
        Interrogate();
    }

    private void Interrogate()
    {
        SendInterrogation(100, 20);
        lastInterrogation = outstandingSince;
        InterrogationFinished = false;
    }

    private void SendInterrogation(byte type, byte qualifier)
    {
        var send = sendSequence << 1;
        var receive = receiveSequence << 1;
        var ca = device.IecStation;
        var frame = new byte[] { 0x68, 14, (byte)send, (byte)(send >> 8), (byte)receive, (byte)(receive >> 8),
            type, 1, 6, 0, (byte)ca, (byte)(ca >> 8), 0, 0, 0, qualifier };
        stream.Write(frame, 0, frame.Length);
        sendSequence = (sendSequence + 1) & 0x7FFF;
        outstandingSince = clock.ElapsedMilliseconds;
    }

    private void SendU(byte control)
    {
        var frame = new byte[] { 0x68, 4, control, 0, 0, 0 };
        stream.Write(frame, 0, frame.Length);
    }

    private byte[] ReadFrame()
    {
        if (stream.ReadByte() != 0x68) throw new IOException("Invalid IEC-104 frame start or closed connection.");
        var length = stream.ReadByte();
        if (length < 4 || length > 253) throw new IOException("Invalid IEC-104 frame length.");
        var frame = new byte[length];
        for (var offset = 0; offset < frame.Length;)
        {
            var count = stream.Read(frame, offset, frame.Length - offset);
            if (count == 0) throw new EndOfStreamException("Incomplete IEC-104 frame.");
            offset += count;
        }
        lastReceive = clock.ElapsedMilliseconds;
        return frame;
    }

    private void Receive()
    {
        var frame = ReadFrame();
        if ((frame[0] & 3) == 3)
        {
            if (frame.Length != 4 || frame[1] != 0 || frame[2] != 0 || frame[3] != 0)
                throw new IOException("Invalid IEC-104 U-frame.");
            if (frame[0] == 0x43) SendU(0x83);
            else if (frame[0] == 0x83) testSent = -1;
            else if (frame[0] == 0x13) { SendU(0x23); throw new IOException("IEC-104 station stopped data transfer."); }
            return;
        }
        if ((frame[2] & 1) != 0) throw new IOException("Invalid IEC-104 receive sequence.");
        var ack = (frame[2] | frame[3] << 8) >> 1;
        if (((ack - acknowledged) & 0x7FFF) > ((sendSequence - acknowledged) & 0x7FFF))
            throw new IOException("Unexpected IEC-104 acknowledgement.");
        acknowledged = ack;
        if ((frame[0] & 1) != 0)
        {
            if (frame.Length != 4 || frame[0] != 1 || frame[1] != 0)
                throw new IOException("Invalid IEC-104 S-frame.");
            return;
        }
        if (((frame[0] | frame[1] << 8) >> 1) != receiveSequence) throw new IOException("Unexpected IEC-104 send sequence.");
        ParseAsdu(frame);
        receiveSequence = (receiveSequence + 1) & 0x7FFF;
        var receive = receiveSequence << 1;
        var response = new byte[] { 0x68, 4, 1, 0, (byte)receive, (byte)(receive >> 8) };
        stream.Write(response, 0, response.Length);
    }

    private void ParseAsdu(byte[] frame)
    {
        if (frame.Length < 10) throw new IOException("Truncated IEC-104 ASDU.");
        if ((frame[8] | frame[9] << 8) != device.IecStation || (frame[6] & 0x80) != 0) return;
        var cause = frame[6] & 63;
        var type = frame[4];
        if (type == 100)
        {
            if ((frame[6] & 0x40) != 0) throw new IOException("IEC-104 station rejected general interrogation.");
            if (cause == 10) InterrogationFinished = true;
            return;
        }
        if ((frame[6] & 0x40) != 0 || cause is < 1 or > 41) return;
        var timestamped = type is 30 or 31 or 32 or 33 or 34 or 35 or 36 or 37;
        var counter = type is 15 or 37;
        var length = type switch
        {
            1 or 3 or 30 or 31 => 1,
            5 or 32 => 2,
            9 or 11 or 34 or 35 => 3,
            7 or 13 or 15 or 33 or 36 or 37 => 5,
            21 => 2,
            _ => 0,
        };
        if (length == 0) return;
        var count = frame[5] & 127;
        var sequential = (frame[5] & 0x80) != 0;
        var position = 10;
        var ioa = 0;
        var received = DateTime.UtcNow;
        var measureLength = length + (timestamped ? 7 : 0);
        var expected = position + measureLength * count + 3 * (sequential ? 1 : count);
        if (count == 0 || expected != frame.Length) throw new IOException("Invalid IEC-104 telemetry object size.");
        for (var index = 0; index < count; index++)
        {
            if (index == 0 || !sequential)
            {
                ioa = frame[position] | frame[position + 1] << 8 | frame[position + 2] << 16;
                position += 3;
            }
            else if (++ioa > 0xFFFFFF) throw new IOException("IEC-104 object address exceeds 24 bits.");
            var quality = type == 21 ? 0 : frame[position + length - 1];
            object value = type switch
            {
                1 or 30 => (object)((frame[position] & 1) != 0),
                3 or 31 => (double)(frame[position] & 3),
                5 or 32 => (double)(((frame[position] & 127) ^ 64) - 64),
                7 or 33 => (double)BitConverter.ToUInt32(frame, position),
                15 or 37 => (double)BitConverter.ToInt32(frame, position),
                9 or 34 or 21 => (short)(frame[position] | frame[position + 1] << 8) / 32768.0,
                11 or 35 => (double)(short)(frame[position] | frame[position + 1] << 8),
                _ => (double)BitConverter.ToSingle(frame, position),
            };
            StatusCode status = (quality & 0x80) != 0 ? StatusCodes.BadDeviceFailure
                : (counter ? (quality & 0x60) != 0
                    : (quality & 0x70) != 0 ||
                        ((type is 5 or 7 or 9 or 11 or 13 or 32 or 33 or 34 or 35 or 36) && (quality & 1) != 0) ||
                        ((type is 5 or 32) && (frame[position] & 0x80) != 0))
                ? StatusCodes.Uncertain : StatusCodes.Good;
            var time = timestamped ? ReadTime(frame, position + length) ?? received : received;
            points[ioa] = new Point(value, status, time);
            position += measureLength;
        }
    }

    private DateTime? ReadTime(byte[] frame, int offset)
    {
        var milliseconds = frame[offset] | frame[offset + 1] << 8;
        var minute = frame[offset + 2];
        if ((minute & 0x80) != 0 || milliseconds > 59999) return null;
        try
        {
            var time = new DateTime(2000 + (frame[offset + 6] & 127), frame[offset + 5] & 15, frame[offset + 4] & 31,
                frame[offset + 3] & 31, minute & 63, 0, DateTimeKind.Unspecified).AddMilliseconds(milliseconds);
            return device.IecTimeIsUtc ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : TimeZoneInfo.ConvertTimeToUtc(time, TimeZoneInfo.Local);
        }
        catch (ArgumentException) { return null; }
    }

    public void Dispose() => client?.Dispose();
}
