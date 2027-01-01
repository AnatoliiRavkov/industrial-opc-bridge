using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace ModbusOpcServer;

internal static class TagCsv
{
    private static readonly string[] Columns =
        { "Name", "Function", "DataBlock", "Address", "DataType", "StringLength", "SwapBytes", "ReverseWords", "Writable" };

    internal static void Export(string path, IEnumerable<TagConfiguration> tags, bool fins = false, bool mc = false,
        bool s7 = false, bool iec = false, bool dlms = false, string mode = "")
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        var areaColumn = fins ? "FinsArea" : mc ? "McArea" : s7 ? "S7Area" : mode == Iec61850Driver.Protocol ? "MmsFromReport" : null;
        writer.WriteLine(string.Join(";", areaColumn == null ? Columns : Columns.Concat(new[] { areaColumn })) +
            ";ScanMs;Gain;Offset;EngineeringUnit;Deadband;VerifyWrite;ScanGroup;ReadGap");
        foreach (var tag in tags)
        {
            var name = NeedsEscape(tag.Name) ? "'" + tag.Name : tag.Name;
            var row = string.Join(";", new[]
            {
                Quote(name), Number(tag.Function), Number(tag.DataBlock),
                Drivers.UsesSymbol(mode) ? Quote(tag.Symbol) : dlms ? tag.DlmsObis : fins ? FinsAddress(tag) : mc ? McAddress(tag) : s7 ? S7Address(tag) : Number(iec ? tag.IecIoa : tag.Address), tag.DataType.ToString(),
                Number(tag.StringLength), tag.SwapBytes ? "1" : "0", tag.ReverseWords ? "1" : "0", tag.Writable ? "1" : "0",
            });
            var wire = fins ? $"{row};{tag.FinsArea}" : mc ? $"{row};{tag.McArea}" : s7 ? $"{row};{tag.S7Area}" :
                mode == Iec61850Driver.Protocol ? $"{row};{(tag.MmsFromReport ? 1 : 0)}" : row;
            var unit = tag.EngineeringUnit ?? "";
            var group = tag.ScanGroup ?? "";
            writer.WriteLine(string.Join(";", wire, Number(tag.ScanMs), TagCodec.Display(tag.Gain), TagCodec.Display(tag.Offset),
                Quote(NeedsEscape(unit) ? "'" + unit : unit), TagCodec.Display(tag.Deadband), tag.VerifyWrite ? "1" : "0",
                Quote(NeedsEscape(group) ? "'" + group : group), Number(tag.ReadGap)));
        }
    }

    internal static TagConfiguration[] Import(string path, bool s7, bool fins = false, bool mc = false,
        bool mbus = false, bool iec = false, bool dlms = false, ICollection<string> issues = null, string mode = "")
    {
        string header;
        using (var reader = new StreamReader(path, Encoding.UTF8, true))
        {
            do { header = reader.ReadLine(); }
            while (header != null && string.IsNullOrWhiteSpace(header));
        }
        if (header == null) throw new FormatException(UiLanguage.T("CSV пуст.", "The CSV file is empty."));
        using var parser = new TextFieldParser(path, Encoding.UTF8, true)
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false,
        };
        parser.SetDelimiters(header.IndexOf(';') >= 0 ? ";" : ",");
        string[] headings;
        try { headings = parser.ReadFields(); }
        catch (MalformedLineException error) { throw new FormatException(UiLanguage.T("Некорректный заголовок CSV.", "Invalid CSV header."), error); }
        if (headings == null) throw new FormatException(UiLanguage.T("CSV пуст.", "The CSV file is empty."));
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < headings.Length; index++)
        {
            var column = headings[index].Trim();
            if (columns.ContainsKey(column)) throw new FormatException(UiLanguage.T($"Столбец {column} указан дважды.", $"Column {column} appears twice."));
            columns.Add(column, index);
        }
        var protocolColumn = fins ? "FinsArea" : mc ? "McArea" : s7
            ? (columns.ContainsKey("S7Area") ? "S7Area" : "DataBlock") : "Function";
        foreach (var required in dlms ? new[] { "Name", "Address", "Function", "DataBlock" } :
            mbus || iec || Drivers.UsesSymbol(mode) ? new[] { "Name", "Address" } : new[] { "Name", "Address", protocolColumn })
            if (!columns.ContainsKey(required)) throw new FormatException(UiLanguage.T($"В CSV отсутствует столбец {required}.", $"The CSV file is missing column {required}."));

        var tags = new List<TagConfiguration>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!parser.EndOfData)
        {
            var line = parser.LineNumber;
            try
            {
                var fields = parser.ReadFields();
                if (fields.Length != headings.Length)
                    throw new FormatException(UiLanguage.T("Количество полей отличается от заголовка.", "The number of fields differs from the header."));
                string Field(string name, string fallback = "") =>
                    columns.TryGetValue(name, out var index) ? fields[index].Trim() : fallback;
                var name = Field("Name");
                if (name.StartsWith("'", StringComparison.Ordinal) && NeedsEscape(name.Substring(1))) name = name.Substring(1);
                ushort area = 3;
                FinsArea finsArea = FinsArea.DM;
                McArea mcArea = McArea.D;
                var s7Area = S7Area.DB;
                if (s7 && columns.ContainsKey("S7Area"))
                {
                    var value = Field("S7Area", "DB");
                    if (value != "" && (!Enum.TryParse(value, true, out s7Area) ||
                        !string.Equals(s7Area.ToString(), value, StringComparison.OrdinalIgnoreCase)))
                        throw new FormatException(UiLanguage.T("Область S7 должна быть DB, I, Q или M.", "S7 area must be DB, I, Q or M."));
                }
                int ioa = 0, bit = -1;
                ushort address = 0;
                ushort dlmsClass = 0;
                byte dlmsAttribute = 0;
                if (dlms)
                {
                    if (!DlmsDriver.TryObject(Field("DataBlock") + "/" + Field("Function"), out dlmsClass, out dlmsAttribute))
                        throw new FormatException(UiLanguage.T("Проверь класс и номер атрибута DLMS.", "Check the DLMS class and attribute number."));
                }
                else if (!Drivers.UsesSymbol(mode) && ((!mbus && !iec && (fins ? !TryFinsArea(Field(protocolColumn), out finsArea)
                    : mc ? !TryMcArea(Field(protocolColumn), out mcArea)
                    : s7 ? s7Area == S7Area.DB && (!ushort.TryParse(Field("DataBlock"), NumberStyles.None,
                        CultureInfo.InvariantCulture, out area) || area == 0)
                    : !ushort.TryParse(Field(protocolColumn), NumberStyles.None, CultureInfo.InvariantCulture, out area) || area == 0 || !s7 && area > 4))
                    || (iec ? !TryIecAddress(Field("Address"), out ioa)
                        : !TryAddress(Field("Address"), fins ? 15 : s7 ? 7 : -1, out address, out bit, mc ? mcArea : (McArea?)null))))
                    throw new FormatException(UiLanguage.T($"Некорректный адрес или {protocolColumn}.", $"Invalid address or {protocolColumn}."));
                var type = TagDataType.Auto;
                var enteredType = Field("DataType");
                if (enteredType.Length != 0 &&
                    (!Enum.TryParse(enteredType, true, out type) || !Enum.IsDefined(typeof(TagDataType), type)))
                    throw new FormatException(UiLanguage.T($"Неизвестный тип данных: {enteredType}.", $"Unknown data type: {enteredType}."));
                var length = 16;
                var enteredLength = Field("StringLength");
                if (enteredLength.Length != 0 &&
                    !int.TryParse(enteredLength, NumberStyles.None, CultureInfo.InvariantCulture, out length))
                    throw new FormatException(UiLanguage.T("Некорректная длина String.", "Invalid string length."));
                double Scalar(string key, double fallback)
                {
                    var text = Field(key);
                    if (text == "") return fallback;
                    if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                        || !TagProcessing.Finite(n)) throw new FormatException(key);
                    return n;
                }
                var unit = Field("EngineeringUnit");
                if (unit.StartsWith("'", StringComparison.Ordinal) && NeedsEscape(unit.Substring(1))) unit=unit.Substring(1);
                if (!int.TryParse(Field("ScanMs", "0") == "" ? "0" : Field("ScanMs", "0"), out var ms)) throw new FormatException("ScanMs");
                var group = Field("ScanGroup");
                if (group.StartsWith("'", StringComparison.Ordinal) && NeedsEscape(group.Substring(1))) group=group.Substring(1);
                if (!int.TryParse(Field("ReadGap") == "" ? "0" : Field("ReadGap"), out var gap)) throw new FormatException("ReadGap");
                var tag = new TagConfiguration
                {
                    ScanGroup=group, ReadGap=gap,
                    ScanMs=ms, Gain=Scalar("Gain",1), Offset=Scalar("Offset",0), EngineeringUnit=unit,
                    Deadband=Scalar("Deadband",0), VerifyWrite=Boolean(Field("VerifyWrite")),
                    Name = name, Function = dlms ? dlmsAttribute : s7 ? (byte)3 : (byte)area,
                    DataBlock = dlms ? dlmsClass : s7 ? s7Area == S7Area.DB ? area : (ushort)0 : (ushort)1,
                    DlmsObis = dlms ? Field("Address") : "",
                    Symbol = Drivers.UsesSymbol(mode) ? Field("Address") : "",
                    MmsFromReport = mode == Iec61850Driver.Protocol && Boolean(Field("MmsFromReport")),
                    S7Area = s7Area, S7Bit = s7 ? bit : -1,
                    FinsArea = finsArea, FinsBit = fins ? bit : -1,
                    McArea = mcArea,
                    Address = address, IecIoa = ioa, DataType = type, StringLength = length,
                    SwapBytes = Boolean(Field("SwapBytes")), ReverseWords = Boolean(Field("ReverseWords")),
                    Writable = Boolean(Field("Writable")),
                };
                Validate(tag, s7, names, fins, mc, mbus, iec, dlms, mode);
                var driver = mode != "" ? mode : s7 ? "S7" : fins ? "FINS/UDP" : mc ? McDriver.Protocol
                    : mbus ? MbusDriver.Protocol : iec ? Iec104Driver.Protocol : dlms ? DlmsDriver.Protocol : "TCP";
                TagProcessing.Validate(new DeviceConfiguration { Mode=driver },tag);
                tags.Add(tag);
            }
            catch (Exception error) when (error is FormatException || error is MalformedLineException)
            {
                if (error is MalformedLineException) line = parser.ErrorLineNumber;
                var message = UiLanguage.T($"Строка {line}: {error.Message}", $"Row {line}: {error.Message}");
                if (issues == null) throw new FormatException(message, error);
                issues.Add(message);
            }
        }
        if (tags.Count == 0 && (issues == null || issues.Count == 0))
            throw new FormatException(UiLanguage.T("В CSV нет тегов.", "The CSV file contains no tags."));
        PollBlock.ValidateGroups(tags);
        return tags.ToArray();
    }

    internal static bool TryFinsArea(string value, out FinsArea area) =>
        Enum.TryParse(value, true, out area) && string.Equals(area.ToString(), value, StringComparison.OrdinalIgnoreCase);

    internal static bool TryMcArea(string value, out McArea area) =>
        Enum.TryParse(value, true, out area) && string.Equals(area.ToString(), value, StringComparison.OrdinalIgnoreCase);

    internal static string McAddress(TagConfiguration tag) => McDriver.UsesHexadecimalAddress(tag.McArea)
        ? "0x" + tag.Address.ToString("X", CultureInfo.InvariantCulture)
        : Number(tag.Address);

    internal static string FinsAddress(TagConfiguration tag) => tag.FinsBit < 0
        ? Number(tag.Address)
        : Number(tag.Address) + "." + tag.FinsBit.ToString("00", CultureInfo.InvariantCulture);

    internal static string S7Address(TagConfiguration tag) => tag.S7Bit < 0
        ? Number(tag.Address) : $"{Number(tag.Address)}.{Number(tag.S7Bit)}";

    internal static bool TryAddress(string value, int maxBit, out ushort address, out int bit, McArea? mc = null)
    {
        bit = -1;
        if (mc.HasValue && McDriver.UsesHexadecimalAddress(mc.Value))
        {
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value.Substring(2);
            return ushort.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
        }
        var separator = maxBit >= 0 ? value.IndexOf('.') : -1;
        if (separator < 0) return ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out address);
        return ushort.TryParse(value.Substring(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out address)
            && int.TryParse(value.Substring(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out bit)
            && bit <= maxBit;
    }

    internal static bool TryIecAddress(string text, out int address) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out address) && address <= 0xFFFFFF;

    internal static void Validate(TagConfiguration tag, bool s7, HashSet<string> names, bool fins = false, bool mc = false,
        bool mbus = false, bool iec = false, bool dlms = false, string mode = "")
    {
        if (string.IsNullOrWhiteSpace(tag.Name) || !names.Add(tag.Name))
            throw new FormatException(UiLanguage.T("Имя тега должно быть непустым и уникальным.", "Tag names must be nonempty and unique."));
        if (Drivers.UsesSymbol(mode))
        {
            if (!Drivers.ValidSymbol(mode, tag.Symbol) || tag.Writable || tag.SwapBytes || tag.ReverseWords ||
                (mode == AdsDriver.Protocol || mode == SiemensUaDriver.Protocol) && tag.DataType == TagDataType.Auto ||
                tag.DataType == TagDataType.String && (tag.StringLength < 1 || tag.StringLength > 246))
                throw new FormatException(UiLanguage.T("Проверь адрес и тип тега. Для ADS укажи точный тип переменной.", "Check the tag address and type. ADS requires the exact variable type."));
            return;
        }
        if (mbus)
        {
            if (tag.Writable || tag.DataType is not (TagDataType.Auto or TagDataType.Float64) || tag.SwapBytes || tag.ReverseWords)
                throw new FormatException(UiLanguage.T("Запись M-Bus доступна для чтения как Auto или Float64 без перестановки байтов.",
                    "An M-Bus record is read-only and uses Auto or Float64 with no byte swapping."));
            return;
        }
        if (iec)
        {
            if (tag.IecIoa < 0 || tag.IecIoa > 0xFFFFFF ||
                tag.Writable || tag.DataType is not (TagDataType.Auto or TagDataType.Float64 or TagDataType.Boolean) || tag.SwapBytes || tag.ReverseWords)
                throw new FormatException(UiLanguage.T("IEC-104: укажи номер сигнала от 0 до 16777215 и тип Auto, Float64 или Boolean. Запись недоступна.",
                    "IEC-104: enter a signal number from 0 to 16777215 and select Auto, Float64 or Boolean. Signals are read-only."));
            return;
        }
        if (dlms)
        {
            if (!DlmsDriver.TryObis(tag.DlmsObis, out _) || tag.DataBlock == 0 || tag.Function is 0 or > 127 ||
                tag.Writable || tag.DataType is not (TagDataType.Auto or TagDataType.Float64 or TagDataType.Boolean or TagDataType.String) ||
                tag.SwapBytes || tag.ReverseWords)
                throw new FormatException(UiLanguage.T("Проверь OBIS, класс объекта и атрибут DLMS. Допустимы Auto, Float64, Boolean и String; запись отключена.",
                    "Check the DLMS OBIS code, class and attribute. Auto, Float64, Boolean and String are supported. Tags are read-only."));
            return;
        }
        if (fins && !Enum.IsDefined(typeof(FinsArea), tag.FinsArea))
            throw new FormatException(UiLanguage.T("Укажи область FINS — DM, CIO, WR или HR.", "Select FINS area DM, CIO, WR or HR."));
        if (fins && (tag.FinsBit < -1 || tag.FinsBit > 15))
            throw new FormatException(UiLanguage.T("Номер бита слова FINS должен быть от 0 до 15.", "The FINS bit number must be between 0 and 15."));
        if (mc && !Enum.IsDefined(typeof(McArea), tag.McArea))
            throw new FormatException(UiLanguage.T("Укажи область Mitsubishi — D, M, X, Y, B, W или R.", "Select Mitsubishi area D, M, X, Y, B, W or R."));
        if (s7 && (!Enum.IsDefined(typeof(S7Area), tag.S7Area) || tag.S7Bit < -1 || tag.S7Bit > 7))
            throw new FormatException(UiLanguage.T("Область S7 должна быть DB, I, Q или M, номер бита — от 0 до 7.", "S7 area must be DB, I, Q or M, and the bit number must be between 0 and 7."));
        if (!fins && !mc && (s7 ? tag.S7Area == S7Area.DB && tag.DataBlock == 0 : tag.Function < 1 || tag.Function > 4))
            throw new FormatException(s7 ? UiLanguage.T("Укажи номер DB от 1 до 65535.", "Enter a DB number from 1 to 65535.") : UiLanguage.T("Укажи функцию Modbus 1–4.", "Enter Modbus function 1–4."));
        var bits = fins ? tag.FinsBit >= 0 : mc ? McDriver.IsBit(tag.McArea) : s7 ? tag.S7Bit >= 0 : tag.Function <= 2;
        var type = tag.DataType == TagDataType.Auto ? (bits ? TagDataType.Boolean : TagDataType.UInt16) : tag.DataType;
        if (type == TagDataType.UInt8 && !s7)
            throw new FormatException(UiLanguage.T("UInt8 доступен для Siemens S7.", "UInt8 is available for Siemens S7."));
        if ((type == TagDataType.Boolean) != bits)
            throw new FormatException(fins || s7 ? UiLanguage.T("Для битового адреса используй Boolean или Auto, для адреса без номера бита — числовой тип, String или Auto.", "Use Boolean or Auto for bit addresses. For other addresses, use a numeric type, String or Auto.")
                : mc ? UiLanguage.T("Для M, X, Y и B используй Boolean или Auto. Для D, W и R — числовой тип, String или Auto.", "Use Boolean or Auto for M, X, Y and B. For D, W and R, use a numeric type, String or Auto.")
                : UiLanguage.T("Boolean используется только для битовых областей Modbus.", "Boolean is only available for Modbus bit areas."));
        if (type == TagDataType.String)
        {
            if (tag.StringLength < 1 || tag.StringLength > 246)
                throw new FormatException(UiLanguage.T("Длина String должна быть от 1 до 246 байт.", "String length must be between 1 and 246 bytes."));
            if (s7 && (tag.SwapBytes || tag.ReverseWords))
                throw new FormatException(UiLanguage.T("S7 STRING использует стандартный порядок байтов.", "S7 STRING uses the standard byte order."));
            if (s7 && tag.S7Area != S7Area.DB)
                throw new FormatException(UiLanguage.T("S7 STRING поддерживается в области DB.", "S7 STRING is supported in the DB area."));
        }
        if (tag.Writable && !s7 && !fins && !mc && tag.Function != 1 && tag.Function != 3)
            throw new FormatException(UiLanguage.T($"Функция {tag.Function} поддерживает только чтение.", $"Function {tag.Function} is read-only."));
        if (mc && tag.Writable && tag.McArea == McArea.X)
            throw new FormatException(UiLanguage.T("Входы Mitsubishi X доступны только для чтения. Сними флажок записи.", "Mitsubishi X inputs are read-only. Clear the write checkbox."));
        if (s7 && tag.Writable && tag.S7Area == S7Area.I)
            throw new FormatException(UiLanguage.T("Входы Siemens I доступны только для чтения. Сними флажок записи.", "Siemens I inputs are read-only. Clear the write checkbox."));
        var size = TagCodec.WireBytes(type, tag.StringLength, s7);
        if (tag.Address + (s7 || bits ? size : size / 2) > 65536)
            throw new FormatException(UiLanguage.T("Значение выходит за границу адресов.", "The value extends beyond the address range."));
    }

    private static bool Boolean(string value)
    {
        if (value == "" || value == "0") return false;
        if (value == "1") return true;
        if (bool.TryParse(value, out var result)) return result;
        throw new FormatException(UiLanguage.T($"Ожидалось 0/1 или True/False, получено {value}.", $"Expected 0/1 or True/False, received {value}."));
    }

    private static bool NeedsEscape(string value) => value.Length > 0 && "='+-@\t\r\n".Contains(value[0]);
    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
