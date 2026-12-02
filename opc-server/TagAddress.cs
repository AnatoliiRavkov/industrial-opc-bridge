using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ModbusOpcServer;

internal static class TagAddress
{
    private static readonly Regex Modbus = new(@"^%?(MW|IW|M|I|Q)([0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex S7 = new(@"^%?(?:(?:DB([0-9]+)\.)?DB([XBWD])|([IQMEA])([XBWD])?)([0-9]+(?:\.[0-9]+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Suffix = new(@"^(.*?)([0-9]+)$", RegexOptions.CultureInvariant);

    internal static bool Apply(string protocol, string area, ushort db, string input, TagConfiguration tag)
    {
        input = input.Trim().ToUpperInvariant();
        if (protocol == Iec104Driver.Protocol)
        {
            if (!TagCsv.TryIecAddress(input, out var ioa)) return false;
            tag.IecIoa = ioa;
            return true;
        }
        if (protocol == MbusDriver.Protocol)
        {
            if (!TagCsv.TryAddress(input, -1, out var record, out _)) return false;
            tag.Address = record;
            return true;
        }
        if (Drivers.IsModbus(protocol))
        {
            var match = Modbus.Match(input);
            var prefix = match.Success ? match.Groups[1].Value : area;
            tag.Function = prefix switch { "MW" => 3, "IW" => 4, "I" => 2, "M" or "Q" => 1, _ => 0 };
            if (tag.Function == 0 || !TagCsv.TryAddress(match.Success ? match.Groups[2].Value : input, -1, out var offset, out _))
                return false;
            tag.Address = offset;
            return true;
        }
        if (protocol == "S7") return ApplyS7(area, db, input, tag);
        if (protocol == "FINS/UDP")
        {
            if (!TagCsv.TryFinsArea(area, out var memory) || !TagCsv.TryAddress(input, 15, out var offset, out var bit)) return false;
            tag.FinsArea = memory;
            tag.FinsBit = bit;
            tag.Address = offset;
            return true;
        }
        if (!TagCsv.TryMcArea(area, out var mc) || !TagCsv.TryAddress(input, -1, out var address, out _, mc)) return false;
        tag.McArea = mc;
        tag.Address = address;
        return true;
    }

    private static bool ApplyS7(string area, ushort db, string input, TagConfiguration tag)
    {
        var match = S7.Match(input);
        var width = "";
        if (match.Success)
        {
            area = match.Groups[2].Success ? "DB" : match.Groups[3].Value;
            width = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[4].Value;
            input = match.Groups[5].Value;
            if (match.Groups[1].Success && !ushort.TryParse(match.Groups[1].Value, out db)) return false;
        }
        area = area switch { "E" => "I", "A" => "Q", _ => area };
        if (!Enum.TryParse(area, out S7Area memory) || !TagCsv.TryAddress(input, 7, out var offset, out var bit))
            return false;
        if (match.Success && memory != S7Area.DB && width == "" && bit == 0 &&
            tag.DataType is TagDataType.Int64 or TagDataType.UInt64 or TagDataType.Float64)
        {
            tag.S7Area = memory;
            tag.DataBlock = 0;
            tag.S7Bit = -1;
            tag.Address = offset;
            return true;
        }
        if (match.Success && ((width == "X" || width == "") != (bit >= 0))) return false;
        tag.S7Area = memory;
        tag.DataBlock = memory == S7Area.DB ? db : (ushort)0;
        tag.S7Bit = bit;
        tag.Address = offset;
        if (tag.DataType == TagDataType.Auto)
        {
            tag.DataType = width switch { "X" => TagDataType.Boolean, "B" => TagDataType.UInt8,
                "W" => TagDataType.UInt16, "D" => TagDataType.UInt32, _ => TagDataType.Auto };
        }
        var bytes = width switch { "B" => 1, "W" => 2, "D" => 4, _ => 0 };
        return bytes == 0 || TagCodec.WireBytes(tag.DataType, tag.StringLength, true) == bytes;
    }

    internal static string Format(string protocol, TagConfiguration tag)
    {
        if (Drivers.UsesSymbol(protocol)) return tag.Symbol;
        if (Drivers.IsModbus(protocol))
            return ModbusPrefix(tag.Function) + tag.Address.ToString(CultureInfo.InvariantCulture);
        if (protocol == MbusDriver.Protocol) return UiLanguage.T($"Запись {tag.Address}", $"Record {tag.Address}");
        if (protocol == Iec104Driver.Protocol) return $"IOA {tag.IecIoa}";
        if (protocol == DlmsDriver.Protocol) return tag.DlmsObis;
        if (protocol == "FINS/UDP") return $"{tag.FinsArea} {TagCsv.FinsAddress(tag)}";
        if (protocol == McDriver.Protocol) return $"{tag.McArea} {TagCsv.McAddress(tag)}";
        var type = TagCodec.Resolve(new DeviceConfiguration { Mode = protocol }, tag);
        var width = type == TagDataType.Boolean ? "X" : TagCodec.WireBytes(type, tag.StringLength, true) switch
        {
            1 => "B", 2 => "W", 4 => "D", _ => "",
        };
        if (tag.S7Area == S7Area.DB && width.Length != 0)
            return $"DB{tag.DataBlock}.DB{width}{TagCsv.S7Address(tag)}";
        var region = tag.S7Area == S7Area.DB ? $"DB{tag.DataBlock}" : tag.S7Area.ToString();
        return width.Length == 0 ? $"{region} {TagCsv.S7Address(tag)}"
            : $"{region}{(width == "X" ? "" : width)}{TagCsv.S7Address(tag)}";
    }

    internal static string ModbusPrefix(int function) => function switch
    {
        1 => "%M", 2 => "%I", 3 => "%MW", 4 => "%IW", _ => "",
    };

    internal static TagConfiguration[] Extend(string protocol, TagConfiguration seed, int count, HashSet<string> names, int startStep = 1)
    {
        var s7 = protocol == "S7";
        var fins = protocol == "FINS/UDP";
        var mc = protocol == McDriver.Protocol;
        using var series = SeriesNames(seed.Name).GetEnumerator();
        var added = new List<TagConfiguration>(count);
        for (var step = startStep; step < startStep + count; step++)
        {
            var next = seed.Copy();
            if (!Advance(protocol, seed, next, step)) break;
            do { series.MoveNext(); } while (names.Contains(series.Current));
            next.Name = series.Current;
            try { TagCsv.Validate(next, s7, names, fins, mc, protocol == MbusDriver.Protocol, protocol == Iec104Driver.Protocol); }
            catch (FormatException) { break; }
            added.Add(next);
        }
        return added.ToArray();
    }

    internal static IEnumerable<string> SeriesNames(string seed)
    {
        var suffix = Suffix.Match(seed);
        var digits = suffix.Success ? suffix.Groups[2].Value : "";
        var prefix = suffix.Success ? suffix.Groups[1].Value : seed + "_";
        var start = int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? (long)number + 1 : 1;
        for (var next = start; ; next++)
            yield return prefix + next.ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0');
    }

    internal static bool Advance(string protocol, TagConfiguration seed, TagConfiguration target, int step)
    {
        if (protocol == Iec104Driver.Protocol)
        {
            if (seed.IecIoa + step > 0xFFFFFF) return false;
            target.IecIoa = seed.IecIoa + step;
            return true;
        }
        var s7 = protocol == "S7";
        var fins = protocol == "FINS/UDP";
        var type = TagCodec.Resolve(new DeviceConfiguration { Mode = protocol }, seed);
        var bits = type == TagDataType.Boolean;
        var stride = bits || protocol == MbusDriver.Protocol ? 1 : TagCodec.WireBytes(type, seed.StringLength, s7) / (s7 ? 1 : 2);
        var address = seed.Address + stride * step;
        var bit = -1;
        if (bits && (s7 || fins))
        {
            var width = s7 ? 8 : 16;
            var position = (s7 ? seed.S7Bit : seed.FinsBit) + step;
            address = seed.Address + position / width;
            bit = position % width;
        }
        if (address > ushort.MaxValue) return false;
        target.Address = (ushort)address;
        if (s7) target.S7Bit = bit;
        if (fins) target.FinsBit = bit;
        return true;
    }
}
