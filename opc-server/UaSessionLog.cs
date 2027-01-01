using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace ModbusOpcServer;

internal sealed class UaSessionLog
{
    private readonly string file;
    private readonly object gate = new();
    private const int Limit = 2*1024*1024;
    internal string Error { get; private set; }

    internal UaSessionLog(string directory) => file = Path.Combine(directory,"ua-sessions.log");

    internal void Append(XElement item)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                if (File.Exists(file) && new FileInfo(file).Length >= Limit)
                {
                    if (File.Exists(file+".1")) File.Replace(file,file+".1",null);
                    else File.Move(file,file+".1");
                }
                File.AppendAllText(file,item.ToString(SaveOptions.DisableFormatting)+Environment.NewLine,new UTF8Encoding(false));
            }
            catch (Exception ex) { Error = ex.Message; }
        }
    }

    internal XElement Recent()
    {
        var lines = new Queue<string>();
        lock (gate)
        {
            foreach (string path in new[] { file+".1",file })
            {
                if (!File.Exists(path)) continue;
                foreach (string line in File.ReadLines(path))
                {
                    if (lines.Count == 500) lines.Dequeue();
                    lines.Enqueue(line);
                }
            }
        }
        var result = new XElement("sessionLog");
        foreach (string line in lines.Reverse())
        {
            try
            {
                var entry = XElement.Parse(line);
                if (entry.Name == "event") result.Add(entry);
            }
            catch (System.Xml.XmlException) { }
        }
        return result;
    }
}
