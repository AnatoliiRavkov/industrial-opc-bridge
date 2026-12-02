using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Text;

namespace ModbusOpcServer;

internal sealed partial class AdsDriver
{
    internal TagConfiguration[] DiscoverSymbols()
    {
        Connect();
        byte[] ReadGroup(int group, int length)
        {
            var payload = new byte[12];
            Buffer.BlockCopy(BitConverter.GetBytes(group), 0, payload, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(length), 0, payload, 8, 4);
            return Exchange(payload, length, 2);
        }
        var info = ReadGroup(0xF00F, 24);
        var size = BitConverter.ToInt32(info, 4);
        if (size == 0) return Array.Empty<TagConfiguration>();
        if (size < 0 || size > 8 * 1024 * 1024) throw new IOException("ADS symbol table exceeds 8 MB.");
        return ParseSymbols(ReadGroup(0xF00B, size));
    }

    internal static TagConfiguration[] ParseSymbols(byte[] bytes)
    {
        var tags = new List<TagConfiguration>();
        for (var offset = 0; offset < bytes.Length;)
        {
            if (bytes.Length - offset < 30) throw new IOException("Truncated ADS symbol entry.");
            var length = BitConverter.ToInt32(bytes, offset);
            var size = BitConverter.ToInt32(bytes, offset + 12);
            var nameLength = BitConverter.ToUInt16(bytes, offset + 24);
            var typeLength = BitConverter.ToUInt16(bytes, offset + 26);
            var commentLength = BitConverter.ToUInt16(bytes, offset + 28);
            if (length < 33 + nameLength + typeLength + commentLength || length > bytes.Length - offset)
                throw new IOException("Invalid ADS symbol entry size.");
            var name = Encoding.UTF8.GetString(bytes, offset + 30, nameLength);
            var typeName = Encoding.ASCII.GetString(bytes, offset + 31 + nameLength, typeLength).ToUpperInvariant();
            var type = typeName switch
            {
                "BOOL" when size == 1 => TagDataType.Boolean, "BYTE" or "USINT" when size == 1 => TagDataType.UInt8,
                "INT" when size == 2 => TagDataType.Int16, "UINT" or "WORD" when size == 2 => TagDataType.UInt16,
                "DINT" when size == 4 => TagDataType.Int32, "UDINT" or "DWORD" when size == 4 => TagDataType.UInt32,
                "LINT" when size == 8 => TagDataType.Int64, "ULINT" or "LWORD" when size == 8 => TagDataType.UInt64,
                "REAL" when size == 4 => TagDataType.Float32, "LREAL" when size == 8 => TagDataType.Float64,
                _ when (typeName == "STRING" || typeName.StartsWith("STRING(", StringComparison.Ordinal)) && size is >= 2 and <= 247 => TagDataType.String,
                _ => TagDataType.Auto,
            };
            if (type != TagDataType.Auto && Drivers.ValidSymbol(Protocol, name))
                tags.Add(new TagConfiguration { Symbol = name, DataType = type, StringLength = type == TagDataType.String ? size - 1 : 16 });
            offset += length;
        }
        return tags.ToArray();
    }
}

internal sealed partial class BacnetIpDriver
{
    internal static (uint Instance, string Address, int Port)[] DiscoverLan(int port) =>
        DiscoverLan(new IPEndPoint(IPAddress.Broadcast, port), new IPEndPoint(IPAddress.Any, port));

    internal static (uint Instance, string Address, int Port)[] DiscoverLan(IPEndPoint destination, IPEndPoint local)
    {
        using var socket = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Client.Bind(local);
        var query = new byte[] { 0x81, 0x0B, 0, 8, 1, 0, 0x10, 8 };
        socket.Send(query, query.Length, destination);
        var found = new HashSet<(uint Instance, string Address, int Port)>();
        var timing = Stopwatch.StartNew();
        while (timing.ElapsedMilliseconds < 2000)
        {
            socket.Client.ReceiveTimeout = Math.Max(1, 2000 - (int)timing.ElapsedMilliseconds);
            var endpoint = new IPEndPoint(IPAddress.Any, 0);
            byte[] packet;
            try { packet = socket.Receive(ref endpoint); }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.TimedOut) { break; }
            if (TryIAm(packet, out var id)) found.Add((id, endpoint.Address.ToString(), endpoint.Port));
        }
        return found.OrderBy(item => item.Instance).ThenBy(item => item.Address).ToArray();
    }

    internal static bool TryIAm(byte[] packet, out uint instance)
    {
        instance = 0;
        if (packet.Length < 13 || packet[0] != 0x81 || packet[1] is not (0x0A or 0x0B) ||
            (packet[2] << 8 | packet[3]) != packet.Length || packet[4] != 1 || packet[5] != 0 ||
            packet[6] != 0x10 || packet[7] != 0 || packet[8] != 0xC4) return false;
        var id = Unsigned(packet, 9, 4);
        instance = id & 0x3FFFFF;
        return id >> 22 == 8;
    }
}
