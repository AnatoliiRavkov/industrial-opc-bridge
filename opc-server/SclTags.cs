using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ModbusOpcServer;

internal static class SclTags
{
    internal sealed class IedSelectionException : FormatException
    {
        internal IedSelectionException(string message) : base(message) { }
    }
    internal static TagConfiguration[] Load(string path, string iedName)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 32 * 1024 * 1024 });
        var root = XDocument.Load(reader).Root;
        if (root == null || root.Name.LocalName != "SCL") throw new FormatException("Expected an IEC 61850 SCL file.");
        var ns = root.Name.Namespace;
        var ieds = root.Elements(ns + "IED").ToArray();
        var ied = string.IsNullOrWhiteSpace(iedName) && ieds.Length == 1 ? ieds[0] :
            ieds.FirstOrDefault(item => (string)item.Attribute("name") == iedName);
        if (ied == null)
            throw new IedSelectionException(UiLanguage.T("Укажи имя IED из файла: ", "Enter an IED name from the file: ") +
                string.Join(", ", ieds.Select(item => (string)item.Attribute("name")).Take(30)));
        string Attr(XElement element, string attribute) => (string)element.Attribute(attribute) ?? "";
        var templates = root.Element(ns + "DataTypeTemplates");
        XElement Type(string category, string id) => templates?.Elements(ns + category)
            .FirstOrDefault(item => Attr(item, "id") == id);
        var tags = new Dictionary<string, TagConfiguration>(StringComparer.Ordinal);
        void Add(string symbol, TagDataType type)
        {
            if (!Drivers.ValidSymbol(Iec61850Driver.Protocol, symbol) || tags.ContainsKey(symbol)) return;
            if (tags.Count >= 20000) throw new FormatException("SCL import exceeds 20,000 attributes.");
            tags.Add(symbol, new TagConfiguration { Symbol = symbol, DataType = type });
        }
        void Attribute(XElement attribute, string pathName, string fc, int depth)
        {
            if (depth > 16) throw new FormatException("SCL structure nesting exceeds 16 levels.");
            if (fc is not ("ST" or "MX") || Attr(attribute, "count") != "") return;
            var basic = Attr(attribute, "bType");
            if (basic == "Struct")
            {
                var structure = Type("DAType", Attr(attribute, "type"));
                if (structure == null) return;
                foreach (var child in structure.Elements(ns + "BDA"))
                    Attribute(child, pathName + "." + Attr(child, "name"), fc, depth + 1);
                return;
            }
            var type = basic switch
            {
                "BOOLEAN" => TagDataType.Boolean, "FLOAT32" => TagDataType.Float32, "FLOAT64" => TagDataType.Float64,
                "INT8" or "INT16" => TagDataType.Int16, "INT8U" => TagDataType.UInt8, "INT16U" => TagDataType.UInt16,
                "INT32" or "Enum" => TagDataType.Int32, "INT32U" => TagDataType.UInt32,
                "INT64" => TagDataType.Int64, "INT64U" => TagDataType.UInt64,
                _ when basic.StartsWith("VisString", StringComparison.Ordinal) || basic.StartsWith("Unicode", StringComparison.Ordinal) => TagDataType.String,
                _ => TagDataType.Auto,
            };
            if (type != TagDataType.Auto) Add(pathName + "@" + fc, type);
        }
        void DataObject(XElement member, string pathName, int depth)
        {
            if (depth > 16) throw new FormatException("SCL data object nesting exceeds 16 levels.");
            var template = Type("DOType", Attr(member, "type"));
            if (template == null || Attr(member, "count") != "") return;
            foreach (var attr in template.Elements(ns + "DA"))
                Attribute(attr, pathName + "." + Attr(attr, "name"), Attr(attr, "fc"), 0);
            foreach (var child in template.Elements(ns + "SDO"))
                DataObject(child, pathName + "." + Attr(child, "name"), depth + 1);
        }
        foreach (var device in ied.Descendants(ns + "LDevice"))
        {
            var ld = Attr(device, "ldName");
            if (ld.Length == 0) ld = Attr(ied, "name") + Attr(device, "inst");
            foreach (var node in device.Elements().Where(item => item.Name == ns + "LN" || item.Name == ns + "LN0"))
            {
                var ln = node.Name == ns + "LN0" ? "LLN0" : Attr(node, "prefix") + Attr(node, "lnClass") + Attr(node, "inst");
                var nodeType = Type("LNodeType", Attr(node, "lnType"));
                if (nodeType == null) continue;
                foreach (var member in nodeType.Elements(ns + "DO"))
                    DataObject(member, $"{ld}/{ln}.{Attr(member, "name")}", 0);
            }
        }
        return tags.Values.ToArray();
    }
}
