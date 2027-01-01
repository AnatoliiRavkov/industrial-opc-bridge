using System.Linq;
using System;
using System.Globalization;
using System.Text;
using Opc.Ua;

namespace ModbusOpcServer;

public enum TagDataType { Auto, Boolean, Int16, UInt16, Int32, UInt32, Int64, UInt64, Float32, Float64, String, UInt8 }

internal static class TagCodec
{
    internal static TagDataType Resolve(DeviceConfiguration device, TagConfiguration tag) =>
        tag.DataType == TagDataType.Auto
            ? (device.Mode is MbusDriver.Protocol or Iec104Driver.Protocol or DlmsDriver.Protocol or BacnetIpDriver.Protocol or Iec61850Driver.Protocol or LogixDriver.Protocol ? TagDataType.Float64
                : Drivers.IsBit(device, tag) ? TagDataType.Boolean : TagDataType.UInt16)
            : tag.DataType;

    internal static BuiltInType UaType(TagDataType type) => type switch
    {
        TagDataType.Boolean => BuiltInType.Boolean,
        TagDataType.UInt8 => BuiltInType.Byte,
        TagDataType.Int16 => BuiltInType.Int16,
        TagDataType.UInt16 => BuiltInType.UInt16,
        TagDataType.Int32 => BuiltInType.Int32,
        TagDataType.UInt32 => BuiltInType.UInt32,
        TagDataType.Int64 => BuiltInType.Int64,
        TagDataType.UInt64 => BuiltInType.UInt64,
        TagDataType.Float32 => BuiltInType.Float,
        TagDataType.Float64 => BuiltInType.Double,
        TagDataType.String => BuiltInType.String,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    internal static NodeId UaDataType(TagDataType type) => new((uint)UaType(type));

    internal static Variant ToVariant(object value) => value switch
    {
        bool number => Variant.From(number),
        byte number => Variant.From(number),
        short number => Variant.From(number),
        ushort number => Variant.From(number),
        int number => Variant.From(number),
        uint number => Variant.From(number),
        long number => Variant.From(number),
        ulong number => Variant.From(number),
        float number => Variant.From(number),
        double number => Variant.From(number),
        string text => Variant.From(text),
        _ => throw new ArgumentException("Unsupported tag value.", nameof(value)),
    };

    internal static object FromVariant(TagDataType type, Variant value) => type switch
    {
        TagDataType.Boolean => value.GetBoolean(),
        TagDataType.UInt8 => value.GetByte(),
        TagDataType.Int16 => value.GetInt16(),
        TagDataType.UInt16 => value.GetUInt16(),
        TagDataType.Int32 => value.GetInt32(),
        TagDataType.UInt32 => value.GetUInt32(),
        TagDataType.Int64 => value.GetInt64(),
        TagDataType.UInt64 => value.GetUInt64(),
        TagDataType.Float32 => value.GetFloat(),
        TagDataType.Float64 => value.GetDouble(),
        TagDataType.String => value.GetString(),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    internal static int WireBytes(TagDataType type, int length, bool s7) => type switch
    {
        TagDataType.Boolean or TagDataType.UInt8 => 1,
        TagDataType.Int16 or TagDataType.UInt16 => 2,
        TagDataType.Int32 or TagDataType.UInt32 or TagDataType.Float32 => 4,
        TagDataType.Int64 or TagDataType.UInt64 or TagDataType.Float64 => 8,
        TagDataType.String => s7 ? length + 2 : (length + 1) & ~1,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    internal static bool TryParse(TagDataType type, string input, out object value)
    {
        var number = input.Trim();
        var culture = CultureInfo.InvariantCulture;
        const NumberStyles integer = NumberStyles.Integer;
        const NumberStyles real = NumberStyles.Float;
        value = type switch
        {
            TagDataType.String => input,
            TagDataType.Boolean when bool.TryParse(number, out var bit) => bit,
            TagDataType.Boolean when number == "0" || number == "1" => number == "1",
            TagDataType.UInt8 when byte.TryParse(number, integer, culture, out var small) => small,
            TagDataType.Int16 when short.TryParse(number, integer, culture, out var signed) => signed,
            TagDataType.UInt16 when ushort.TryParse(number, integer, culture, out var unsigned) => unsigned,
            TagDataType.Int32 when int.TryParse(number, integer, culture, out var signed) => signed,
            TagDataType.UInt32 when uint.TryParse(number, integer, culture, out var unsigned) => unsigned,
            TagDataType.Int64 when long.TryParse(number, integer, culture, out var signed) => signed,
            TagDataType.UInt64 when ulong.TryParse(number, integer, culture, out var unsigned) => unsigned,
            TagDataType.Float32 when float.TryParse(number.Replace(',', '.'), real, culture, out var single) => single,
            TagDataType.Float64 when double.TryParse(number.Replace(',', '.'), real, culture, out var wide) => wide,
            _ => null,
        };
        return value != null;
    }

    internal static string Display(object value) => value is float single ? single.ToString("R", CultureInfo.InvariantCulture)
        : value is double wide ? wide.ToString("R", CultureInfo.InvariantCulture)
        : Convert.ToString(value, CultureInfo.InvariantCulture);

    private static void Transform(byte[] bytes, TagConfiguration tag)
    {
        if (bytes.Length < 2) return;
        if (tag.ReverseWords)
        {
            for (int left = 0, right = bytes.Length - 2; left < right; left += 2, right -= 2)
            {
                (bytes[left], bytes[right]) = (bytes[right], bytes[left]);
                (bytes[left + 1], bytes[right + 1]) = (bytes[right + 1], bytes[left + 1]);
            }
        }
        if (tag.SwapBytes)
        {
            for (var index = 0; index < bytes.Length; index += 2)
                (bytes[index], bytes[index + 1]) = (bytes[index + 1], bytes[index]);
        }
    }

    internal static object Decode(TagDataType type, TagConfiguration tag, byte[] bytes, bool s7)
    {
        if (type == TagDataType.String && s7)
        {
            if (bytes[1] > bytes[0] || bytes[1] > tag.StringLength)
                throw new System.IO.IOException("Invalid S7 STRING header or length.");
            return Encoding.ASCII.GetString(bytes, 2, bytes[1]);
        }
        Transform(bytes, tag);
        if (type == TagDataType.String)
        {
            var count = Array.IndexOf(bytes, (byte)0, 0, tag.StringLength);
            return Encoding.UTF8.GetString(bytes, 0, count < 0 ? tag.StringLength : count);
        }
        ulong raw = 0;
        foreach (var item in bytes) raw = (raw << 8) | item;
        return type switch
        {
            TagDataType.Int16 => (object)(short)raw,
            TagDataType.UInt8 => (byte)raw,
            TagDataType.UInt16 => (ushort)raw,
            TagDataType.Int32 => (int)raw,
            TagDataType.UInt32 => (uint)raw,
            TagDataType.Int64 => (long)raw,
            TagDataType.UInt64 => raw,
            TagDataType.Float32 => BitConverter.ToSingle(BitConverter.GetBytes((uint)raw), 0),
            TagDataType.Float64 => BitConverter.Int64BitsToDouble((long)raw),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    internal static byte[] Encode(TagDataType type, TagConfiguration tag, object value, bool s7)
    {
        var bytes = new byte[WireBytes(type, tag.StringLength, s7)];
        if (type == TagDataType.String)
        {
            var text = (string)value;
            var encoding = s7 ? Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                : new UTF8Encoding(false, true);
            if (text == null || text.IndexOf('\0') >= 0 || encoding.GetByteCount(text) > tag.StringLength)
                throw new ArgumentException(UiLanguage.T("Строка превышает заданный размер или содержит NUL.", "The string exceeds the configured length or contains a NUL character."));
            var offset = s7 ? 2 : 0;
            var count = encoding.GetBytes(text, 0, text.Length, bytes, offset);
            if (s7)
            {
                bytes[0] = (byte)tag.StringLength;
                bytes[1] = (byte)count;
                return bytes;
            }
        }
        else
        {
            ulong raw = type switch
            {
                TagDataType.Int16 => (ushort)(short)value,
                TagDataType.UInt8 => (byte)value,
                TagDataType.UInt16 => (ushort)value,
                TagDataType.Int32 => (uint)(int)value,
                TagDataType.UInt32 => (uint)value,
                TagDataType.Int64 => (ulong)(long)value,
                TagDataType.UInt64 => (ulong)value,
                TagDataType.Float32 => BitConverter.ToUInt32(BitConverter.GetBytes((float)value), 0),
                TagDataType.Float64 => (ulong)BitConverter.DoubleToInt64Bits((double)value),
                _ => throw new ArgumentOutOfRangeException(nameof(type)),
            };
            for (var index = bytes.Length - 1; index >= 0; index--)
            {
                bytes[index] = (byte)raw;
                raw >>= 8;
            }
        }
        Transform(bytes, tag);
        return bytes;
    }
}

internal static class TagProcessing
{
    internal static bool Timed(DeviceConfiguration d, TagConfiguration t) =>
        d.Mode != MbusDriver.Protocol && d.Mode != Iec104Driver.Protocol &&
        !(d.Mode == SiemensUaDriver.Protocol && d.SiemensUaSubscribe) &&
        !(d.Mode == Iec61850Driver.Protocol && t.MmsFromReport);

    internal static int Period(DeviceConfiguration d, TagConfiguration t) =>
        t.ScanMs > 0 && Timed(d,t) ? t.ScanMs : d.Interval;

    internal static bool Scaled(TagConfiguration t) => t.Gain != 1 || t.Offset != 0;
    internal static bool Finite(double n) => !double.IsNaN(n) && !double.IsInfinity(n);
    internal static TagDataType Output(DeviceConfiguration d, TagConfiguration t) =>
        Scaled(t) ? TagDataType.Float64 : TagCodec.Resolve(d,t);

    internal static void Validate(DeviceConfiguration d, TagConfiguration t)
    {
        void Reject(string ru, string en) => throw new FormatException(t.Name + " — " + UiLanguage.T(ru,en));
        if (t.ScanMs != 0 && (t.ScanMs < 10 || t.ScanMs > 3600000 || !Timed(d,t)))
            Reject("Укажите 0 для периода устройства или 10–3600000 мс для циклического чтения.",
                "Use 0 for device timing or 10–3600000 ms for a polled tag.");
        var group = t.ScanGroup ?? "";
        if (group.Length > 60 || group != group.Trim() || group.Any(char.IsControl) || group.Length > 0 && !Timed(d,t))
            Reject("Проверьте имя группы и режим опроса.", "Check the group name and polling mode.");
        if (t.ReadGap < 0 || t.ReadGap > 32 || t.ReadGap > 0 &&
            (group.Length == 0 || !(Drivers.IsModbus(d.Mode) || d.Mode == "S7")))
            Reject("Промежуток 0–32 доступен для групп Modbus и S7.", "Gaps of 0–32 are available for Modbus and S7 groups.");
        if (!Finite(t.Gain) || t.Gain == 0 || !Finite(t.Offset) || !Finite(t.Deadband) || t.Deadband < 0)
            Reject("Проверьте коэффициент, смещение и Deadband. Коэффициент не может быть нулевым.",
                "Check gain, offset and deadband. Gain cannot be zero.");
        if (TagCodec.Resolve(d,t) is TagDataType.Boolean or TagDataType.String &&
            (Scaled(t) || t.Deadband != 0 || !string.IsNullOrEmpty(t.EngineeringUnit)))
            Reject("Для Boolean и String недоступны масштаб, единицы и Deadband.",
                "Scaling, units and deadband require a numeric tag.");
        if (t.VerifyWrite && (!t.Writable || !Drivers.CanWrite(d,t)))
            Reject("Для проверки записи разрешите запись тега.", "Write verification requires a writable tag.");
        if ((t.EngineeringUnit?.Length ?? 0)>32 || (t.EngineeringUnit ?? "").Any(char.IsControl))
            Reject("Единица измерения должна содержать до 32 печатных символов.", "Unit must contain up to 32 printable characters.");
    }

    internal static object Engineering(TagConfiguration t, object raw) =>
        raw == null || !Scaled(t) ? raw : Convert.ToDouble(raw) * t.Gain + t.Offset;

    internal static object ToRaw(DeviceConfiguration d, TagConfiguration t, object value)
    {
        if (!Scaled(t)) return value;
        var raw = (Convert.ToDouble(value) - t.Offset) / t.Gain;
        if (!Finite(raw)) throw new ArgumentOutOfRangeException(nameof(value));
        var type = TagCodec.Resolve(d,t);
        if (type == TagDataType.Float64) return raw;
        if (type == TagDataType.Float32 && Math.Abs(raw) <= float.MaxValue) return (float)raw;
        if (type == TagDataType.Float32 || Math.Abs(raw) > 9007199254740991d ||
            Math.Abs(raw - Math.Round(raw)) > 1e-7 ||
            !TagCodec.TryParse(type, Math.Round(raw).ToString("0", System.Globalization.CultureInfo.InvariantCulture), out var parsed))
            throw new ArgumentOutOfRangeException(nameof(value), UiLanguage.T("Значение не представимо в исходном типе.", "Value cannot be represented by the raw type."));
        return parsed;
    }

    internal static bool Suppress(object previous, object current, double band)
    {
        if (previous == null || current == null || band <= 0) return false;
        if (previous is long or ulong)
            return (double)Math.Abs(Convert.ToDecimal(previous)-Convert.ToDecimal(current)) < band;
        return Math.Abs(Convert.ToDouble(previous)-Convert.ToDouble(current)) < band;
    }

    internal static void Copy(TagConfiguration from, TagConfiguration to)
    {
        to.ScanGroup=from.ScanGroup ?? "";
        to.ReadGap=from.ReadGap;
        to.ScanMs=from.ScanMs;
        to.Gain=from.Gain;
        to.Offset=from.Offset;
        to.Deadband=from.Deadband;
        to.EngineeringUnit=from.EngineeringUnit ?? "";
        to.VerifyWrite=from.VerifyWrite;
    }
}
