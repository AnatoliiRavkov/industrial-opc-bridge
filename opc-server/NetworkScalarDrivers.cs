using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace ModbusOpcServer;

internal sealed class NetworkReadException : IOException
{
    internal NetworkReadException(string message) : base(message) { }
}

internal abstract class NetworkScalarDriver : IDeviceDriver
{
    protected readonly DeviceConfiguration Device;
    protected int Timeout;
    protected NetworkScalarDriver(DeviceConfiguration device) => Device = device;
    public void SetTimeout(int milliseconds) => Timeout = milliseconds;
    public abstract object Read(byte unit, TagConfiguration tag);
    public abstract void Dispose();
    public void Write(byte unit, TagConfiguration tag, object value) => throw new InvalidOperationException("This driver supports reading only.");
    protected object ConvertValue(TagConfiguration tag, object value)
    {
        try
        {
            return Convert.ChangeType(value, TagCodec.Resolve(Device, tag) switch
            {
                TagDataType.Boolean => typeof(bool), TagDataType.UInt8 => typeof(byte),
                TagDataType.Int16 => typeof(short), TagDataType.UInt16 => typeof(ushort),
                TagDataType.Int32 => typeof(int), TagDataType.UInt32 => typeof(uint),
                TagDataType.Int64 => typeof(long), TagDataType.UInt64 => typeof(ulong),
                TagDataType.Float32 => typeof(float), TagDataType.Float64 => typeof(double),
                _ => typeof(string),
            }, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException)
        { throw new NetworkReadException("The device value does not match the configured tag type."); }
    }
}

internal sealed partial class BacnetIpDriver : NetworkScalarDriver
{
    internal const string Protocol = "BACnet/IP";
    private static readonly System.Collections.Generic.Dictionary<string, int> ObjectTypes = new()
    { ["AI"] = 0, ["AO"] = 1, ["AV"] = 2, ["BI"] = 3, ["BO"] = 4, ["BV"] = 5, ["MSI"] = 13, ["MSO"] = 14, ["MSV"] = 19 };
    private UdpClient socket;
    private byte invoke;
    internal BacnetIpDriver(DeviceConfiguration device) : base(device) { }
    internal static bool Address(string address, out uint objectId)
    {
        var parts = address.Split(':');
        objectId = 0;
        if (parts.Length != 2 || !uint.TryParse(parts[1], out var instance) || instance >= 4194304) return false;
        if (!ObjectTypes.TryGetValue(parts[0].ToUpperInvariant(), out var type)) return false;
        objectId = ((uint)type << 22) | instance;
        return true;
    }
    public override object Read(byte unit, TagConfiguration tag)
    {
        if (!Address(tag.Symbol, out var id)) throw new FormatException("BACnet object example: AI:0, AV:2, BV:1.");
        var value = ReadProperty(id, 85);
        var type = value[0] >> 4;
        var length = value[0] & 7;
        if (type == 1 && length <= 1 && value.Length == 1) return ConvertValue(tag, length != 0);
        if (length is < 1 or > 4 || value.Length != 1 + length)
            throw new NetworkReadException("Unsupported BACnet Present_Value encoding.");
        var number = Unsigned(value, 1, length);
        object scalar = type switch
        {
            2 or 9 => (object)number,
            3 => (int)(number << (32 - length * 8)) >> (32 - length * 8),
            4 when length == 4 => BitConverter.ToSingle(BitConverter.GetBytes(number), 0),
            _ => throw new NetworkReadException($"Unsupported BACnet value type {type}."),
        };
        return ConvertValue(tag, scalar);
    }

    private void Connect()
    {
        if (socket == null)
        {
            socket = new UdpClient(AddressFamily.InterNetwork);
            socket.Connect(Device.Endpoint, Device.Port);
        }
    }

    internal (uint Instance, string[] Objects) Discover()
    {
        Connect();
        var whoIs = new byte[] { 0x81, 0x0A, 0, 8, 1, 0, 0x10, 8 };
        socket.Send(whoIs, whoIs.Length);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < Timeout)
        {
            var packet = Receive(timer);
            if (!Valid(packet) || packet.Length < 13 || packet[6] != 0x10 || packet[7] != 0 || packet[8] != 0xC4) continue;
            var id = Unsigned(packet, 9, 4);
            if ((id >> 22) != 8) continue;
            var count = ReadProperty(id, 76, 0);
            var size = count[0] & 7;
            if (count[0] >> 4 != 2 || size is < 1 or > 4 || count.Length != size + 1)
                throw new NetworkReadException("Invalid BACnet Object_List length.");
            var total = Unsigned(count, 1, size);
            if (total > 2048) throw new NetworkReadException("BACnet discovery supports up to 2048 objects per device.");
            var addresses = new System.Collections.Generic.List<string>();
            for (ushort index = 1; index <= total; index++)
            {
                if (timer.ElapsedMilliseconds >= Math.Max(15000, Timeout)) throw new TimeoutException("BACnet discovery timed out.");
                var item = ReadProperty(id, 76, index);
                if (item.Length != 5 || item[0] != 0xC4) throw new NetworkReadException("Invalid BACnet Object_List entry.");
                var objectId = Unsigned(item, 1, 4);
                var code = ObjectTypes.FirstOrDefault(entry => entry.Value == (int)(objectId >> 22)).Key;
                if (code != null) addresses.Add($"{code}:{objectId & 0x3FFFFF}");
            }
            return (id & 0x3FFFFF, addresses.ToArray());
        }
        throw new TimeoutException("No BACnet I-Am response.");
    }

    private byte[] ReadProperty(uint id, byte property, ushort? index = null)
    {
        Connect();
        var request = new byte[] { 0x81, 0x0A, 0, 17, 1, 4, 0, 4, ++invoke, 12, 0x0C,
            (byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id, 0x19, property };
        if (index.HasValue)
        {
            var n = index.Value;
            request = request.Concat(n <= 255 ? new[] { (byte)0x29, (byte)n } : new[] { (byte)0x2A, (byte)(n >> 8), (byte)n }).ToArray();
            request[3] = (byte)request.Length;
        }
        socket.Send(request, request.Length);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < Timeout)
        {
            var reply = Receive(timer);
            if (!Valid(reply) || reply[7] != invoke) continue;
            if ((reply[6] & 0xF0) is 0x50 or 0x60 or 0x70)
                throw new NetworkReadException($"BACnet rejected ReadProperty (PDU 0x{reply[6]:X2}).");
            var opening = request.Length - 1;
            if (reply.Length < opening + 3 || reply[6] != 0x30 || reply[8] != 12 ||
                !reply.Skip(9).Take(request.Length - 10).SequenceEqual(request.Skip(10)) ||
                reply[opening] != 0x3E || reply[reply.Length - 1] != 0x3F)
                throw new IOException("Unexpected BACnet ReadProperty ACK.");
            return reply.Skip(opening + 1).Take(reply.Length - opening - 2).ToArray();
        }
        throw new TimeoutException("No BACnet ReadProperty response.");
    }
    private byte[] Receive(System.Diagnostics.Stopwatch timer)
    {
        socket.Client.ReceiveTimeout = Math.Max(1, Timeout - (int)timer.ElapsedMilliseconds);
        var source = new IPEndPoint(IPAddress.Any, 0);
        return socket.Receive(ref source);
    }
    private static bool Valid(byte[] reply) => reply.Length >= 8 && reply[0] == 0x81 && reply[1] == 0x0A &&
        (reply[2] << 8 | reply[3]) == reply.Length && reply[4] == 1 && reply[5] == 0;
    private static uint Unsigned(byte[] value, int start, int length)
    {
        uint number = 0;
        for (var index = 0; index < length; index++) number = number << 8 | value[start + index];
        return number;
    }
    public override void Dispose() => socket?.Dispose();
}

internal sealed partial class AdsDriver : NetworkScalarDriver
{
    internal const string Protocol = "Beckhoff ADS";
    private TcpClient client;
    private byte[] source, target;
    private uint invoke;
    internal AdsDriver(DeviceConfiguration device) : base(device) { }

    internal static bool NetId(string text, out byte[] bytes)
    {
        bytes = new byte[6];
        var parts = (text ?? "").Split('.');
        if (parts.Length != 6) return false;
        for (var i = 0; i < 6; i++) if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i])) return false;
        return true;
    }

    private void Connect()
    {
        if (client == null)
        {
            if (!NetId(Device.AdsTarget, out target) || !NetId(Device.AdsSource, out source))
                throw new FormatException("Enter both AMS Net IDs, for example 192.168.1.10.1.1.");
            client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            if (!client.ConnectAsync(Device.Endpoint, Device.Port).Wait(Timeout)) throw new TimeoutException("ADS TCP connection timed out.");
        }
        client.ReceiveTimeout = client.SendTimeout = Timeout;
    }

    public override object Read(byte unit, TagConfiguration tag)
    {
        Connect();
        var type = TagCodec.Resolve(Device, tag);
        var size = type == TagDataType.String ? tag.StringLength + 1 : TagCodec.WireBytes(type, tag.StringLength, true);
        if (type is TagDataType.Boolean or TagDataType.UInt8) size = 1;
        var symbol = Encoding.ASCII.GetBytes(tag.Symbol + "\0");
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.ASCII, true))
        {
            writer.Write(0xF004u); // ADS read by symbol name
            writer.Write(0u);
            writer.Write((uint)size);
            writer.Write((uint)symbol.Length);
            writer.Write(symbol);
        }
        var data = Exchange(payload.ToArray(), size);
        return type == TagDataType.String ? Encoding.UTF8.GetString(data).Split('\0')[0] : type switch
        {
            TagDataType.Boolean => (object)(data[0] != 0), TagDataType.UInt8 => data[0],
            TagDataType.Int16 => BitConverter.ToInt16(data, 0), TagDataType.UInt16 => BitConverter.ToUInt16(data, 0),
            TagDataType.Int32 => BitConverter.ToInt32(data, 0), TagDataType.UInt32 => BitConverter.ToUInt32(data, 0),
            TagDataType.Int64 => BitConverter.ToInt64(data, 0), TagDataType.UInt64 => BitConverter.ToUInt64(data, 0),
            TagDataType.Float32 => BitConverter.ToSingle(data, 0), TagDataType.Float64 => BitConverter.ToDouble(data, 0),
            _ => throw new NetworkReadException("Unsupported ADS type."),
        };
    }

    private byte[] Exchange(byte[] payload, int size, ushort service = 9)
    {
        var stream = client.GetStream();
        var id = ++invoke;
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write((ushort)0); writer.Write(32 + payload.Length);
        writer.Write(target); writer.Write(Device.AdsPort); writer.Write(source); writer.Write((ushort)32769);
        writer.Write(service); writer.Write((ushort)4); writer.Write(payload.Length); writer.Write(0); writer.Write(id); writer.Write(payload);
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        var command = reader.ReadUInt16();
        var length = reader.ReadInt32();
        if (command != 0 || length < 32 || length > size + 40) throw new IOException("Invalid ADS TCP header.");
        var header = reader.ReadBytes(32);
        if (header.Length != 32 || !header.Take(6).SequenceEqual(source) || !header.Skip(8).Take(6).SequenceEqual(target) ||
            BitConverter.ToUInt16(header, 16) != service || BitConverter.ToUInt16(header, 18) != 5 ||
            BitConverter.ToInt32(header, 20) != length - 32 || BitConverter.ToUInt32(header, 28) != id)
            throw new IOException("Unexpected ADS response.");
        var amsError = BitConverter.ToUInt32(header, 24);
        if (amsError != 0) throw new IOException($"AMS router error 0x{amsError:X}. Check the route and AMS Net IDs.");
        if (length < 40) throw new IOException("Truncated ADS response.");
        var error = reader.ReadUInt32();
        var declared = reader.ReadInt32();
        var data = reader.ReadBytes(length - 40);
        if (error != 0) throw new NetworkReadException($"ADS device error 0x{error:X}. Check the symbol name and type.");
        if (declared != size || data.Length != size) throw new NetworkReadException("ADS symbol size differs from the selected type.");
        return data;
    }
    public override void Dispose() => client?.Dispose();
}

internal sealed partial class Iec61850Driver : NetworkScalarDriver
{
    internal const string Protocol = "IEC 61850 MMS";
#if IEC61850_MMS
    internal const bool Available = true;
    private IntPtr connection;
#else
    internal const bool Available = false;
#endif
    internal static string UnavailableMessage => UiLanguage.T(
        "Этот выпуск не поддерживает IEC 61850 MMS. Устройства и исходный XML-проект не изменены.",
        "This release does not support IEC 61850 MMS. Your devices and original XML project have not been changed.");
    internal Iec61850Driver(DeviceConfiguration device) : base(device) { }

    internal static bool Address(string address, out string reference, out int constraint)
    {
        var separator = address.LastIndexOf('@');
        reference = separator > 0 ? address.Substring(0, separator) : address;
        var fc = separator > 0 ? address.Substring(separator + 1) : "MX";
        constraint = Array.IndexOf(new[] { "ST", "MX", "SP", "SV", "CF", "DC", "SG", "SE", "SR", "OR", "BL", "EX", "CO" }, fc.ToUpperInvariant());
        return constraint >= 0 && reference.IndexOf('/') > 0 && reference.IndexOf('.') > reference.IndexOf('/');
    }

#if IEC61850_MMS
    public override object Read(byte unit, TagConfiguration tag)
    {
        if (!Address(tag.Symbol, out var reference, out var constraint))
            throw new FormatException("IEC 61850 reference example: IEDLD0/MMXU1.TotW.mag.f@MX.");
        try
        {
            Connect();
            var value = Native.IedConnection_readObject(connection, out var error, reference, constraint);
            if (error is 1 or 3 or 20)
            {
                if (value != IntPtr.Zero) Native.MmsValue_delete(value);
                throw new IOException($"IEC 61850 communication error {error}.");
            }
            if (value == IntPtr.Zero) throw new NetworkReadException($"IEC 61850 read error {error}.");
            try
            {
                if (error != 0) throw new NetworkReadException($"IEC 61850 read error {error}.");
                var scalar = ReportScalar(value) ??
                    throw new NetworkReadException("The IEC 61850 reference must point to a scalar attribute.");
                return ConvertValue(tag, scalar);
            }
            finally { Native.MmsValue_delete(value); }
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Dispose();
            throw new InvalidOperationException(UiLanguage.T("Не удалось загрузить x86-библиотеку IEC 61850 или её зависимости.",
                "Could not load the x86 IEC 61850 library or its dependencies."), error);
        }
    }

    private static object ReportScalar(IntPtr value) => Native.MmsValue_getType(value) switch
    {
        2 => (object)Native.MmsValue_getBoolean(value), 4 => Native.MmsValue_toInt64(value),
        5 => Native.MmsValue_toUint32(value), 6 => Native.MmsValue_toDouble(value),
        8 or 13 => Marshal.PtrToStringAnsi(Native.MmsValue_toString(value)),
        _ => null,
    };

    internal bool ReportConnected => connection != IntPtr.Zero && Native.IedConnection_getState(connection) == 2;
    internal object ConvertReport(TagConfiguration tag, object value) => ConvertValue(tag, value);

    private void Connect()
    {
        if (connection != IntPtr.Zero) return;
        if (!File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "iec61850.dll")))
            throw new InvalidOperationException(UiLanguage.T("Для IEC 61850 нужна x86-библиотека iec61850.dll рядом с EXE.",
                "IEC 61850 requires the x86 iec61850.dll beside the EXE."));
        connection = Native.IedConnection_create();
        if (connection == IntPtr.Zero) throw new IOException("Cannot create the IEC 61850 connection.");
        Native.IedConnection_setConnectTimeout(connection, (uint)Timeout);
        Native.IedConnection_setRequestTimeout(connection, (uint)Timeout);
        Native.IedConnection_connect(connection, out var connectError, Device.Endpoint, Device.Port);
        if (connectError != 0)
        {
            Dispose();
            throw new IOException($"IEC 61850 connect error {connectError}.");
        }
    }

    internal string[] Discover()
    {
        Connect();
        var devices = Native.IedConnection_getLogicalDeviceList(connection, out var error);
        var names = ReadDirectory(devices, error);
        var references = new System.Collections.Generic.List<string>();
        foreach (var device in names)
        {
            var list = Native.IedConnection_getLogicalDeviceVariables(connection, out error, device);
            var variables = ReadDirectory(list, error);
            var containers = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var variable in variables)
            {
                var separator = variable.LastIndexOf('$');
                if (separator > 0) containers.Add(variable.Substring(0, separator));
            }
            foreach (var variable in variables)
            {
                if (containers.Contains(variable)) continue;
                var fields = variable.Split('$');
                if (fields.Length < 4 || fields[1] is not ("ST" or "MX")) continue;
                var reference = device + "/" + fields[0] + "." + string.Join(".", fields.Skip(2)) + "@" + fields[1];
                if (Drivers.ValidSymbol(Protocol, reference)) references.Add(reference);
            }
        }
        return references.Distinct().OrderBy(reference => reference, StringComparer.Ordinal).ToArray();
    }

    private static string[] ReadDirectory(IntPtr list, int error)
    {
        var names = new System.Collections.Generic.List<string>();
        try
        {
            if (error != 0 || list == IntPtr.Zero) throw new IOException($"IEC 61850 model directory error {error}.");
            for (var next = Native.LinkedList_getNext(list); next != IntPtr.Zero; next = Native.LinkedList_getNext(next))
            {
                var data = Marshal.PtrToStringAnsi(Native.LinkedList_getData(next));
                if (!string.IsNullOrEmpty(data)) names.Add(data);
            }
            return names.ToArray();
        }
        finally { if (list != IntPtr.Zero) Native.LinkedList_destroy(list); }
    }

    public override void Dispose()
    {
        if (connection == IntPtr.Zero) return;
        var handle = connection;
        connection = IntPtr.Zero;
        Native.IedConnection_destroy(handle);
    }

    private static partial class Native
    {
        private const string Library = "iec61850.dll";
        private const CallingConvention Call = CallingConvention.Cdecl;
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr IedConnection_create();
        [DllImport(Library, CallingConvention = Call)] internal static extern int IedConnection_getState(IntPtr connection);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_destroy(IntPtr self);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_setConnectTimeout(IntPtr self, uint ms);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_setRequestTimeout(IntPtr self, uint ms);
        [DllImport(Library, CallingConvention = Call)] internal static extern void IedConnection_connect(IntPtr self, out int error, string address, int port);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr IedConnection_readObject(IntPtr self, out int error, string reference, int constraint);
        [DllImport(Library, CallingConvention = Call)] internal static extern int MmsValue_getType(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool MmsValue_getBoolean(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern long MmsValue_toInt64(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern uint MmsValue_toUint32(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern double MmsValue_toDouble(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr MmsValue_toString(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern void MmsValue_delete(IntPtr value);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr IedConnection_getLogicalDeviceList(IntPtr self, out int error);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr IedConnection_getLogicalDeviceVariables(IntPtr self, out int error, string device);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr LinkedList_getNext(IntPtr self);
        [DllImport(Library, CallingConvention = Call)] internal static extern IntPtr LinkedList_getData(IntPtr self);
        [DllImport(Library, CallingConvention = Call)] internal static extern void LinkedList_destroy(IntPtr self);
    }
#else
    public override object Read(byte unit, TagConfiguration tag) => throw new NotSupportedException(UnavailableMessage);
    public override void Dispose() { }
    internal string[] Discover() => throw new NotSupportedException(UnavailableMessage);
    internal bool ReportConnected => false;
    internal object ConvertReport(TagConfiguration tag, object value) => throw new NotSupportedException(UnavailableMessage);
#endif
}
