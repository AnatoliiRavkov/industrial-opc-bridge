using System;
using System.Collections.Generic;
using System.Linq;

namespace ModbusOpcServer;

internal sealed class PollBlock
{
    internal byte Function { get; }
    internal ushort Start { get; }
    internal ushort Quantity { get; }
    internal int[] Tags { get; }
    internal bool ReadSeparately { get; set; }

    private PollBlock(byte function, ushort start, ushort quantity, int[] tags, bool individually = false)
    {
        Function = function;
        Start = start;
        Quantity = quantity;
        Tags = tags;
        ReadSeparately = individually;
    }

    internal static PollBlock[] Build(DeviceConfiguration device)
    {
        if (device.Mode == MbusDriver.Protocol)
            return new[] { new PollBlock(0, 0, 0, Enumerable.Range(0, device.Tags.Length).ToArray()) };
        if (device.Mode == DlmsDriver.Protocol || Drivers.UsesSymbol(device.Mode))
            return device.Tags.Select((tag, index) => new PollBlock(tag.Function, tag.Address, 1, new[] { index }, true)).ToArray();

        var s7 = device.Mode == "S7";
        var fins = device.Mode == "FINS/UDP";
        var mc = device.Mode == McDriver.Protocol;
        var blocks = new List<PollBlock>();
        foreach (var area in Enumerable.Range(0, device.Tags.Length).GroupBy(index =>
        {
            var tag = device.Tags[index];
            return (Period: TagProcessing.Period(device, tag), Area: s7 ? (byte)tag.S7Area : fins ? (byte)tag.FinsArea : mc ? (byte)tag.McArea : tag.Function,
                Db: s7 && tag.S7Area == S7Area.DB ? tag.DataBlock : (ushort)0);
        }))
        {
            var members = new List<int>();
            int start = 0, end = 0;
            var limit = s7 ? 222 : !fins && !mc && area.Key.Area <= 2 ? 2000 : 125;
            void Emit()
            {
                if (members.Count == 0) return;
                blocks.Add(new PollBlock(area.Key.Area, (ushort)start, (ushort)(end - start), members.ToArray(), members.Count == 1));
                members.Clear();
            }

            foreach (var index in area.OrderBy(index => device.Tags[index].Address))
            {
                var tag = device.Tags[index];
                var type = TagCodec.Resolve(device, tag);
                var words = type == TagDataType.Boolean ? 1 : TagCodec.WireBytes(type, tag.StringLength, s7) / (s7 ? 1 : 2);
                var nextEnd = tag.Address + words;
                if (members.Count > 0 && (tag.Address > end || Math.Max(end, nextEnd) - start > limit))
                    Emit();
                if (members.Count == 0)
                {
                    start = tag.Address;
                    end = nextEnd;
                }
                else end = Math.Max(end, nextEnd);
                members.Add(index);
            }
            Emit();
        }
        return blocks.ToArray();
    }

    internal object Decode(DeviceConfiguration device, TagConfiguration tag, byte[] bytes)
    {
        if (device.Mode == MbusDriver.Protocol) return MbusDriver.Decode(bytes, tag.Address, device.MbusScaleValues);
        var index = tag.Address - Start;
        var type = TagCodec.Resolve(device, tag);
        if (device.Mode == "S7")
        {
            if (type == TagDataType.Boolean) return (bytes[index] & (1 << tag.S7Bit)) != 0;
            var data = new byte[TagCodec.WireBytes(type, tag.StringLength, true)];
            Buffer.BlockCopy(bytes, index, data, 0, data.Length);
            return TagCodec.Decode(type, tag, data, true);
        }
        if (type == TagDataType.Boolean)
        {
            if (device.Mode == "FINS/UDP")
            {
                var word = bytes[index * 2] << 8 | bytes[index * 2 + 1];
                return (word & (1 << tag.FinsBit)) != 0;
            }
            return (bytes[index / 8] & (1 << (index % 8))) != 0;
        }
        var tagBytes = new byte[TagCodec.WireBytes(type, tag.StringLength, false)];
        Buffer.BlockCopy(bytes, index * 2, tagBytes, 0, tagBytes.Length);
        return TagCodec.Decode(type, tag, tagBytes, false);
    }
}
