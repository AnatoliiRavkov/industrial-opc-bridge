using S7.Net;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ModbusOpcServer;

public enum S7Area { DB, I, Q, M }

internal sealed class SiemensDriver : IDeviceDriver
{
    private readonly Plc plc;
    private readonly DeviceConfiguration configuration;
    private int timeout = 1000;

    private readonly DeviceDiagnostics diagnostics;
    internal SiemensDriver(DeviceConfiguration config, DeviceDiagnostics diagnostics)
    {
        configuration = config;
        this.diagnostics = diagnostics;
        plc = new Plc((CpuType)System.Enum.Parse(typeof(CpuType), config.Cpu),
            config.Endpoint, config.Port, config.Rack, config.Slot)
        {
            ReadTimeout = 1000,
            WriteTimeout = 1000,
        };
    }

    public void SetTimeout(int milliseconds)
    {
        timeout = milliseconds;
        plc.ReadTimeout = milliseconds;
        plc.WriteTimeout = milliseconds;
    }

    private T Exchange<T>(Func<CancellationToken, Task<T>> action)
    {
        using var timer = new CancellationTokenSource(timeout);
        try
        {
            if (!plc.IsConnected) plc.OpenAsync(timer.Token).GetAwaiter().GetResult();
            return action(timer.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException error) when (timer.IsCancellationRequested)
        {
            throw new TimeoutException("Siemens S7 operation timed out.", error);
        }
    }

    public object Read(byte unit, TagConfiguration tag)
    {
        var type = TagCodec.Resolve(configuration, tag);
        var bytes = ReadBlock(tag, tag.Address, TagCodec.WireBytes(type, tag.StringLength, true));
        if (type == TagDataType.Boolean) return (bytes[0] & (1 << tag.S7Bit)) != 0;
        return TagCodec.Decode(type, tag, bytes, true);
    }

    internal byte[] ReadBlock(TagConfiguration tag, int start, int size)
    {
        var (area, db) = AddressArea(tag);
        try
        {
            return Exchange(async token =>
            {
                var bytes = new byte[size];
                var limit = Math.Max(1, plc.MaxPDUSize - 18);
                for (var offset = 0; offset < size;)
                {
                    var count = Math.Min(limit, size - offset);
                    diagnostics.S7Request(plc.MaxPDUSize,count,offset!=0);
                    var chunk = await plc.ReadBytesAsync(area, db, start + offset, count, token).ConfigureAwait(false);
                    if (chunk == null || chunk.Length != count)
                        throw new System.IO.IOException($"S7 {area} DB{db} [{start + offset}] — {chunk?.Length ?? 0}/{count} bytes");
                    Buffer.BlockCopy(chunk, 0, bytes, offset, chunk.Length);
                    offset += count;
                }
                return bytes;
            });
        }
        catch (Exception error) when (error.Message.StartsWith("Received error from PLC:", StringComparison.Ordinal))
        {
            throw new NetworkReadException(error.Message);
        }
    }

    public void Write(byte unit, TagConfiguration tag, object value)
    {
        if (tag.S7Area == S7Area.I) throw new InvalidOperationException("Siemens input area is read-only.");
        var (area, db) = AddressArea(tag);
        Exchange(async token =>
        {
            if (tag.S7Bit >= 0)
                await plc.WriteBitAsync(area, db, tag.Address, tag.S7Bit, (bool)value, token).ConfigureAwait(false);
            else
            {
                var bytes = TagCodec.Encode(TagCodec.Resolve(configuration, tag), tag, value, true);
                await plc.WriteBytesAsync(area, db, tag.Address, bytes, token).ConfigureAwait(false);
            }
            return true;
        });
    }

    private static (DataType area, int db) AddressArea(TagConfiguration tag) => tag.S7Area switch
    {
        S7Area.DB => (DataType.DataBlock, tag.DataBlock),
        S7Area.I => (DataType.Input, 0),
        S7Area.Q => (DataType.Output, 0),
        S7Area.M => (DataType.Memory, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(tag.S7Area)),
    };

    public void Dispose() => plc.Close();
}
