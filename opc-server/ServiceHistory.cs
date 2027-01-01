using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Collections.Generic;

namespace ModbusOpcServer;

// Access is serialized by the service listener. No client-supplied paths.
internal sealed class ServiceHistory
{
    private readonly string folder, journal;
    private readonly Action<string> log;

    internal ServiceHistory(string data, Action<string> log)
    {
        folder = Path.Combine(data, "project-backups");
        journal = Path.Combine(data, "operator-log.xml");
        this.log = log;
    }

    private FileInfo[] Copies() => Directory.Exists(folder)
        ? new DirectoryInfo(folder).GetFiles("*.xml")
            .Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name),"N",out _))
            .OrderByDescending(f => f.LastWriteTimeUtc).ToArray() : Array.Empty<FileInfo>();

    internal GatewayProject Load(string id)
    {
        if (!Guid.TryParseExact(id,"N",out var key)) throw new InvalidDataException("Invalid backup ID.");
        return ProjectFiles.Load(Path.Combine(folder, key.ToString("N") + ".xml"));
    }

    internal string Backup(GatewayProject project)
    {
        var id = Guid.NewGuid().ToString("N");
        ProjectFiles.Save(Path.Combine(folder, id + ".xml"), project);
        return id;
    }

    internal void Trim(string keep)
    {
        try
        {
            foreach (var file in Copies().Where(f => f.Name != keep + ".xml").Skip(19))
                file.Delete();
        }
        catch (Exception ex) { log("Backup retention: " + ex.Message); }
    }

    private XElement Events() => File.Exists(journal) ? XElement.Load(journal) : new XElement("events");

    internal void Record(string user, string action, string target, string result, string copy)
    {
        var entries = Events();
        entries.AddFirst(new XElement("event",new XAttribute("utc",DateTime.UtcNow),new XAttribute("user",user),
            new XAttribute("action",action),new XAttribute("target",target),new XAttribute("result",result),
            new XAttribute("copy",copy ?? "")));
        entries.Elements().Skip(500).Remove();
        string temp = journal + ".tmp";
        entries.Save(temp);
        if (File.Exists(journal)) File.Replace(temp,journal,null);
        else File.Move(temp,journal);
    }

    internal void Finish(string user, string action, string target, string result, string copy)
    {
        try { Record(user,action,target,result,copy); }
        catch (Exception ex) { log($"Audit failed ({action}, {user}, {result}): {ex.Message}"); }
    }

    internal XElement List() => new XElement("history", Events(), Copies().Select(f =>
        new XElement("backup",new XAttribute("id",Path.GetFileNameWithoutExtension(f.Name)),
            new XAttribute("utc",f.LastWriteTimeUtc),new XAttribute("bytes",f.Length))));

    internal static XElement Compare(GatewayProject active, GatewayProject candidate)
    {
        var diff = new XElement("diff");
        int total = 0;
        string Show(XElement element)
        {
            if (element == null) return "";
            if (element.HasElements) return "…";
            string name = element.Name.LocalName;
            if (name.IndexOf("Password",StringComparison.OrdinalIgnoreCase) >= 0 ||
                name == "SiemensUaUser" || name == "SiemensUaTrustedCertificate") return "••••";
            return element.Value.Length > 160 ? element.Value.Substring(0,160) + "…" : element.Value;
        }
        void Add(string path, XElement a, XElement b)
        {
            if (++total > 1000) return;
            diff.Add(new XElement("change",new XAttribute("path",path.Length > 400 ? path.Substring(0,400) : path),
                new XAttribute("kind",a == null ? "+" : b == null ? "−" : "≠"),
                new XAttribute("old",Show(a)),new XAttribute("new",Show(b))));
        }
        Dictionary<string,XElement> Children(XElement parent)
        {
            var map = new Dictionary<string,XElement>();
            int i = 0;
            foreach (var child in parent.Elements())
            {
                string key = child.Name.LocalName;
                if (child.Element("Name") is XElement name) key += "[" + name.Value + "]";
                else if (key == "UaGrant") key += "[" + (++i) + " " + (string)child.Element("Device") + "]";
                else if (key == "string") key += "[" + (++i) + "]";
                map.Add(key,child);
            }
            return map;
        }
        void Walk(string path, XElement a, XElement b)
        {
            if (a == null || b == null || (!a.HasElements && !b.HasElements))
            {
                if (a?.Value != b?.Value) Add(path,a,b);
                return;
            }
            var left = Children(a);
            var right = Children(b);
            if (left.Count == right.Count && !left.Keys.SequenceEqual(right.Keys) && left.Keys.All(right.ContainsKey))
                Add(path + " / Order",a,b);
            foreach (var key in left.Keys.Union(right.Keys))
            {
                left.TryGetValue(key,out var before);
                right.TryGetValue(key,out var after);
                Walk(path.Length == 0 ? key : path + " / " + key,before,after);
            }
        }
        Walk("",XElement.Parse(ProjectFiles.Snapshot(active),LoadOptions.PreserveWhitespace),
            XElement.Parse(ProjectFiles.Snapshot(candidate),LoadOptions.PreserveWhitespace));
        diff.SetAttributeValue("total",total);
        return diff;
    }
}
