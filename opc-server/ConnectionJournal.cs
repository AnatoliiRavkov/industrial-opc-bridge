using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ModbusOpcServer;

internal sealed class ConnectionJournal
{
    internal const string Header="UTC\tState\tDevice\tProtocol\tAddress\tChannel\tReason";
    internal readonly string PathName;
    private readonly Queue<string> pending=new();
    private DateTime checkpoint;
    private bool active,overflow;
    internal volatile string Error;
    internal ConnectionJournal(string root)
    {
        PathName=Path.Combine(root,"connections",$"link-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.tsv");
    }
    private static string Clean(string s)=>(s ?? "").Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Replace('\0',' ');
    internal void Attach(DeviceConfiguration d,ConnectionHistory history)
    {
        // Do not persist a URL's user information, query string or fragment.
        var endpoint=d.Endpoint ?? "";
        if (Uri.TryCreate(endpoint,UriKind.Absolute,out var uri) && uri.Host.Length>0)
            endpoint=uri.Host+":"+uri.Port+uri.AbsolutePath;
        else endpoint=endpoint.Split('?','#')[0].Split('@').Last();
        string address=$"{endpoint} · port {d.Port} · unit {d.Unit}";
        if (d.Mode=="S7") address+=$" · {d.Rack}/{d.Slot}";
        if (d.Mode==AdsDriver.Protocol) address+=$" · {d.AdsTarget}:{d.AdsPort}";
        if (d.Mode==Iec104Driver.Protocol) address+=$" · {d.IecStation}";
        var device=string.Join("\t",Clean(d.Name),Clean(d.Mode),Clean(address));
        history.Journal=this;
        void QueueLine(string line)
        {
            lock (pending)
            {
                active=true;
                if (pending.Count>=10000) { overflow=true; return; }
                pending.Enqueue(line);
            }
        }
        history.RouteChanged=(time,target,reason)=>QueueLine(string.Join("\t",
            time.ToString("O",CultureInfo.InvariantCulture),"SWITCH",device,target,reason));
        history.Changed=(channel,time,error)=>{
            var reason=Clean(error);
            if (reason.Length>1000) reason=reason.Substring(0,1000);
            var line=string.Join("\t",time.ToString("O",CultureInfo.InvariantCulture),error==null ? "UP" : "DOWN",
                device,channel==0 ? "IO" : "SUB",reason);
            QueueLine(line);
        };
    }
    // One writer, from the diagnostics loop and then after it has exited.
    internal void Flush(DateTime utc,bool stop=false)
    {
        string[] batch;
        lock (pending)
        {
            if (!active || (!stop && pending.Count==0 && utc<checkpoint)) return;
            batch=pending.ToArray();
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName));
            using (var file=new FileStream(PathName,FileMode.Append,FileAccess.Write,FileShare.Read))
            using (var writer=new StreamWriter(file,new UTF8Encoding(true)))
            {
                if (file.Length==0) writer.WriteLine(Header);
                foreach (var line in batch) writer.WriteLine(line);
                writer.WriteLine(utc.ToString("O",CultureInfo.InvariantCulture)+(stop ? "\tSTOP" : "\tTICK"));
            }
            lock (pending)
            {
                foreach (var line in batch) pending.Dequeue();
                Error=overflow ? UiLanguage.T("Журнал связи неполный. Переполнение очереди.","Connection history incomplete. Queue overflow.") : null;
            }
            checkpoint=utc.AddSeconds(30);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Error=ex.Message; }
    }
}

internal sealed class AvailabilityReport
{
    internal sealed class Incident
    {
        internal string Name,Mode,Address,Channel,Reason;
        internal DateTime Start,End;
        internal bool Restored,Initial;
    }
    internal sealed class Row
    {
        internal string Name,Mode,Address;
        internal TimeSpan Observed,Down;
        internal int Count;
        internal double? Percent=>Observed.Ticks==0 ? null : 100d*(Observed.Ticks-Down.Ticks)/Observed.Ticks;
        internal readonly List<(DateTime a,DateTime b)> Coverage=new(),Loss=new();
        internal void Calculate()
        {
            TimeSpan Union(List<(DateTime a,DateTime b)> spans)
            {
                long ticks=0;
                var end=DateTime.MinValue;
                foreach (var span in spans.OrderBy(v=>v.a))
                {
                    if (span.b<=end) continue;
                    ticks+=(span.b-(span.a>end ? span.a : end)).Ticks;
                    end=span.b;
                }
                return TimeSpan.FromTicks(ticks);
            }
            Observed=Union(Coverage);
            Down=Union(Loss);
        }
    }
    internal DateTime From,Until;
    internal int Skipped;
    internal Row[] Ranking;
    internal readonly List<Incident> Log=new();
    internal readonly List<(DateTime time,string name,string mode,string address,string target,string reason)> Switches=new();
    private readonly Dictionary<(string name,string mode,string address),Row> rows=new();

    internal static AvailabilityReport Read(string root,DateTime from,DateTime until)
    {
        if (from.Kind!=DateTimeKind.Utc || until.Kind!=DateTimeKind.Utc || until<=from)
            throw new ArgumentException(nameof(until));
        var report=new AvailabilityReport { From=from,Until=until };
        string folder=Path.Combine(root,"connections");
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder,"link-*.tsv"))
            {
                if ((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) continue;
                report.AddSession(file);
            }
        foreach (var row in report.rows.Values) row.Calculate();
        report.Ranking=report.rows.Values.OrderBy(r=>r.Percent ?? 101).ThenByDescending(r=>r.Down)
            .ThenByDescending(r=>r.Count).ThenBy(r=>r.Name).ToArray();
        report.Log.Sort((a,b)=>b.Start.CompareTo(a.Start));
        report.Switches.Sort((a,b)=>b.time.CompareTo(a.time));
        return report;
    }
    private void AddSession(string file)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var reader=new StreamReader(stream);
        if (reader.ReadLine()!=ConnectionJournal.Header) { Skipped++; return; }
        var starts=new Dictionary<(string name,string mode,string address),DateTime>();
        var open=new Dictionary<(string,string,string,string),Incident>();
        var channels=new HashSet<(string,string,string,string)>();
        DateTime last=DateTime.MinValue;
        string line;
        while ((line=reader.ReadLine())!=null)
        {
            var f=line.Split('\t');
            if (f.Length<2 || !DateTime.TryParseExact(f[0],"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var t)
                || t.Kind!=DateTimeKind.Utc) { Skipped++; continue; }
            if (f[1]=="STOP" || f[1]=="TICK")
            {
                if (t>last) last=t;
                if (f[1]=="STOP") break;
                continue;
            }
            if (f.Length==7 && f[1]=="SWITCH" && (f[5]=="Primary" || f[5]=="Backup"))
            {
                if (t>=From && t<Until) Switches.Add((t,f[2],f[3],f[4],f[5],f[6]));
                continue;
            }
            if (f.Length!=7 || (f[1]!="UP" && f[1]!="DOWN") || (f[5]!="IO" && f[5]!="SUB"))
            { Skipped++; continue; }
            if (t>last) last=t;
            var key=(f[2],f[3],f[4]);
            var channel=(f[2],f[3],f[4],f[5]);
            if (!starts.TryGetValue(key,out var first) || first>t) starts[key]=t;
            bool initial=channels.Add(channel);
            if (f[1]=="DOWN")
            {
                if (!open.ContainsKey(channel)) open.Add(channel,new Incident { Name=f[2],Mode=f[3],Address=f[4],
                    Channel=f[5],Start=t,Reason=f[6],Initial=initial });
            }
            else if (open.TryGetValue(channel,out var incident))
            {
                Finish(incident,t,true);
                open.Remove(channel);
            }
        }
        foreach (var incident in open.Values) Finish(incident,last,false);
        foreach (var pair in starts)
        {
            var start=pair.Value<From ? From : pair.Value;
            var end=last>Until ? Until : last;
            if (start<Until && start<=end && last>=From) Get(pair.Key).Coverage.Add((start,end));
        }
    }
    private Row Get((string name,string mode,string address) key)
    {
        if (!rows.TryGetValue(key,out var row))
            rows.Add(key,row=new Row { Name=key.name,Mode=key.mode,Address=key.address });
        return row;
    }
    private void Finish(Incident incident,DateTime end,bool restored)
    {
        if (incident.Start>=Until || end<From || (end==From && incident.Start<From) || end<incident.Start) return;
        incident.Restored=restored && end<Until;
        if (incident.Start<From) incident.Start=From;
        incident.End=end>Until ? Until : end;
        Log.Add(incident);
        var row=Get((incident.Name,incident.Mode,incident.Address));
        row.Count++;
        row.Loss.Add((incident.Start,incident.End));
    }
}
