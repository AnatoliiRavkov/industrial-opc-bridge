using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ModbusOpcServer;

internal static class ArchiveReports
{
    private static void Save(string path,Action<Stream> write)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) write(file);
            if (File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void SavePng(string path,Bitmap image) =>
        Save(path,s=>image.Save(s,System.Drawing.Imaging.ImageFormat.Png));

    internal static Dictionary<string,Color> LoadColors(string path)
    {
        var colors=new Dictionary<string,Color>();
        if (!File.Exists(path)) return colors;
        using var reader=XmlReader.Create(path,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=2000000 });
        var root=XElement.Load(reader);
        if (root.Name!="Colors") throw new InvalidDataException(path);
        foreach (var item in root.Elements("Tag"))
            if ((string)item.Attribute("Name") is string name && int.TryParse(item.Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int rgb))
                colors[name]=Color.FromArgb(rgb | unchecked((int)0xff000000));
        return colors;
    }

    internal static void SaveColors(string path,Dictionary<string,Color> colors)
    {
        var root=new XElement("Colors",colors.Select(pair=>new XElement("Tag",new XAttribute("Name",pair.Key),
            (pair.Value.ToArgb() & 0xffffff).ToString("X6"))));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        Save(path,s=>root.Save(s));
    }

    internal static Dictionary<string,string[]> LoadSets(string path)
    {
        var sets=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return sets;
        using var reader=XmlReader.Create(path,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=2000000 });
        var root=XElement.Load(reader);
        if (root.Name!="Trends") throw new InvalidDataException(path);
        foreach (var item in root.Elements("Set"))
        {
            var name=(string)item.Attribute("Name");
            var tags=item.Elements("Tag").Select(t=>t.Value).Distinct().ToArray();
            if (string.IsNullOrWhiteSpace(name) || tags.Length<1 || tags.Length>6 || sets.ContainsKey(name))
                throw new InvalidDataException(path);
            sets.Add(name,tags);
        }
        return sets;
    }

    internal static void SaveSets(string path,Dictionary<string,string[]> sets)
    {
        var root=new XElement("Trends",sets.Select(pair=>new XElement("Set",new XAttribute("Name",pair.Key),
            pair.Value.Select(tag=>new XElement("Tag",tag)))));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        Save(path,s=>root.Save(s));
    }

    private const string Sheet="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal static void Export(string path,string session,(string Name,Color Color,bool Second,ArchiveRange Range)[] lines)
    {
        Workbook(path,"Summary","Samples",zip=>ExportSamples(zip,session,lines));
    }

    internal static void ExportDiagnostics(string path,(string name,string mode,DeviceDiagnostics diagnostics)[] devices)
    {
        var snapshot=devices.Select(d=>(d.name,d.mode,counts:d.diagnostics.Snapshot(),
            history:d.diagnostics.History.Snapshot(),reports:d.diagnostics.ReportSnapshot())).ToArray();
        Workbook(path,"Diagnostics","Operations",zip=>{
            using (var table=new Table(zip,1,24,18,15,15,15,16,15,16,14,14,14,14,15,15,15,15,22,50,75,20,20,20,18))
            {
                table.Row("Device","Protocol","Reads","Writes","Errors","Replies","Reconnects","No reply",
                    "Min (ms)","Mean (ms)","P95 (ms)","Max (ms)","Late cycles","Cycles","Reports","Bad reports",
                    "Last result","Last error","Advice","Last cycle (ms)","Mean cycle (ms)","Max cycle (ms)","Good values/s");
                foreach (var d in snapshot)
                {
                    var c=d.counts;
                    var h=d.history;
                    table.Row(d.name,d.mode,c.reads,c.writes,c.errors,c.responses,c.reconnects,h.Unanswered,
                        h.Min,h.Average,h.P95,h.Max,h.SlowCycles,h.Cycles,d.reports.count,d.reports.bad,
                        c.state,c.lastError,h.Advice(),h.LastCycleMs,h.MeanCycleMs,h.MaxCycleMs,h.GoodPerSecond);
                }
            }
            using var samples=new Table(zip,2,24,18,32,16,18,20);
            samples.Row("Device","Protocol","UTC","Operation","Duration (ms)","Result");
            foreach (var d in snapshot)
                foreach (var sample in d.history.Samples)
                    samples.Row(d.name,d.mode,sample.Time.ToString("O",CultureInfo.InvariantCulture),
                        sample.Write ? "Write" : "Read",sample.Ms,sample.Result.ToString());
        });
    }
    internal static void ExportAvailability(string path,AvailabilityReport report)
    {
        Workbook(path,"Availability","Interruptions",zip=>{
            string Stamp(DateTime utc)=>utc.ToString("O",CultureInfo.InvariantCulture);
            using (var summary=new Table(zip,1,9,26,18,42,20,17,17,15,32,32,12))
            {
                summary.Row("Rank","Device","Protocol","Address","Availability (%)","Observed (s)","Down (s)","Incidents",
                    "From UTC","Until UTC","Skipped");
                int rank=0;
                foreach (var row in report.Ranking)
                    summary.Row(++rank,row.Name,row.Mode,row.Address,row.Percent,row.Observed.TotalSeconds,row.Down.TotalSeconds,
                        row.Count,Stamp(report.From),Stamp(report.Until),report.Skipped);
            }
            using (var log=new Table(zip,2,26,18,42,15,32,32,18,22,18,75))
            {
            log.Row("Device","Protocol","Address","Channel","Start UTC (clipped)","End UTC (clipped)","Duration (s)",
                "Restored in period","Initial failure","Reason");
            foreach (var item in report.Log)
                log.Row(item.Name,item.Mode,item.Address,item.Channel,Stamp(item.Start),Stamp(item.End),
                    (item.End-item.Start).TotalSeconds,item.Restored ? "Yes" : "No",item.Initial ? "Yes" : "No",item.Reason);
            }
            using var changes=new Table(zip,3,32,26,18,42,16,16,20);
            changes.Row("UTC","Device","Protocol","Primary address","From","To","Reason");
            foreach (var change in report.Switches)
                changes.Row(Stamp(change.time),change.name,change.mode,change.address,
                    change.target=="Backup" ? "Primary" : "Backup",change.target,change.reason);
        },"Switches");
    }
    private static void Workbook(string path,string first,string second,Action<ZipArchive> write,string third=null)
    {
        Save(path,file=>{
            using var zip=new ZipArchive(file,ZipArchiveMode.Create);
            XNamespace types="http://schemas.openxmlformats.org/package/2006/content-types";
            XNamespace links="http://schemas.openxmlformats.org/package/2006/relationships";
            XNamespace sheet=Sheet;
            void Part(string name,XElement xml) { using var stream=zip.CreateEntry(name).Open(); xml.Save(stream); }
            XElement Override(string name,string type)=>new(types+"Override",new XAttribute("PartName","/xl/"+name),
                new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml."+type+"+xml"));
            XElement Link(int index,string type,string target)=>new(links+"Relationship",new XAttribute("Id","rId"+index),
                new XAttribute("Type",Rel+"/"+type),new XAttribute("Target",target));
            XElement Tab(int index,string name)=>new(sheet+"sheet",new XAttribute("name",name),new XAttribute("sheetId",index),
                new XAttribute(XName.Get("id",Rel),"rId"+index));
            Part("[Content_Types].xml",new XElement(types+"Types",
                new XElement(types+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
                Override("workbook.xml","sheet.main"),Override("worksheets/sheet1.xml","worksheet"),Override("worksheets/sheet2.xml","worksheet"),
                third==null ? null : Override("worksheets/sheet3.xml","worksheet")));
            Part("_rels/.rels",new XElement(links+"Relationships",Link(1,"officeDocument","xl/workbook.xml")));
            Part("xl/workbook.xml",new XElement(sheet+"workbook",new XElement(sheet+"sheets",Tab(1,first),Tab(2,second),
                third==null ? null : Tab(3,third))));
            Part("xl/_rels/workbook.xml.rels",new XElement(links+"Relationships",
                Link(1,"worksheet","worksheets/sheet1.xml"),Link(2,"worksheet","worksheets/sheet2.xml"),
                third==null ? null : Link(3,"worksheet","worksheets/sheet3.xml")));
            write(zip);
        });
    }
    private static void ExportSamples(ZipArchive zip,string session,(string Name,Color Color,bool Second,ArchiveRange Range)[] lines)
    {
            string Time(long ticks)=>new DateTime(ticks,DateTimeKind.Utc).ToString("O",CultureInfo.InvariantCulture);
            using (var summary=new Table(zip,1,20,10,32,32,12,12,18,18,18,54))
            {
                summary.Row("Tag","Period","Start UTC","End UTC","Valid","Total","Min","Mean","Max","Session");
                foreach (var line in lines)
                {
                    var r=line.Range;
                    summary.Row(line.Name,line.Second ? "B" : "A",Time(r.From),Time(r.To),r.Valid,r.Limit-r.First,r.Min,r.Mean,r.Max,session);
                }
            }
            using var samples=new Table(zip,2,20,10,32,18,18,36,54);
            samples.Row("Tag","Period","UTC","Elapsed (s)","Value","Quality","Session");
            foreach (var line in lines)
            {
                var r=line.Range;
                for (int i=r.First;i<r.Limit;i++)
                {
                    var p=r.Points[i];
                    samples.Row(line.Name,line.Second ? "B" : "A",Time(p.Time.Ticks),
                        (p.Time.Ticks-r.From)/(double)TimeSpan.TicksPerSecond,p.Value,p.Quality,p.SessionId ?? session);
                }
            }
    }

    // Stream rows directly to the zip so a large archive fits in an x86 process.
    private sealed class Table : IDisposable
    {
        private readonly XmlWriter xml;
        private int row;
        internal Table(ZipArchive zip,int id,params int[] widths)
        {
            xml=XmlWriter.Create(zip.CreateEntry($"xl/worksheets/sheet{id}.xml",CompressionLevel.Fastest).Open(),
                new XmlWriterSettings { CloseOutput=true });
            xml.WriteStartElement("worksheet",Sheet);
            xml.WriteStartElement("cols",Sheet);
            for (int i=0;i<widths.Length;i++)
            {
                xml.WriteStartElement("col",Sheet);
                xml.WriteAttributeString("min",(i+1).ToString());
                xml.WriteAttributeString("max",(i+1).ToString());
                xml.WriteAttributeString("width",widths[i].ToString());
                xml.WriteAttributeString("customWidth","1");
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteStartElement("sheetData",Sheet);
        }
        internal void Row(params object[] values)
        {
            if (++row>1048576) throw new InvalidDataException("Excel row limit");
            xml.WriteStartElement("row",Sheet);
            xml.WriteAttributeString("r",row.ToString());
            for (int i=0;i<values.Length;i++)
            {
                var v=values[i];
                if (v==null) continue;
                xml.WriteStartElement("c",Sheet);
                xml.WriteAttributeString("r",$"{(char)('A'+i)}{row}");
                if (v is string text)
                {
                    xml.WriteAttributeString("t","inlineStr");
                    xml.WriteStartElement("is",Sheet);
                    xml.WriteElementString("t",Sheet,text);
                    xml.WriteEndElement();
                }
                else xml.WriteElementString("v",Sheet,v is double d ? d.ToString("R",CultureInfo.InvariantCulture) :
                    Convert.ToString(v,CultureInfo.InvariantCulture));
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        public void Dispose() => xml.Dispose();
    }
}
