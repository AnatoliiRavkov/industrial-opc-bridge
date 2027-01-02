using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace ModbusOpcServer;

internal static class TiaDbImport
{
    internal static (TagConfiguration[] tags, int skipped, string[] errors, string[] details) ImportFiles(string[] files, string table)
    {
        var tags = new List<TagConfiguration>();
        var errors = new List<string>();
        var details = new List<string>();
        var blocks = new HashSet<ushort>();
        var skipped = 0;
        foreach (var file in files)
        {
            try
            {
                var result = Import(file, table);
                var db = result.tags[0].DataBlock;
                if (!blocks.Add(db))
                    throw new FormatException(UiLanguage.T($"DB{db} уже загружен из другого файла.", $"DB{db} was already loaded from another file."));
                tags.AddRange(result.tags);
                skipped += result.skipped; details.AddRange(result.details.Select(detail => Path.GetFileName(file) + " · " + detail));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or XmlException)
            {
                errors.Add($"{Path.GetFileName(file)} · {error.GetBaseException().Message}");
            }
        }
        return (tags.ToArray(), skipped, errors.ToArray(), details.ToArray());
    }

    internal static (TagConfiguration[] tags, int skipped, string[] details) Import(string file, string table)
    {
        using var reader = XmlReader.Create(file, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024,
        });
        var document = XDocument.Load(reader);
        var blocks = document.Descendants().Where(node => node.Name.LocalName == "SW.Blocks.GlobalDB").Take(2).ToArray();
        if (blocks.Length != 1)
            throw new FormatException(UiLanguage.T("Выберите XML с одним глобальным DB TIA Portal.",
                "Select a TIA Portal XML export with one global DB."));
        var attributes = Child(blocks[0], "AttributeList");
        if (string.Equals(Child(attributes, "MemoryLayout")?.Value.Trim(), "Optimized", StringComparison.OrdinalIgnoreCase))
            throw NoFixedOffsets();
        if (!ushort.TryParse(Child(attributes, "Number")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var db) || db == 0)
            throw new FormatException(UiLanguage.T("В XML отсутствует корректный номер DB.", "The XML has no valid DB number."));
        var sections = Child(Child(attributes, "Interface"), "Sections");
        var members = Children(sections, "Section").Where(section => string.Equals((string)section.Attribute("Name"), "Static", StringComparison.OrdinalIgnoreCase))
            .SelectMany(section => Children(section, "Member"));
        var tags = new List<TagConfiguration>();
        var details = new List<string>();
        foreach (var member in members) ReadMember(member, "", 0, 0);
        if (tags.Count == 0)
            throw new FormatException(NoFixedOffsets().Message + Environment.NewLine + string.Join(Environment.NewLine, details.Take(8)));
        return (tags.OrderBy(tag => tag.Address).ThenBy(tag => tag.S7Bit).ToArray(), details.Count, details.ToArray());

        void ReadMember(XElement member, string parent, int? parentOffset, int depth)
        {
            var name = ((string)member.Attribute("Name"))?.Trim();
            var fullName = parent.Length == 0 ? name : parent + "." + name;
            void Skip(string reason) => details.Add($"{fullName ?? "?"} · {reason}");
            if (string.IsNullOrEmpty(name) || depth >= 32)
            {
                Skip(UiLanguage.T("Нет имени или структура слишком глубока.", "Missing name or structure nesting is too deep."));
                return;
            }
            var declaration = ((string)member.Attribute("Datatype"))?.Trim() ?? "";
            var array = ArrayType.Match(declaration);
            var offset = ResolveOffset(member, parentOffset);
            if (!array.Success)
            {
                var children = Children(member, "Member").Concat(Children(Child(member, "Sections"), "Section")
                    .SelectMany(section => Children(section, "Member"))).ToArray();
                if (children.Length != 0 && !declaration.StartsWith("Array", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var child in children) ReadMember(child, fullName, offset, depth + 1);
                    return;
                }
            }
            var element = array.Success ? array.Groups[3].Value : declaration;
#if S7TOOLS
            bool wide=element.StartsWith("WSTRING",StringComparison.OrdinalIgnoreCase);
            var text=StringType.Match(wide?element.Substring(1):element);
#else
            var text = StringType.Match(element);
#endif
            int length = 16;
            if (text.Success && (!int.TryParse(text.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out length) || length < 1 || length > 246))
            {
                Skip(UiLanguage.T("Поддерживается STRING[1]–STRING[246].","Supported range is STRING[1]–STRING[246]."));
                return;
            }
            var type = text.Success ? TagDataType.String : ParseType(element);
#if S7TOOLS
            if(text.Success&&wide)type=TagDataType.WSTRING;
#endif
            if (type == TagDataType.Auto)
            {
                Skip(UiLanguage.T($"Тип {declaration} не поддерживается.", $"Unsupported type {declaration}."));
                return;
            }
            if (!offset.HasValue)
            {
                Skip(UiLanguage.T("Смещение отсутствует или неоднозначно.", "Missing or ambiguous offset."));
                return;
            }
            var width = type == TagDataType.Boolean ? 1 : TagCodec.WireBytes(type, length, true) * 8;
            if (!array.Success)
            {
                if (type == TagDataType.String && IntegerAttribute(member, "PaddedSize") is int bits && bits < width)
                {
                    Skip(UiLanguage.T("Поле короче STRING с заголовком.", "Field too small for STRING with header."));
                    return;
                }
                if (!Add(fullName, offset.Value, type, width, length))
                    Skip(UiLanguage.T("Адрес выходит за диапазон или не выровнен.", "Address is out of range or unaligned."));
                return;
            }
            if (!int.TryParse(array.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var first) ||
                !int.TryParse(array.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var last) ||
                first > last || (long)last - first >= 65536)
            {
                Skip(UiLanguage.T("Неподдерживаемые границы массива.", "Unsupported array bounds."));
                return;
            }
            var count = (long)last - first + 1;
            var payload = count * width;
            if (IntegerAttribute(member, "PaddedSize") is not int padded || padded != payload)
            {
                Skip(UiLanguage.T("Размер массива не подтверждает последовательное размещение элементов.",
                    "Array size does not confirm contiguous element layout."));
                return;
            }
            if ((type != TagDataType.Boolean && offset.Value % 8 != 0) || offset.Value + payload > 65536 * 8)
            {
                Skip(UiLanguage.T("Массив выходит за диапазон или не выровнен.", "Array is out of range or unaligned."));
                return;
            }
            for (var index = 0; index < count; index++)
                Add($"{fullName}[{(first + index).ToString(CultureInfo.InvariantCulture)}]", offset.Value + index * width, type, width, length);
        }

        bool Add(string name, int bitOffset, TagDataType type, int width, int length)
        {
            if (bitOffset < 0 || bitOffset + (long)width > 65536 * 8 ||
                (type != TagDataType.Boolean && bitOffset % 8 != 0)) return false;
            tags.Add(new TagConfiguration
            {
                Name = name, Table = table, S7Area = S7Area.DB, DataBlock = db, Address = (ushort)(bitOffset / 8),
                S7Bit = type == TagDataType.Boolean ? bitOffset % 8 : -1, DataType = type, StringLength = length,
            });
            return true;
        }
    }

    private static readonly Regex StringType = new(@"^STRING\s*\[\s*([0-9]+)\s*\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ArrayType = new(@"^ARRAY\s*\[\s*(-?\d+)\s*\.\.\s*(-?\d+)\s*\]\s+OF\s+([A-Z]+|STRING\s*\[\s*[0-9]+\s*\])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static int? IntegerAttribute(XElement member, string name)
    {
        var value = Children(Child(member, "AttributeList"), "IntegerAttribute")
            .FirstOrDefault(attribute => (string)attribute.Attribute("Name") == name)?.Value;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 0
            ? (int?)number : null;
    }

    private static int? ResolveOffset(XElement member, int? parent)
    {
        var explicitAbsolute = IntegerAttribute(member, "AbsoluteOffset");
        if (explicitAbsolute.HasValue) return explicitAbsolute;
        var relative = IntegerAttribute(member, "RelativeOffset");
        if (relative.HasValue && parent.HasValue) return AddOffsets(parent.Value, relative.Value);
        var offset = IntegerAttribute(member, "Offset");
        if (parent == 0) return offset;
        // A child cannot have an absolute offset before the beginning of its containing structure.
        if (parent.HasValue && offset.HasValue && offset.Value < parent.Value)
            return AddOffsets(parent.Value, offset.Value);
        return null;
    }

    private static int? AddOffsets(int parent, int relative)
    {
        var sum = (long)parent + relative;
        return sum < 65536 * 8 ? (int?)sum : null;
    }

    private static FormatException NoFixedOffsets() => new(UiLanguage.T(
        "В XML нет поддерживаемых полей с фиксированными смещениями. Для оптимизированного DB используйте Siemens OPC UA, если переменные опубликованы. Для обычного DB экспортируйте XML через Openness с WithDefaults.",
        "The XML has no supported fields with fixed offsets. For an optimized DB, use Siemens OPC UA if the PLC publishes the variables. For a standard DB, export XML through Openness with WithDefaults."));

    private static XElement Child(XElement parent, string name) => Children(parent, name).FirstOrDefault();
    private static IEnumerable<XElement> Children(XElement parent, string name) =>
        parent?.Elements().Where(node => node.Name.LocalName == name) ?? Enumerable.Empty<XElement>();

    private static TagDataType ParseType(string type) => type?.Trim().ToUpperInvariant() switch
    {
        #if S7TOOLS
        "DATE"=>TagDataType.DATE,"TIME"=>TagDataType.TIME,"DTL"=>TagDataType.DTL,
#endif
        "BOOL" => TagDataType.Boolean,
        "BYTE" or "USINT" => TagDataType.UInt8,
        "INT" => TagDataType.Int16,
        "WORD" or "UINT" => TagDataType.UInt16,
        "DINT" => TagDataType.Int32,
        "DWORD" or "UDINT" => TagDataType.UInt32,
        "LINT" => TagDataType.Int64,
        "LWORD" or "ULINT" => TagDataType.UInt64,
        "REAL" => TagDataType.Float32,
        "LREAL" => TagDataType.Float64,
        _ => TagDataType.Auto,
    };
}
