using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace ModbusOpcServer;

internal sealed class LogixDriver : NetworkScalarDriver
{
    internal const string Protocol = "EtherNet/IP";
    private static readonly Regex SymbolPart = new(@"^(?:Program:)?[A-Za-z_][A-Za-z0-9_]*(?:\[[0-9]+(?:,[0-9]+){0,2}\])?$", RegexOptions.CultureInvariant);
    private TcpClient client;
    private uint session;
    private ulong context;

    internal LogixDriver(DeviceConfiguration device) : base(device) { }

    internal static bool ValidAddress(string address)
    {
        var parts = address.Split('.');
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (!SymbolPart.IsMatch(part) || index > 0 && part.StartsWith("Program:", StringComparison.Ordinal) ||
                part.StartsWith("Program:", StringComparison.Ordinal) && parts.Length == 1) return false;
            var bracket = part.IndexOf('[');
            if (bracket >= 0)
                foreach (var subscript in part.Substring(bracket + 1, part.Length - bracket - 2).Split(','))
                    if (!uint.TryParse(subscript, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return false;
        }
        return true;
    }

    private static byte[] BuildRead(string address)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((byte)0x4C);
        writer.Write((byte)0);
        foreach (var part in address.Split('.'))
        {
            var bracket = part.IndexOf('[');
            var symbol = Encoding.ASCII.GetBytes(bracket < 0 ? part : part.Substring(0, bracket));
            writer.Write((byte)0x91);
            writer.Write((byte)symbol.Length);
            writer.Write(symbol);
            if ((symbol.Length & 1) != 0) writer.Write((byte)0);
            if (bracket < 0) continue;
            foreach (var subscript in part.Substring(bracket + 1, part.Length - bracket - 2).Split(','))
            {
                var index = uint.Parse(subscript, CultureInfo.InvariantCulture);
                if (index <= byte.MaxValue) { writer.Write((byte)0x28); writer.Write((byte)index); }
                else if (index <= ushort.MaxValue) { writer.Write((ushort)0x29); writer.Write((ushort)index); }
                else { writer.Write((ushort)0x2A); writer.Write(index); }
            }
        }
        if (buffer.Length > 512) throw new FormatException("The Logix symbol path is too long.");
        writer.Write((ushort)1);
        var request = buffer.ToArray();
        request[1] = (byte)((request.Length - 4) / 2);
        return request;
    }

    public override object Read(byte unit, TagConfiguration tag)
    {
        if (!ValidAddress(tag.Symbol)) throw new FormatException("Logix tag example: Speed, Program:MainProgram.Speed or Values[2].");
        return DecodeTag(tag, SendCip(BuildRead(tag.Symbol)));
    }

    internal TagConfiguration[] Discover()
    {
        var tags = new System.Collections.Generic.List<TagConfiguration>();
        var programs = new System.Collections.Generic.List<string>();
        Browse(null, tags, programs);
        foreach (var program in programs) Browse(program, tags, null);
        return tags.ToArray();
    }

    private void Browse(string program, System.Collections.Generic.List<TagConfiguration> tags,
        System.Collections.Generic.List<string> programs)
    {
        uint instance = 0;
        for (var page = 0; page < 512; page++)
        {
            using var request = new MemoryStream();
            using var writer = new BinaryWriter(request);
            var scope = program == null ? Array.Empty<byte>() : Encoding.ASCII.GetBytes(program);
            var scopeLength = scope.Length == 0 ? 0 : 2 + scope.Length + (scope.Length & 1);
            writer.Write((byte)0x55);
            writer.Write((byte)(4 + scopeLength / 2));
            if (scopeLength != 0)
            {
                writer.Write((byte)0x91);
                writer.Write((byte)scope.Length);
                writer.Write(scope);
                if ((scope.Length & 1) != 0) writer.Write((byte)0);
            }
            writer.Write(new byte[] { 0x20, 0x6B, 0x26, 0 });
            writer.Write(instance);
            writer.Write(new byte[] { 2, 0, 1, 0, 2, 0 });
            var response = SendCip(request.ToArray());
            var offset = response.Length > 0 && response[0] == 0xD2 ? CipHeader(response, 0, 0xD2, "Symbol", out _) : 0;
            offset = CipHeader(response, offset, 0xD5, "Symbol", out var status, true);
            var initial = instance;
            while (offset < response.Length)
            {
                if (response.Length - offset < 8) throw new IOException("Truncated Logix symbol entry.");
                var id = BitConverter.ToUInt32(response, offset);
                var length = BitConverter.ToUInt16(response, offset + 4);
                if (length > response.Length - offset - 8 || id < instance)
                    throw new IOException("Invalid Logix symbol entry.");
                instance = id == uint.MaxValue ? id : id + 1;
                var name = Encoding.ASCII.GetString(response, offset + 6, length);
                var symbolType = BitConverter.ToUInt16(response, offset + 6 + length);
                offset += 8 + length;
                if (programs != null && name.StartsWith("Program:", StringComparison.Ordinal) &&
                    Drivers.ValidSymbol(Protocol, name + ".Tag"))
                {
                    if (!programs.Contains(name)) programs.Add(name);
                    continue;
                }
                if (program != null) name = program + "." + name;
                if ((symbolType & 0xF000) != 0 || !Drivers.ValidSymbol(Protocol, name)) continue;
                var type = (symbolType & 255) switch
                {
                    0xC1 => TagDataType.Boolean, 0xC2 or 0xC3 => TagDataType.Int16, 0xC4 => TagDataType.Int32,
                    0xC5 => TagDataType.Int64, 0xC6 => TagDataType.UInt8, 0xC7 => TagDataType.UInt16,
                    0xC8 => TagDataType.UInt32, 0xC9 => TagDataType.UInt64, 0xCA => TagDataType.Float32,
                    0xCB => TagDataType.Float64, _ => TagDataType.Auto,
                };
                if (type != TagDataType.Auto) tags.Add(new TagConfiguration { Symbol = name, DataType = type });
            }
            if (status == 0) return;
            if (instance == initial || instance == uint.MaxValue) throw new IOException("Logix symbol enumeration did not advance.");
        }
        throw new IOException("Logix symbol enumeration exceeded 512 pages.");
    }

    private byte[] SendCip(byte[] request)
    {
        if (client == null)
        {
            client = new TcpClient { NoDelay = true };
            if (!client.ConnectAsync(Device.Endpoint, Device.Port).Wait(Timeout))
                throw new TimeoutException("EtherNet/IP TCP connection timed out.");
            client.ReceiveTimeout = client.SendTimeout = Timeout;
            var registered = Exchange(0x65, new byte[] { 1, 0, 0, 0 });
            if (session == 0 || registered.Length != 4 || BitConverter.ToUInt32(registered, 0) != 1)
                throw new IOException("Invalid EtherNet/IP RegisterSession response.");
        }
        client.ReceiveTimeout = client.SendTimeout = Timeout;
        if (Device.LogixSlot >= 0)
        {
            using var route = new MemoryStream();
            using var writer = new BinaryWriter(route);
            writer.Write(new byte[] { 0x52, 2, 0x20, 6, 0x24, 1, 0x0A, 0x0E });
            writer.Write((ushort)request.Length);
            writer.Write(request);
            if ((request.Length & 1) != 0) writer.Write((byte)0);
            writer.Write(new byte[] { 1, 0, 1, (byte)Device.LogixSlot });
            request = route.ToArray();
        }
        var cpf = new byte[16 + request.Length];
        cpf[6] = 2;
        cpf[12] = 0xB2;
        cpf[14] = (byte)request.Length;
        cpf[15] = (byte)(request.Length >> 8);
        Buffer.BlockCopy(request, 0, cpf, 16, request.Length);
        var response = Exchange(0x6F, cpf);
        using var reader = new BinaryReader(new MemoryStream(response));
        if (response.Length < 16 || reader.ReadUInt32() != 0) throw new IOException("Invalid EtherNet/IP CPF response.");
        reader.ReadUInt16();
        var items = reader.ReadUInt16();
        for (var item = 0; item < items; item++)
        {
            var type = reader.ReadUInt16();
            var length = reader.ReadUInt16();
            var data = reader.ReadBytes(length);
            if (data.Length != length) throw new IOException("Truncated EtherNet/IP item.");
            if (type == 0xB2) return data;
        }
        throw new IOException("EtherNet/IP reply did not contain a CIP message.");
    }

    private static int CipHeader(byte[] data, int offset, byte expected, string name, out byte status, bool partial = false)
    {
            if (data.Length - offset < 4 || data[offset] != expected) throw new IOException("Unexpected CIP service response.");
            status = data[offset + 2];
            var end = offset + 4 + data[offset + 3] * 2;
            if (end > data.Length) throw new IOException("Truncated CIP status.");
            if (status != 0 && !(partial && status == 6))
            {
                var extended = data[offset + 3] == 0 ? "" : $" / 0x{BitConverter.ToUInt16(data, offset + 4):X4}";
                throw new NetworkReadException($"CIP {name}: status 0x{status:X2}{extended}.");
            }
            return end;
    }

    private object DecodeTag(TagConfiguration tag, byte[] data)
    {
        var start = data.Length > 0 && data[0] == 0xD2 ? CipHeader(data, 0, 0xD2, tag.Symbol, out _) : 0;
        start = CipHeader(data, start, 0xCC, tag.Symbol, out _);
        if (data.Length - start < 2) throw new IOException("Missing CIP tag type.");
        var type = data[start];
        start += 2;
        var size = type switch { 0xC1 or 0xC2 or 0xC6 => 1, 0xC3 or 0xC7 => 2, 0xC4 or 0xC8 or 0xCA => 4, 0xC5 or 0xC9 or 0xCB => 8, _ => 0 };
        if (size == 0 || data.Length - start != size)
            throw new NetworkReadException($"CIP type 0x{type:X2} or its size is not supported for scalar reads.");
        object value = type switch
        {
            0xC1 => (object)(data[start] != 0), 0xC2 => (sbyte)data[start], 0xC6 => data[start],
            0xC3 => BitConverter.ToInt16(data, start), 0xC7 => BitConverter.ToUInt16(data, start),
            0xC4 => BitConverter.ToInt32(data, start), 0xC8 => BitConverter.ToUInt32(data, start),
            0xC5 => BitConverter.ToInt64(data, start), 0xC9 => BitConverter.ToUInt64(data, start),
            0xCA => BitConverter.ToSingle(data, start), _ => BitConverter.ToDouble(data, start),
        };
        return ConvertValue(tag, value);
    }

    private byte[] Exchange(ushort command, byte[] payload)
    {
        var stream = client.GetStream();
        var id = ++context;
        using var frame = new MemoryStream();
        using var writer = new BinaryWriter(frame);
        writer.Write(command); writer.Write((ushort)payload.Length); writer.Write(session);
        writer.Write(0u); writer.Write(id); writer.Write(0u); writer.Write(payload);
        var bytes = frame.ToArray();
        stream.Write(bytes, 0, bytes.Length);
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        var receivedCommand = reader.ReadUInt16();
        var length = reader.ReadUInt16();
        var receivedSession = reader.ReadUInt32();
        var status = reader.ReadUInt32();
        var receivedContext = reader.ReadUInt64();
        var options = reader.ReadUInt32();
        if (receivedCommand != command || receivedContext != id || options != 0 || command != 0x65 && receivedSession != session)
            throw new IOException("Unexpected EtherNet/IP encapsulation response.");
        if (status != 0) throw new IOException($"EtherNet/IP encapsulation error 0x{status:X8}.");
        var response = reader.ReadBytes(length);
        if (response.Length != length) throw new EndOfStreamException("Incomplete EtherNet/IP response.");
        if (command == 0x65) session = receivedSession;
        return response;
    }

    public override void Dispose() => client?.Dispose();
}
