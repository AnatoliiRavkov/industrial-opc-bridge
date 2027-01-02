using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModbusOpcServer;

internal static class ValueArchive
{
    private static readonly Regex FileName=new(@"\Avalues-(\d{8}-\d{6}-[a-f0-9]{32})\.[01]\.csv\z");
    internal sealed class Session
    {
        internal string Id;
        internal string[] Paths;
        internal Snapshot Result;
        internal DateTime Last;
        public override string ToString() => Result!=null ? Id : $"{Last.ToLocalTime():yyyy-MM-dd HH:mm:ss}   ·   {Id.Substring(16,8)}";
    }
    internal readonly struct Point
    {
        internal readonly DateTime Time;
        internal readonly double? Value;
        internal readonly string Quality;
        internal readonly string SessionId;
        internal Point(DateTime time,double? value,string quality,string sessionId=null)
        { Time=time; Value=value; Quality=quality; SessionId=sessionId; }
    }
    internal static Session[] List(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<Session>();
        return new DirectoryInfo(folder).EnumerateFiles("values-*.csv")
            .Where(f=>FileName.IsMatch(f.Name) && (f.Attributes & FileAttributes.ReparsePoint)==0)
            .GroupBy(f=>FileName.Match(f.Name).Groups[1].Value)
            .Select(g=>new Session { Id=g.Key,Paths=g.Select(f=>f.FullName).ToArray(),Last=g.Max(f=>f.LastWriteTimeUtc) })
            .OrderByDescending(s=>s.Last).ToArray();
    }
    internal sealed class Snapshot
    {
        internal readonly Dictionary<string,(double? Low,double? High)> Limits=new();
        internal readonly Dictionary<(string Session,string Tag),(double? Low,double? High)> BySession=new();
        internal readonly HashSet<string> DifferentLimits=new();
        internal int MatchedSessions;
        internal Dictionary<string,List<Point>> Data;
        internal int Skipped;
        internal readonly Dictionary<string,(long Length,DateTime Modified,string First)> Files=new();
    }
    internal static Dictionary<string,List<Point>> Read(Session session,out int skipped)
    {
        var result=ReadChanges(session,null);
        skipped=result.Skipped;
        return result.Data;
    }
    // Track both rotating segments. Rebuild the snapshot if a segment was overwritten.
    internal static Snapshot Refresh(Session session,Snapshot previous)
    {
        var folder=Path.GetDirectoryName(session.Paths[0]);
        var paths=new[]{0,1}.Select(i=>Path.Combine(folder,$"values-{session.Id}.{i}.csv"))
            .Where(p=>File.Exists(p) && (File.GetAttributes(p)&FileAttributes.ReparsePoint)==0).ToArray();
        if (paths.Length==0) throw new FileNotFoundException(session.Id);
        return ReadChanges(new Session { Id=session.Id,Paths=paths },previous);
    }
    internal static Snapshot ReadChanges(Session session,Snapshot previous,DateTime? from=null,DateTime? until=null,
        System.Threading.CancellationToken cancellation=default)
    {
        if (previous!=null && previous.Files.Keys.Except(session.Paths).Any()) previous=null;
        int skipped=previous?.Skipped ?? 0;
        var snapshot=new Snapshot();
        if (previous!=null)
            foreach (var pair in previous.Limits) snapshot.Limits.Add(pair.Key,pair.Value);
        var result=new Dictionary<string,List<Point>>(StringComparer.Ordinal);
        foreach (var path in session.Paths)
        {
            var modified=File.GetLastWriteTimeUtc(path);
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            long length=stream.Length;
            if (length>8*1024*1024) throw new InvalidDataException(path);
            if (previous!=null && previous.Files.TryGetValue(path,out var unchanged) &&
                unchanged.Modified==modified && unchanged.Length==length)
            {
                snapshot.Files.Add(path,unchanged);
                continue;
            }
            if (previous!=null && length>0)
            {
                stream.Position=length-1;
                if (stream.ReadByte()!='\n') throw new IOException(UiLanguage.T("Запись архива не завершена.","Incomplete archive record."));
                stream.Position=0;
            }
            using var reader=new StreamReader(stream);
            var header=reader.ReadLine();
            bool withLimits=header==CalculationEngine.Entry.SampleHeader;
            if (!withLimits && header!=CalculationEngine.Entry.Header) throw new InvalidDataException(path);
            string first=reader.ReadLine(),line=first;
            if (previous!=null && previous.Files.TryGetValue(path,out var old))
            {
                if (length<=old.Length || first!=old.First) return ReadChanges(session,null);
                reader.DiscardBufferedData();
                stream.Position=old.Length-1;
                if (stream.ReadByte()!='\n') return ReadChanges(session,null);
                line=reader.ReadLine();
            }
            snapshot.Files.Add(path,(length,modified,first));
            for (;line!=null;line=reader.ReadLine())
            {
                cancellation.ThrowIfCancellationRequested();
                var fields=line.Split(new[]{';'},7);
                if (fields.Length!=7 || fields[2]!="Sample" || fields[1]=="" ||
                    !DateTime.TryParseExact(fields[0],"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var time)
                    || time.Kind!=DateTimeKind.Utc) { skipped++; continue; }
                if (time<from || time>=until) continue;
                double? value=null;
                if (fields[4]!="")
                {
                    if (!double.TryParse(fields[4],NumberStyles.Float,CultureInfo.InvariantCulture,out var n)
                        || !TagProcessing.Finite(n)) { skipped++; continue; }
                    value=n;
                }
                if (withLimits && !snapshot.Limits.ContainsKey(fields[1]))
                {
                    // The quoted operator field may itself contain semicolons.
                    var tail=fields[6];
                    int high=tail.LastIndexOf(';');
                    int low=high>0 ? tail.LastIndexOf(';',high-1) : -1;
                    if (low>=0)
                    {
                        double? Parse(string s)=>double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var v)
                            && TagProcessing.Finite(v) ? v : (double?)null;
                        snapshot.Limits.Add(fields[1],(Parse(tail.Substring(low+1,high-low-1)),Parse(tail.Substring(high+1))));
                    }
                }
                if (!result.TryGetValue(fields[1],out var list)) result.Add(fields[1],list=new List<Point>());
                list.Add(new Point(time,value,fields[5],session.Id));
            }
            if (stream.Length!=length || modified!=File.GetLastWriteTimeUtc(path))
                throw new IOException(UiLanguage.T("Архив обновляется. Повторите чтение.","Archive changed while reading. Retry."));
        }
        if (previous!=null && result.Count==0 && skipped==previous.Skipped &&
            snapshot.Files.Count==previous.Files.Count && snapshot.Files.All(f=>previous.Files.TryGetValue(f.Key,out var before) && before==f.Value))
            return previous;
        snapshot.Skipped=skipped;
        snapshot.Data=previous==null ? new Dictionary<string,List<Point>>(StringComparer.Ordinal) :
            new Dictionary<string,List<Point>>(previous.Data,StringComparer.Ordinal);
        foreach (var pair in result)
        {
            var list=pair.Value;
            list.Sort((a,b)=>a.Time.CompareTo(b.Time));
            if (snapshot.Data.TryGetValue(pair.Key,out var prior))
            {
                var merged=new List<Point>(prior.Count+list.Count);
                merged.AddRange(prior);
                merged.AddRange(list);
                if (prior[prior.Count-1].Time>list[0].Time) merged.Sort((a,b)=>a.Time.CompareTo(b.Time));
                list=merged;
            }
            snapshot.Data[pair.Key]=list;
        }
        return snapshot;
    }
    private static string Setting(string folder)=>Path.Combine(folder,"retention-days.txt");
    internal static int Days(string folder)
    {
        if (!File.Exists(Setting(folder))) return 0;
        if (!int.TryParse(File.ReadAllText(Setting(folder)),out var days) || days<0 || days>3650)
            throw new InvalidDataException(Setting(folder));
        return days;
    }
    internal static void SaveDays(string folder,int days)
    {
        if (days<0 || days>3650) throw new ArgumentOutOfRangeException(nameof(days));
        Directory.CreateDirectory(folder);
        if ((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) throw new IOException(folder);
        var setting=Setting(folder);
        if (File.Exists(setting) && (File.GetAttributes(setting)&FileAttributes.ReparsePoint)!=0) throw new IOException(setting);
        File.WriteAllText(setting,days.ToString(CultureInfo.InvariantCulture));
    }
    internal static void Expire(string folder,DateTime now,string active)
    {
        if (!Directory.Exists(folder) || (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) return;
        var days=Days(folder);
        if (days==0) return;
        var cutoff=now.AddDays(-days);
        foreach (var s in List(folder))
        {
            if (s.Last>=cutoff || s.Paths.Contains(active,StringComparer.OrdinalIgnoreCase)) continue;
            if (!s.Paths.All(path=>File.ReadLines(path).FirstOrDefault() is CalculationEngine.Entry.Header or CalculationEngine.Entry.SampleHeader)) continue;
            foreach (var path in s.Paths)
                if (File.GetLastWriteTimeUtc(path)<cutoff) File.Delete(path);
            if(!s.Paths.Any(File.Exists))File.Delete(Path.Combine(folder,"values-"+s.Id+".project"));
        }
    }
}
