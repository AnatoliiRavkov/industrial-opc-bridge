using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ModbusOpcServer;

public enum FinsArea { DM, CIO, WR, HR }

internal sealed class FinsReplyException : IOException
{
    internal FinsReplyException(int code) : base($"Omron FINS response 0x{code:X4}.") { }
}

internal sealed class FinsDriver : IDeviceDriver, IBlockReadDriver
{
    private readonly DeviceConfiguration device;
    private readonly DeviceDiagnostics diagnostics;
    private readonly UdpClient socket;
    private readonly byte sourceNode, destinationNode;
    private int timeout;
    private static int serviceId;

    internal FinsDriver(DeviceConfiguration device, DeviceDiagnostics diagnostics)
    {
        this.device = device;
        this.diagnostics = diagnostics;
        var target = Dns.GetHostAddresses(device.Endpoint).FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new IOException("FINS/UDP requires an IPv4 address.");
        var firstOctet = target.GetAddressBytes()[0];
        if (firstOctet == 0 || firstOctet >= 224) throw new IOException("FINS/UDP requires a unicast IPv4 address.");
        socket = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            if (device.FinsLocalPort != 0)
            {
                socket.ExclusiveAddressUse = true;
                socket.Client.Bind(new IPEndPoint(IPAddress.Any, device.FinsLocalPort));
            }
            socket.Connect(target, device.Port);
            var local = ((IPEndPoint)socket.Client.LocalEndPoint).Address;
            if (device.FinsSourceNode == 0 && local.Equals(IPAddress.Any))
            {
                using var route = new UdpClient(AddressFamily.InterNetwork);
                route.Connect(target, device.Port);
                local = ((IPEndPoint)route.Client.LocalEndPoint).Address;
            }
            sourceNode = ResolveNode(device.FinsSourceNode, local, "source");
            destinationNode = ResolveNode(device.FinsDestinationNode, target, "destination");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static byte ResolveNode(byte configured, IPAddress address, string role)
    {
        var node = configured == 0 ? address.GetAddressBytes()[3] : configured;
        if (node == 0 || node == 255) throw new IOException($"Set an explicit FINS {role} node from 1 to 254.");
        return node;
    }

    public void SetTimeout(int milliseconds) => timeout = milliseconds;

    public object Read(byte unit, TagConfiguration tag)
    {
        var type = TagCodec.Resolve(device, tag);
        var length = TagCodec.WireBytes(type, tag.StringLength, false);
        var data = Exchange(tag.FinsArea, tag.Address, tag.FinsBit, length, null);
        if (type != TagDataType.Boolean) return TagCodec.Decode(type, tag, data, false);
        if (data[0] > 1) throw new IOException("Invalid FINS bit value.");
        return data[0] == 1;
    }

    public byte[] ReadBlock(byte unit, byte function, ushort start, ushort quantity) =>
        Exchange((FinsArea)function, start, -1, quantity * 2, null);

    public void Write(byte unit, TagConfiguration tag, object value)
    {
        var data = tag.FinsBit >= 0 ? new[] { (byte)((bool)value ? 1 : 0) }
            : TagCodec.Encode(TagCodec.Resolve(device, tag), tag, value, false);
        Exchange(tag.FinsArea, tag.Address, tag.FinsBit, data.Length, data);
    }

    private byte[] Exchange(FinsArea area, ushort address, int bit, int bytes, byte[] write)
    {
        var command = (byte)(write == null ? 1 : 2);
        var sid = unchecked((byte)Interlocked.Increment(ref serviceId));
        var request = new byte[18 + (write?.Length ?? 0)];
        request[0] = 0x80;
        request[2] = 2;
        request[4] = destinationNode;
        request[7] = sourceNode;
        request[9] = sid;
        request[10] = 1;
        request[11] = command;
        request[12] = (area, bit >= 0) switch
        {
            (FinsArea.DM, false) => 0x82, (FinsArea.CIO, false) => 0xB0,
            (FinsArea.WR, false) => 0xB1, (FinsArea.HR, false) => 0xB2,
            (FinsArea.DM, true) => 0x02, (FinsArea.CIO, true) => 0x30,
            (FinsArea.WR, true) => 0x31, (FinsArea.HR, true) => 0x32,
            _ => throw new IOException("Unknown FINS memory area."),
        };
        request[13] = (byte)(address >> 8);
        request[14] = (byte)address;
        request[15] = (byte)Math.Max(bit, 0);
        var elements = bit >= 0 ? bytes : bytes / 2;
        request[16] = (byte)(elements >> 8);
        request[17] = (byte)elements;
        if (write != null) Buffer.BlockCopy(write, 0, request, 18, write.Length);
        socket.Send(request, request.Length);
        diagnostics.FinsDatagramSent();
        var clock = Stopwatch.StartNew();
        IPEndPoint peer = null;
        while (clock.ElapsedMilliseconds < timeout)
        {
            socket.Client.ReceiveTimeout = Math.Max(1, timeout - (int)clock.ElapsedMilliseconds);
            byte[] reply;
            try { reply = socket.Receive(ref peer); }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.TimedOut)
            { throw new TimeoutException("FINS/UDP response timed out.", error); }
            if (reply.Length < 14 || (reply[0] & 0x40) == 0 || reply[4] != sourceNode || reply[7] != destinationNode ||
                reply[9] != sid || reply[10] != 1 || reply[11] != command) continue;
            var code = reply[12] << 8 | reply[13];
            if (code != 0) throw new FinsReplyException(code);
            var length = write == null ? bytes : 0;
            if (reply.Length != 14 + length) throw new IOException("Invalid FINS response length.");
            var data = new byte[length];
            Buffer.BlockCopy(reply, 14, data, 0, length);
            return data;
        }
        throw new TimeoutException("FINS/UDP response timed out.");
    }

    public void Dispose() => socket.Dispose();
}
