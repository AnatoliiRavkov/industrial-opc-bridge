using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace ModbusOpcServer;

internal sealed class DemoDevices : IDisposable
{
    internal const string Password = "demo";
    private readonly TcpListener iec = new(IPAddress.Loopback, 0);
    private readonly TcpListener dlms = new(IPAddress.Loopback, 0);
    private readonly HashSet<TcpClient> clients = new();
    private bool disposed;
    private volatile bool offline;
    internal volatile bool DenyReading;

    internal DemoDevices()
    {
        try { iec.Start(); dlms.Start(); }
        catch { iec.Stop(); dlms.Stop(); throw; }
        _ = Accept(iec, ServeIec);
        _ = Accept(dlms, ServeDlms);
    }

    internal bool Offline
    {
        get => offline;
        set
        {
            lock (clients)
            {
                offline = value;
                if (value) foreach (var client in clients) client.Dispose();
            }
        }
    }

    internal GatewayProject Project()
    {
        var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        return new GatewayProject
        {
            UaPort = port,
            Devices = new[]
            {
                new DeviceConfiguration { Name = "Demo_IEC104", Mode = Iec104Driver.Protocol,
                    Port = ((IPEndPoint)iec.LocalEndpoint).Port, Tags = new[] {
                        new TagConfiguration { Name = "Switch", IecIoa = 1, DataType = TagDataType.Boolean },
                        new TagConfiguration { Name = "Voltage", IecIoa = 2, DataType = TagDataType.Float64 },
                    } },
                new DeviceConfiguration { Name = "Demo_DLMS", Mode = DlmsDriver.Protocol,
                    Port = ((IPEndPoint)dlms.LocalEndpoint).Port, DlmsScaleValues = true, Tags = new[] {
                        new TagConfiguration { Name = "Energy", DlmsObis = "1.0.1.8.0.255", DataBlock = 3, Function = 2, DataType = TagDataType.Float64 },
                    } },
            },
        };
    }

    private async Task Accept(TcpListener listener, Action<NetworkStream> serve)
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { return; }
            lock (clients)
            {
                if (disposed || offline) { client.Dispose(); continue; }
                clients.Add(client);
            }
            _ = Task.Run(() =>
            {
                try { client.NoDelay = true; serve(client.GetStream()); }
                catch (Exception error) when (error is IOException or SocketException or InvalidOperationException) { }
                finally
                {
                    client.Dispose();
                    lock (clients) clients.Remove(client);
                }
            });
        }
    }

    private static byte[] Read(Stream stream, int length)
    {
        var bytes = new byte[length];
        for (var offset = 0; offset < length;)
        {
            var count = stream.Read(bytes, offset, length - offset);
            if (count == 0) throw new EndOfStreamException();
            offset += count;
        }
        return bytes;
    }

    private static void Write(Stream stream, byte[] bytes) => stream.Write(bytes, 0, bytes.Length);

    private static void ServeIec(NetworkStream stream)
    {
        int sent = 0;
        void Send(params byte[] data) => Write(stream, new byte[] { 0x68, (byte)data.Length }.Concat(data).ToArray());
        while (true)
        {
            var header = Read(stream, 2);
            if (header[0] != 0x68 || header[1] < 4) return;
            var request = Read(stream, header[1]);
            if (request[0] == 0x07) { Send(0x0B, 0, 0, 0); continue; }
            if (request[0] == 0x43) { Send(0x83, 0, 0, 0); continue; }
            if ((request[0] & 1) != 0 || request.Length != 14 || request[4] is not (100 or 101)) continue;
            var ack = ((request[0] | request[1] << 8) + 2) & 0xFFFF;
            void Asdu(byte type, byte cause, byte[] data)
            {
                var sequence = sent++ << 1;
                Send(new[] { (byte)sequence, (byte)(sequence >> 8), (byte)ack, (byte)(ack >> 8),
                    type, (byte)1, cause, (byte)0, request[8], request[9] }.Concat(data).ToArray());
            }
            var qualifier = new byte[] { 0, 0, 0, request[13] };
            Asdu(request[4], 7, qualifier);
            if (request[4] == 100)
            {
                Asdu(1, 20, new byte[] { 1, 0, 0, 1 });
                Asdu(13, 20, new byte[] { 2, 0, 0 }.Concat(BitConverter.GetBytes(230.5f)).Concat(new byte[] { 0 }).ToArray());
            }
            else Asdu(15, 37, new byte[] { 3, 0, 0, 42, 0, 0, 0, 0 });
            Asdu(request[4], 10, qualifier);
        }
    }

    private void ServeDlms(NetworkStream stream)
    {
        bool connected = false;
        byte[] pending = null;
        byte invoke = 0;
        byte[] Capture(byte classId, byte[] obis) => new byte[] { 2, 4, 18, 0, classId, 9, 6 }.Concat(obis)
            .Concat(new byte[] { 15, 2, 18, 0, 0 }).ToArray();
        byte[] Object(byte classId, byte[] obis) => new byte[] { 2, 4, 18, 0, classId, 17, 0, 9, 6 }.Concat(obis)
            .Concat(new byte[] { 2, 2, 1, 1, 2, 3, 15, 2, 22, DenyReading ? (byte)0 : (byte)1, 0, 1, 0 }).ToArray();
        var energy = new byte[] { 1, 0, 1, 8, 0, 255 };
        var profile = new byte[] { 1, 0, 99, 1, 0, 255 };
        var clock = Capture(8, new byte[] { 0, 0, 1, 0, 0, 255 });
        while (true)
        {
            var header = Read(stream, 8);
            var size = header[6] * 256 + header[7];
            if (header[0] != 0 || header[1] != 1 || size is < 1 or > 1024) return;
            var request = Read(stream, size);
            byte[] reply;
            if (request[0] == 0x60)
            {
                var auth = new byte[] { 0xAC, 6, 0x80, 4, 100, 101, 109, 111 };
                connected = request.Length == 31 || (request.Length > 30 && request.Skip(26).Take(auth.Length).SequenceEqual(auth));
                reply = new byte[] { 0x61, 5, 0xA2, 3, 2, 1, connected ? (byte)0 : (byte)1 };
            }
            else if (connected && pending != null && request.SequenceEqual(new byte[] { 0xC0, 2, invoke, 0, 0, 0, 1 }))
            {
                var length = pending.Length < 128 ? new[] { (byte)pending.Length } : new byte[] { 0x81, (byte)pending.Length };
                reply = new byte[] { 0xC4, 2, invoke, 1, 0, 0, 0, 2, 0 }.Concat(length).Concat(pending).ToArray();
                pending = null;
            }
            else if (connected && request.Length >= 13 && request[0] == 0xC0 && request[1] == 1)
            {
                var obis = string.Join(".", request.Skip(5).Take(6));
                var code = request[3] * 256 + request[4];
                var attr = request[11];
                byte[] result = (code, obis, attr) switch
                {
                    (15, "0.0.40.0.0.255", 2) => new byte[] { 0, 1, 2 }.Concat(Object(3, energy)).Concat(Object(7, profile)).ToArray(),
                    (3, "1.0.1.8.0.255", 2) => DenyReading ? new byte[] { 1, 3 } : new byte[] { 0, 6, 0, 0, 0x30, 0x39 },
                    (3, "1.0.1.8.0.255", 3) => new byte[] { 0, 2, 2, 15, 0xFF, 22, 30 },
                    (7, "1.0.99.1.0.255", 3) => new byte[] { 0, 1, 2 }.Concat(clock).Concat(Capture(3, energy)).ToArray(),
                    (7, "1.0.99.1.0.255", 2) when DenyReading => new byte[] { 1, 3 },
                    (7, "1.0.99.1.0.255", 2) when request.Length == 64 && request[12] == 1 &&
                        request.Skip(13).Take(21).SequenceEqual(new byte[] { 1, 2, 4 }.Concat(clock)) =>
                        ArchiveRows(request),
                    _ => new byte[] { 1, 4 },
                };
                reply = new byte[] { 0xC4, 1, request[2] }.Concat(result).ToArray();
                if (code == 7 && attr == 2 && result[0] == 0 && result.Length > 8)
                {
                    invoke = request[2];
                    pending = result.Skip(8).ToArray();
                    reply = new byte[] { 0xC4, 2, invoke, 0, 0, 0, 0, 1, 0, 7 }
                        .Concat(result.Skip(1).Take(7)).ToArray();
                }
            }
            else return;
            Write(stream, new byte[] { 0, 1, header[4], header[5], header[2], header[3], 0, (byte)reply.Length }.Concat(reply).ToArray());
        }
    }

    private static byte[] ArchiveRows(byte[] request)
    {
        DateTime ReadDate(int index) => new(request[index + 2] * 256 + request[index + 3],
            request[index + 4], request[index + 5], request[index + 7], request[index + 8], request[index + 9]);
        var from = ReadDate(34);
        var until = ReadDate(48);
        var day = DateTime.Today;
        var days = Enumerable.Range(0, 7).Select(index => day.AddDays(index - 6)).Where(date => date >= from && date <= until).ToArray();
        return new byte[] { 0, 1, (byte)days.Length }.Concat(days.SelectMany((date, index) =>
            new byte[] { 2, 2 }.Concat(DlmsDriver.RangeTime(date)).Concat(new byte[] { 6, 0, 0, 0x30, (byte)(0x30 + index) }))).ToArray();
    }

    public void Dispose()
    {
        lock (clients)
        {
            disposed = true;
            iec.Stop();
            dlms.Stop();
            foreach (var client in clients) client.Dispose();
        }
    }
}
