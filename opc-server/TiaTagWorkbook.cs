using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ModbusOpcServer;

internal static class TiaTagWorkbook
{
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Content = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Custom = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
    private static readonly XNamespace ValueType = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
    private static readonly string[] Headers = { "Name", "Path", "Data Type", "Logical Address", "Comment", "Hmi Visible", "Hmi Accessible", "Hmi Writeable" };
    private static readonly DeviceConfiguration Siemens = new() { Mode = "S7" };

    internal static TagConfiguration[] Import(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var workbook = Read(zip, "xl/workbook.xml");
        var relationships = Read(zip, "xl/_rels/workbook.xml.rels");
        var sheet = workbook.Descendants(Sheet + "sheet").FirstOrDefault(x => (string)x.Attribute("name") == "PLCTags")
            ?? throw new FormatException(UiLanguage.T("В книге нет листа PLCTags.", "The workbook has no PLCTags sheet."));
        string PartPath(string id, string type)
        {
            var relation = relationships.Root.Elements(PackageRel + "Relationship").FirstOrDefault(x =>
                (id == null || (string)x.Attribute("Id") == id) &&
                ((string)x.Attribute("Type") ?? "").EndsWith("/" + type, StringComparison.Ordinal));
            if (relation == null) return null;
            var target = (string)relation.Attribute("Target") ?? "";
            if ((string)relation.Attribute("TargetMode") == "External" ||
                !Uri.TryCreate(new Uri("https://workbook.invalid/xl/workbook.xml"), target, out var uri) ||
                uri.Host != "workbook.invalid" || !uri.AbsolutePath.StartsWith("/xl/", StringComparison.Ordinal))
                throw new FormatException(UiLanguage.T("Некорректная ссылка внутри книги TIA.", "Invalid internal TIA workbook reference."));
            return Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        }
        var stringsPath = PartPath(null, "sharedStrings");
        var strings = stringsPath == null ? Array.Empty<string>() : Read(zip, stringsPath).Root
            .Elements(Sheet + "si").Select(CellText).ToArray();
        var sheetPath = PartPath((string)sheet.Attribute(Rel + "id"), "worksheet")
            ?? throw new FormatException(UiLanguage.T("Не удалось найти данные PLCTags.", "Could not find the PLCTags data."));
        var rows = Read(zip, sheetPath).Root.Element(Sheet + "sheetData")?.Elements(Sheet + "row").ToArray()
            ?? Array.Empty<XElement>();
        string TextOf(XElement cell)
        {
            if (cell == null) return "";
            if ((string)cell.Attribute("t") == "inlineStr") return CellText(cell);
            var value = (string)cell.Element(Sheet + "v") ?? "";
            if ((string)cell.Attribute("t") != "s") return value;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= strings.Length)
                throw new FormatException(UiLanguage.T("Некорректная строка в книге TIA.", "Invalid shared string in the TIA workbook."));
            return strings[index];
        }
        string Column(XElement cell) => new string(((string)cell.Attribute("r") ?? "").TakeWhile(char.IsLetter).ToArray());
        var columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (rows.Length > 0)
            foreach (var cell in rows[0].Elements(Sheet + "c")) columns[TextOf(cell).Trim()] = Column(cell);
        foreach (var required in new[] { "Name", "Data Type", "Logical Address" })
            if (!columns.ContainsKey(required))
                throw new FormatException(UiLanguage.T($"На листе PLCTags отсутствует столбец {required}.", $"PLCTags is missing the {required} column."));

        var result = new List<TagConfiguration>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Skip(1))
        {
            var cells = row.Elements(Sheet + "c").ToDictionary(Column);
            string Get(string header) => columns.TryGetValue(header, out var column) && cells.TryGetValue(column, out var cell) ? TextOf(cell) : "";
            var name = Get("Name").Trim();
            var logical = Get("Logical Address").Trim();
            if (name.Length == 0 || logical.Length == 0 || logical.Equals("<no value>", StringComparison.OrdinalIgnoreCase)) continue;
            var rowNumber = (string)row.Attribute("r") ?? "?";
            var table = Get("Path").Trim().Trim('\\').Trim();
            var tag = new TagConfiguration
            {
                Name = name, Comment = Get("Comment"), Table = table,
                DataType = ParseType(Get("Data Type").Trim()),
            };
            if (tag.DataType == TagDataType.Auto || !TagAddress.Apply("S7", "DB", 0, logical.Replace(" ", ""), tag))
                throw new FormatException(UiLanguage.T($"Строка TIA {rowNumber} ({name}): неподдерживаемый адрес или тип.",
                    $"TIA row {rowNumber} ({name}): unsupported address or data type."));
            TagCsv.Validate(tag, true, names);
            result.Add(tag);
        }
        if (result.Count == 0)
            throw new FormatException(UiLanguage.T("В книге TIA нет адресуемых PLC-тегов.", "The TIA workbook has no addressed PLC tags."));
        return result.ToArray();
    }

    internal static bool CanExport(TagConfiguration tag) => tag.S7Area is S7Area.I or S7Area.Q or S7Area.M
        && FormatType(TagCodec.Resolve(Siemens, tag)) != null;

    internal static void Export(string path, IEnumerable<TagConfiguration> tags)
    {
        var items = tags.ToArray();
        if (items.Length == 0 || items.Any(tag => !CanExport(tag)))
            throw new FormatException(UiLanguage.T("Для таблицы PLC-тегов TIA выбери теги областей I, Q и M.",
                "Select I, Q or M tags for a TIA PLC tag table."));
        string Table(TagConfiguration tag) => string.IsNullOrWhiteSpace(tag.Table) ? "Default tag table" : tag.Table;
        string Address(TagConfiguration tag, TagDataType type) => type is TagDataType.Int64 or TagDataType.UInt64 or TagDataType.Float64
            ? $"%{tag.S7Area}{tag.Address}.0"
            : "%" + TagAddress.Format("S7", tag);
        var rows = items.Select(tag =>
        {
            var type = TagCodec.Resolve(Siemens, tag);
            return new[] { tag.Name, Table(tag), FormatType(type), Address(tag, type), tag.Comment ?? "", "TRUE", "TRUE", "FALSE" };
        });
        var tableRows = items.Select(Table).Distinct(StringComparer.OrdinalIgnoreCase).Select(table => new[] { table, "", "" });
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        Write(zip, "[Content_Types].xml", new XElement(Content + "Types",
            new XElement(Content + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Content + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Override("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
            Override("/xl/worksheets/sheet1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"),
            Override("/xl/worksheets/sheet2.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"),
            Override("/docProps/custom.xml", "application/vnd.openxmlformats-officedocument.custom-properties+xml")));
        Write(zip, "_rels/.rels", new XElement(PackageRel + "Relationships",
            Relationship("rId1", "officeDocument", "xl/workbook.xml"),
            Relationship("rId2", "custom-properties", "docProps/custom.xml")));
        Write(zip, "xl/workbook.xml", new XElement(Sheet + "workbook", new XElement(Sheet + "sheets",
            WorkbookSheet("PLCTags", 1), WorkbookSheet("TagTableProperties", 2))));
        Write(zip, "xl/_rels/workbook.xml.rels", new XElement(PackageRel + "Relationships",
            Relationship("rId1", "worksheet", "worksheets/sheet1.xml"),
            Relationship("rId2", "worksheet", "worksheets/sheet2.xml")));
        Write(zip, "xl/worksheets/sheet1.xml", Worksheet(Headers, rows));
        Write(zip, "xl/worksheets/sheet2.xml", Worksheet(new[] { "Path", "BelongsToUnit", "Accessibility" }, tableRows));
        Write(zip, "docProps/custom.xml", new XElement(Custom + "Properties",
            new XElement(Custom + "property", new XAttribute("fmtid", "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"),
                new XAttribute("pid", 2), new XAttribute("name", "TIA_Version"), new XElement(ValueType + "lpwstr", "1.0"))));
    }

    private static XElement Override(string path, string type) =>
        new(Content + "Override", new XAttribute("PartName", path), new XAttribute("ContentType", type));

    private static XElement Relationship(string id, string type, string target) =>
        new(PackageRel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Rel.NamespaceName + "/" + type),
            new XAttribute("Target", target));

    private static XElement WorkbookSheet(string name, int index) =>
        new(Sheet + "sheet", new XAttribute("name", name), new XAttribute("sheetId", index), new XAttribute(Rel + "id", $"rId{index}"));

    private static XElement Worksheet(string[] headings, IEnumerable<string[]> rows) =>
        new(Sheet + "worksheet", new XElement(Sheet + "sheetData", new[] { headings }.Concat(rows).Select((row, index) =>
            new XElement(Sheet + "row", new XAttribute("r", index + 1),
                row.Select((text, column) => new XElement(Sheet + "c", new XAttribute("r", $"{(char)('A' + column)}{index + 1}"),
                    new XAttribute("t", "inlineStr"), new XElement(Sheet + "is", new XElement(Sheet + "t",
                        new XAttribute(XNamespace.Xml + "space", "preserve"), text))))))));

    private static XDocument Read(ZipArchive zip, string path)
    {
        var part = zip.GetEntry(path) ?? throw new FormatException(UiLanguage.T($"В книге отсутствует {path}.", $"Workbook part {path} is missing."));
        using var stream = part.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 20_000_000 });
        return XDocument.Load(reader);
    }

    private static string CellText(XElement part) => string.Concat(part.Descendants(Sheet + "t").Select(x => x.Value));

    private static void Write(ZipArchive zip, string path, XElement root)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        new XDocument(root).Save(stream);
    }

    private static TagDataType ParseType(string type) => type.ToUpperInvariant() switch
    {
        #if S7TOOLS
        "DATE"=>TagDataType.DATE,"TIME"=>TagDataType.TIME,"DTL"=>TagDataType.DTL,
#endif
        "BOOL" => TagDataType.Boolean, "BYTE" or "USINT" => TagDataType.UInt8,
        "INT" => TagDataType.Int16, "WORD" or "UINT" => TagDataType.UInt16,
        "DINT" => TagDataType.Int32, "DWORD" or "UDINT" => TagDataType.UInt32,
        "LINT" => TagDataType.Int64, "LWORD" or "ULINT" => TagDataType.UInt64,
        "REAL" => TagDataType.Float32, "LREAL" => TagDataType.Float64, _ => TagDataType.Auto,
    };

    private static string FormatType(TagDataType type) => type switch
    {
        TagDataType.Boolean => "Bool", TagDataType.UInt8 => "Byte",
        TagDataType.Int16 => "Int", TagDataType.UInt16 => "UInt",
        TagDataType.Int32 => "DInt", TagDataType.UInt32 => "UDInt",
        TagDataType.Int64 => "LInt", TagDataType.UInt64 => "ULInt",
        TagDataType.Float32 => "Real", TagDataType.Float64 => "LReal", _ => null,
    };
}
