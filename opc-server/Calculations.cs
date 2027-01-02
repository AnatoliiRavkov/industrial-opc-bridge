using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Opc.Ua;

namespace ModbusOpcServer;

public sealed class Calculation
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string Operation { get; set; } = "A";
    public string Other { get; set; } = "";
    public double Constant { get; set; }
    public double? Low { get; set; }
    public double? High { get; set; }
    public double Hysteresis { get; set; }
    public string Expression { get; set; } = "";
    public int ArchiveSeconds { get; set; }
}

internal sealed class CalculationEngine
{
    internal static readonly string[] Operations = { "A", "+", "-", "*", "/", "Min", "Max" };
    internal sealed class Output
    {
        internal double? Value;
        internal string Alarm = "Normal";
        internal long AlarmId;
        internal string AcknowledgedBy;
        internal StatusCode Quality = StatusCodes.BadWaitingForInitialData;
        internal DateTime Time;
        internal Output Copy() => (Output)MemberwiseClone();
    }
    private sealed class Input
    {
        internal double Value;
        internal StatusCode Quality = StatusCodes.BadWaitingForInitialData;
        internal readonly List<int> Users = new();
    }
    internal sealed class Entry
    {
        internal DateTime Time;
        internal string Name, Kind, State, Quality, Operator;
        internal StatusCode SampleStatus;
        internal const string Header="UTC;Tag;Event;State;Value;Quality;Operator";
        internal const string SampleHeader=Header+";Low;High";
        internal double? Low,High;
        internal string SampleCsv()=>Csv()+";"+Low?.ToString("R",CultureInfo.InvariantCulture)+";"+High?.ToString("R",CultureInfo.InvariantCulture);
        internal double? Value;
        internal string Csv() => string.Join(";", Time.ToString("O"), Name, Kind, State,
            Value?.ToString("R",CultureInfo.InvariantCulture) ?? "", Quality,
            Operator==null ? "" : "\""+Operator.Replace("\"","\"\"")+"\"");
    }
    internal readonly Calculation[] Rules;
    internal readonly string FilePath;
    private readonly Dictionary<(int,int),Input> inputs = new();
    private readonly Input[][] dependencies;
    private readonly Func<double>[] functions;
    private long alarmSequence;
    private readonly Output[] outputs;
    private readonly Queue<Entry> journal = new();
    private readonly Queue<Entry> pending = new();
    private readonly object gate = new();
    internal string DiskError { get; private set; }
    private long revision;
    internal long Revision { get { lock (gate) return revision; } }
    internal int Dropped { get; private set; }
    internal Action<int,Output> Changed;

    internal static Dictionary<string,(int,int)> Sources(GatewayProject project)
    {
        var result = new Dictionary<string,(int,int)>(StringComparer.OrdinalIgnoreCase);
        for (int d=0; d<project.Devices.Length; d++)
        {
            var device=project.Devices[d];
            for (int t=0; t<device.Tags.Length; t++)
                if (TagProcessing.Output(device,device.Tags[t]) != TagDataType.String)
                    result[device.Name+"."+device.Tags[t].Name]=(d,t);
        }
        return result;
    }

    internal static void Validate(GatewayProject project)
    {
        if (project.Calculations?.Length > 0) _ = new CalculationEngine(project,null);
    }

    internal CalculationEngine(GatewayProject project, string folder)
    {
        Rules=project.Calculations ?? Array.Empty<Calculation>();
        outputs=Rules.Select(_=>new Output()).ToArray();
        dependencies=new Input[Rules.Length][];
        functions=new Func<double>[Rules.Length];
        nextSample=new DateTime[Rules.Length];
        if (Rules.Length==0) return;
        var sources=Sources(project);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i=0;i<Rules.Length;i++)
        {
            var r=Rules[i];
            void Fail(string ru,string en) => throw new FormatException(
                UiLanguage.T($"Расчёт {i+1} ({r?.Name}) — {ru}",$"Calculation {i+1} ({r?.Name}) — {en}"));
            if (r==null || string.IsNullOrEmpty(r.Name) || r.Name.Length>80 ||
                r.Name.Any(c=>!char.IsLetterOrDigit(c) && c!='_') || !names.Add(r.Name))
                Fail("Нужно уникальное имя из букв, цифр и _.","Use a unique name with letters, digits and underscores.");
            if (!Operations.Contains(r.Operation)) Fail("Неизвестная операция.","Unknown operation.");
            if (!TagProcessing.Finite(r.Constant) || !TagProcessing.Finite(r.Hysteresis) || r.Hysteresis<0 ||
                !TagProcessing.Finite(r.Low ?? 0) || !TagProcessing.Finite(r.High ?? 0) ||
                (r.Low.HasValue && !TagProcessing.Finite(r.Low.Value+r.Hysteresis)) ||
                (r.High.HasValue && !TagProcessing.Finite(r.High.Value-r.Hysteresis)) ||
                (r.Low.HasValue && r.High.HasValue && r.High.Value-r.Low.Value <= r.Hysteresis))
                Fail("Проверьте пороги и гистерезис.","Check limits and hysteresis.");
            if (r.ArchiveSeconds<0 || r.ArchiveSeconds>86400)
                Fail("Период архива от 0 до 86400 с.","Archive period must be 0 to 86400 s.");
            var used=new List<Input>();
            Input Resolve(string name)
            {
                if (!sources.TryGetValue(name ?? "",out var key))
                    Fail($"Нет числового или битового тега «{name}».",$"Numeric or Boolean tag “{name}” not found.");
                if (!inputs.TryGetValue(key,out var input)) inputs.Add(key,input=new Input());
                if (input.Users.Count==0 || input.Users[input.Users.Count-1]!=i) { input.Users.Add(i); used.Add(input); }
                return input;
            }
            if (string.IsNullOrWhiteSpace(r.Expression))
            {
                var a=Resolve(r.Source);
                var b=r.Operation=="A" || string.IsNullOrEmpty(r.Other) ? null : Resolve(r.Other);
                if (r.Operation=="/" && b==null && r.Constant==0) Fail("Деление на ноль.","Division by zero.");
                functions[i]=()=>{
                    var x=a.Value;
                    var y=b?.Value ?? r.Constant;
                    return r.Operation switch {
                        "+"=>x+y, "-"=>x-y, "*"=>x*y, "/"=>x/y, "Min"=>Math.Min(x,y), "Max"=>Math.Max(x,y), _=>x
                    };
                };
            }
            else
            {
                try {
                    functions[i]=CalculationFormula.Parse(r.Expression,key=>{
                        if (key=="B" && string.IsNullOrEmpty(r.Other)) return ()=>r.Constant;
                        var tag=Resolve(key=="A" ? r.Source : key=="B" ? r.Other : key);
                        return ()=>tag.Value;
                    });
                } catch (FormatException ex) { throw new FormatException($"{r.Name} — {ex.Message}",ex); }
                if (used.Count==0) Fail("Нужен хотя бы один тег.","At least one tag is required.");
            }
            dependencies[i]=used.ToArray();
        }
        if(folder!=null && Rules.Any(r=>r.ArchiveSeconds>0)){
            using var sha=System.Security.Cryptography.SHA256.Create();
            fingerprint=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(ProjectFiles.Snapshot(project))));
            var archive=Path.Combine(folder,"archive");
            try{
                int remaining=50000;
                int days=ValueArchive.Days(archive);
                var cutoff=days==0?DateTime.MinValue:DateTime.UtcNow.AddDays(-days);
                foreach(var session in ValueArchive.List(archive).Where(s=>s.Last>=cutoff).Take(100)){
                    var marker=Path.Combine(archive,"values-"+session.Id+".project");
                    if(!File.Exists(marker)||new FileInfo(marker).Length>128||File.ReadAllText(marker)!=fingerprint)continue;
                    var data=ValueArchive.Read(session,out _);
                    foreach(var pair in data){
                        if(!previous.TryGetValue(pair.Key,out var list))previous[pair.Key]=list=new();
                        foreach(var p in pair.Value.OrderByDescending(p=>p.Time).Take(remaining)){
                            var quality=p.Quality==((StatusCode)StatusCodes.Good).ToString()
                                ?StatusCodes.Good:StatusCodes.BadNoData;
                            list.Add(new HistoricPoint(p.Time,p.Value,quality));remaining--;
                        }
                    }
                    if(remaining==0)break;
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){RetentionError=e.Message;}
        }
        if (folder!=null) FilePath=Path.Combine(folder,"events",$"events-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");
    }

    internal void Sample(int device,int tag,object value,StatusCode quality)
    {
        if (!inputs.TryGetValue((device,tag),out var input)) return;
        lock (gate)
        {
            if (!Update(input,value,quality)) return;
            foreach (var i in input.Users) Evaluate(i);
        }
    }

    private static bool Update(Input input, object value, StatusCode quality)
    {
        if (value==null && StatusCode.IsGood(quality)) quality=StatusCodes.BadNoCommunication;
        var number=StatusCode.IsGood(quality) ? Convert.ToDouble(value,CultureInfo.InvariantCulture) : 0;
        if (!TagProcessing.Finite(number)) quality=StatusCodes.BadOutOfRange;
        if (quality.Equals(input.Quality) && input.Value.Equals(number)) return false;
        input.Value=number;
        input.Quality=quality;
        return true;
    }

    // A single device reply is one sample, even when both operands changed.
    internal void SampleBlock(int device, List<(int tag,object value,StatusCode quality)> block)
    {
        lock (gate)
        {
            var changed=new HashSet<int>();
            foreach (var s in block)
                if (inputs.TryGetValue((device,s.tag),out var input) && Update(input,s.value,s.quality))
                    changed.UnionWith(input.Users);
            foreach (var i in changed) Evaluate(i);
        }
    }

    private void Evaluate(int i)
    {
        var r=Rules[i];
        StatusCode q=StatusCodes.Good;
        foreach (var input in dependencies[i])
        {
            if (StatusCode.IsGood(q) || StatusCode.IsBad(input.Quality)) q=input.Quality;
            if (StatusCode.IsBad(q)) break;
        }
        var n=StatusCode.IsGood(q) ? functions[i]() : double.NaN;
        if (StatusCode.IsGood(q) && !TagProcessing.Finite(n)) q=StatusCodes.BadOutOfRange;
        var output=outputs[i];
        var previous=output.Alarm;
        var priorQuality=output.Quality;
        double? result=StatusCode.IsGood(q) ? n : (double?)null;
        if (priorQuality.Equals(q) && output.Value==result) return;
        output.Value=result;
        output.Quality=q;
        output.Time=DateTime.UtcNow;
        if (result.HasValue)
        {
            if (n>=r.High) output.Alarm="High";
            else if (n<=r.Low) output.Alarm="Low";
            else if (!(previous=="High" && n>r.High-r.Hysteresis || previous=="Low" && n<r.Low+r.Hysteresis))
                output.Alarm="Normal";
        }
        if (!priorQuality.Equals(q) && (!StatusCode.IsGood(q) || priorQuality!=StatusCodes.BadWaitingForInitialData))
            Record(r,output,StatusCode.IsGood(q) ? "Restored" : "Quality");
        if (previous!=output.Alarm)
        {
            output.AlarmId=output.Alarm=="Normal" ? 0 : ++alarmSequence;
            output.AcknowledgedBy=null;
            Record(r,output,output.Alarm=="Normal" ? "Clear" : "Alarm");
        }
        Changed?.Invoke(i,output);
    }

    internal bool Acknowledge(int index,long id,string user)
    {
        lock (gate)
        {
            if (index<0 || index>=outputs.Length || id==0 || string.IsNullOrWhiteSpace(user)) return false;
            var v=outputs[index];
            if (v.AlarmId!=id || v.AcknowledgedBy!=null || !StatusCode.IsGood(v.Quality)) return false;
            v.AcknowledgedBy=user;
            Record(Rules[index],v,"Ack",user);
            return true;
        }
    }

    private void Record(Calculation rule, Output output, string kind,string user=null)
    {
        var entry=new Entry { Time=user==null ? output.Time : DateTime.UtcNow, Name=rule.Name, Kind=kind, State=output.Alarm, Operator=user,
            Value=output.Value, Quality=output.Quality.ToString() };
        if (journal.Count==2000) journal.Dequeue();
        journal.Enqueue(entry);
        revision++;
        if (FilePath==null) return;
        if (pending.Count==10000) { pending.Dequeue(); Dropped++; }
        pending.Enqueue(entry);
    }

    internal Output[] Values() { lock (gate) return outputs.Select(v=>v.Copy()).ToArray(); }
    internal Entry[] Events() { lock (gate) return journal.Reverse().ToArray(); }

    private readonly DateTime[] nextSample;
    private readonly Queue<Entry> samples=new();
    private int segment;
    private bool rotate;
    internal string ArchiveError { get; private set; }
    internal string RetentionError { get; private set; }
    private DateTime nextRetention;
    internal int MissedSamples { get; private set; }
    internal string ArchivePath(int part) => FilePath==null ? null :
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(FilePath)),"archive",
            "values-"+Path.GetFileNameWithoutExtension(FilePath).Substring(7)+"."+part+".csv");
    internal Entry[] Samples() { lock (gate) return samples.Reverse().ToArray(); }
    private long sampleRevision;
    internal long SampleRevision { get { lock (gate) return sampleRevision; } }

    private readonly string fingerprint;
    private bool marked;
    private readonly Dictionary<string,List<HistoricPoint>> previous=new();
    internal readonly struct HistoricPoint
    {
        internal readonly DateTime Time;
        internal readonly double? Value;
        internal readonly StatusCode Quality;
        internal HistoricPoint(DateTime time,double? value,StatusCode quality)
        {Time=time;Value=value;Quality=quality;}
    }
    private readonly Dictionary<string,List<HistoricPoint>>[] segments={new(),new()};
    internal HistoricPoint[] History(string name)
    {
        HistoricPoint[] snapshot;
        lock(segments)
            snapshot=segments.Where(s=>s.ContainsKey(name)).SelectMany(s=>s[name]).ToArray();
        if(previous.TryGetValue(name,out var old))snapshot=snapshot.Concat(old).ToArray();
        Array.Sort(snapshot,(a,b)=>a.Time.CompareTo(b.Time));
        return snapshot;
    }
    private void Archive(DateTime now)
    {
        if (FilePath==null) return;
        if (now>=nextRetention)
        {
            nextRetention=now.AddHours(1);
            try {
                ValueArchive.Expire(Path.GetDirectoryName(ArchivePath(0)),now,ArchivePath(0));
                RetentionError=null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { RetentionError=ex.Message; }
        }
        List<Entry> batch=null;
        lock (gate)
        {
            for (int i=0;i<Rules.Length;i++)
            {
                var rule=Rules[i];
                if (rule.ArchiveSeconds==0 || now<nextSample[i]) continue;
                nextSample[i]=now.AddSeconds(rule.ArchiveSeconds);
                var v=outputs[i];
                var entry=new Entry { Time=now,Name=rule.Name,Kind="Sample",State=v.Alarm,
                    SampleStatus=v.Quality,Quality=v.Quality.ToString(),Value=v.Value,Operator=v.AcknowledgedBy,Low=rule.Low,High=rule.High };
                (batch??=new List<Entry>()).Add(entry);
                if (samples.Count==2000) samples.Dequeue();
                samples.Enqueue(entry);
                sampleRevision++;
            }
        }
        if (batch==null) return;
        int written=0;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ArchivePath(0)));
            if(!marked && fingerprint!=null){
                var path=ArchivePath(0);
                File.WriteAllText(path.Substring(0,path.Length-6)+".project",fingerprint);
                marked=true;
            }
            var encoding=new UTF8Encoding(true);
            while (written<batch.Count)
            {
                using var stream=new FileStream(ArchivePath(segment),rotate ? FileMode.Create : FileMode.Append,
                    FileAccess.Write,FileShare.Read);
                if(rotate)lock(segments)segments[segment].Clear();
                rotate=false;
                using var writer=new StreamWriter(stream,encoding);
                long size=stream.Length;
                if (size==0)
                {
                    writer.WriteLine(Entry.SampleHeader);
                    size=encoding.GetByteCount(Entry.SampleHeader+Environment.NewLine)+3;
                }
                int end=written;
                while (end<batch.Count)
                {
                    var line=batch[end].SampleCsv();
                    size+=encoding.GetByteCount(line)+Environment.NewLine.Length;
                    if (size>8*1024*1024) break;
                    writer.WriteLine(line);
                    end++;
                }
                writer.Flush();
                lock(segments)
                {
                    var index=segments[segment];
                    for(int k=written;k<end;k++)
                    {
                        var point=batch[k];
                        if(!index.TryGetValue(point.Name,out var series)) index[point.Name]=series=new();
                        series.Add(new HistoricPoint(point.Time,point.Value,point.SampleStatus));
                    }
                }
                written=end;
                if (written<batch.Count) { segment=1-segment; rotate=true; }
            }
            ArchiveError=null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ArchiveError=ex.Message;
            MissedSamples+=batch.Count-written;
        }
    }

    // Called only by the diagnostics task, then once more after the polling workers stop.
    internal void Flush() => Flush(DateTime.UtcNow);
    internal void Flush(DateTime now)
    {
        Archive(now);
        Entry[] entries;
        lock (gate)
        {
            if (pending.Count==0) return;
            entries=pending.ToArray();
            pending.Clear();
        }
        int written=0;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            using var stream=new FileStream(FilePath,FileMode.Append,FileAccess.Write,FileShare.ReadWrite);
            using var writer=new StreamWriter(stream,new UTF8Encoding(true));
            if (stream.Length==0) writer.WriteLine(Entry.Header);
            foreach (var e in entries) writer.WriteLine(e.Csv());
            writer.Flush();
            written=entries.Length;
            DiskError=null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (gate)
            {
                DiskError=ex.Message;
                var retry=entries.Skip(written).Concat(pending).ToArray();
                pending.Clear();
                var skip=Math.Max(0,retry.Length-10000);
                Dropped+=skip;
                foreach (var e in retry.Skip(skip)) pending.Enqueue(e);
            }
        }
    }
}
