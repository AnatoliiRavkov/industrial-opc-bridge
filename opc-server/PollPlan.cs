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
    internal int ExtraAddresses { get; private set; }
    internal string SplitReason { get; private set; } = "";

    internal static void ValidateGroups(IEnumerable<TagConfiguration> tags)
    {
        foreach (var group in tags.Where(t => !string.IsNullOrEmpty(t.ScanGroup))
            .GroupBy(t => t.ScanGroup, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            if (group.Any(t => t.ScanMs != first.ScanMs || t.ReadGap != first.ReadGap))
                throw new FormatException(UiLanguage.T($"Группа «{first.ScanGroup}» содержит разные периоды или промежутки.",
                    $"Group “{first.ScanGroup}” has conflicting periods or read gaps."));
        }
    }

    internal static TagConfiguration[] Assign(DeviceConfiguration device, IEnumerable<int> indices,
        string name, int period, int gap)
    {
        name = (name ?? "").Trim();
        var chosen = new HashSet<int>(indices);
        if (chosen.Count == 0 || chosen.Any(i => i < 0 || i >= device.Tags.Length))
            throw new FormatException(UiLanguage.T("Выделите теги.", "Select tags."));
        var draft = device.Tags.Select(t => t.Copy()).ToArray();
        foreach (var i in chosen)
        {
            var tag = draft[i];
            tag.ScanGroup = name;
            tag.ScanMs = period;
            tag.ReadGap = gap;
            TagProcessing.Validate(device, tag);
        }
        ValidateGroups(draft);
        return draft;
    }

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
            return (Group: (tag.ScanGroup ?? "").ToUpperInvariant(), Period: TagProcessing.Period(device, tag),
                Area: s7 ? (byte)tag.S7Area : fins ? (byte)tag.FinsArea : mc ? (byte)tag.McArea : tag.Function,
                Db: s7 && tag.S7Area == S7Area.DB ? tag.DataBlock : (ushort)0);
        }))
        {
            var members = new List<int>();
            var gap = (s7 || Drivers.IsModbus(device.Mode)) && area.Key.Group.Length != 0
                ? device.Tags[area.First()].ReadGap : 0;
            var extra = 0;
            var reason = UiLanguage.T("Начало области / группы", "Area / group start");
            int start = 0, end = 0;
            var limit = s7 ? 222 : !fins && !mc && area.Key.Area <= 2 ? 2000 : 125;
            void Emit()
            {
                if (members.Count == 0) return;
                blocks.Add(new PollBlock(area.Key.Area, (ushort)start, (ushort)(end - start), members.ToArray(), members.Count == 1)
                    { ExtraAddresses = extra, SplitReason = reason });
                members.Clear();
                extra = 0;
            }

            foreach (var index in area.OrderBy(index => device.Tags[index].Address))
            {
                var tag = device.Tags[index];
                var type = TagCodec.Resolve(device, tag);
                var words = type == TagDataType.Boolean ? 1 : TagCodec.WireBytes(type, tag.StringLength, s7) / (s7 ? 1 : 2);
                var nextEnd = tag.Address + words;
                var distance = tag.Address - end;
                if (members.Count > 0 && (distance > gap || Math.Max(end, nextEnd) - start > limit))
                {
                    Emit();
                    reason = distance > gap ? UiLanguage.T($"Промежуток {distance} > {gap}", $"Gap {distance} > {gap}")
                        : UiLanguage.T($"Лимит блока {limit}", $"Block limit {limit}");
                }
                if (members.Count == 0)
                {
                    start = tag.Address;
                    end = nextEnd;
                }
                else
                {
                    extra += Math.Max(0, distance);
                    end = Math.Max(end, nextEnd);
                }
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
