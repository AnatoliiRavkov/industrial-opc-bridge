using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ModbusOpcServer;

internal static class ArchiveSearch
{
    internal static ValueArchive.Snapshot Combine(ValueArchive.Session[] sessions,DateTime from,DateTime until,
        CancellationToken cancellation=default,IProgress<int> progress=null)
    {
        if (from.Kind!=DateTimeKind.Utc || until.Kind!=DateTimeKind.Utc || until<=from)
            throw new ArgumentException(UiLanguage.T("Проверьте границы периода.","Check the time interval."));
        var result=new ValueArchive.Snapshot { Data=new() };
        int count=0,done=0;
        foreach (var session in sessions)
        {
            cancellation.ThrowIfCancellationRequested();
            var part=ValueArchive.ReadChanges(session,null,from,until,cancellation);
            result.Skipped+=part.Skipped;
            if (part.Data.Count!=0) result.MatchedSessions++;
            foreach (var pair in part.Data)
            {
                string name=pair.Key;
                count+=pair.Value.Count;
                if (count>400000)
                    throw new InvalidDataException(UiLanguage.T("Больше 400 000 отсчётов. Сократите период или число сеансов.",
                        "Over 400,000 samples. Select a shorter interval or fewer sessions."));
                part.Limits.TryGetValue(name,out var limits);
                result.BySession.Add((session.Id,name),limits);
                if (!result.Data.TryGetValue(name,out var list))
                {
                    result.Data.Add(name,list=new List<ValueArchive.Point>());
                    result.Limits.Add(name,limits);
                }
                else if (result.Limits.TryGetValue(name,out var prior) && prior!=limits)
                {
                    result.Limits.Remove(name);
                    result.DifferentLimits.Add(name);
                }
                list.AddRange(pair.Value);
            }
            progress?.Report(++done);
        }
        foreach (var list in result.Data.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            list.Sort((a,b)=>a.Time!=b.Time ? a.Time.CompareTo(b.Time) : string.CompareOrdinal(a.SessionId,b.SessionId));
        }
        return result;
    }

    internal sealed class Hit
    {
        internal string Name,Session,Period,Side;
        internal DateTime First,Last;
        internal double Threshold,Peak;
        internal int Count;
    }

    // Consecutive out-of-limit samples, independent of acknowledgement or hysteresis.
    internal static IEnumerable<Hit> Find(ValueArchive.Snapshot snapshot,string tag,ArchiveRange range,string period)
    {
        var open=new Dictionary<string,Hit>();
        for (int i=range.First;i<range.Limit;i++)
        {
            var p=range.Points[i];
            string id=p.SessionId ?? "";
            if (!snapshot.BySession.TryGetValue((id,tag),out var limits)) snapshot.Limits.TryGetValue(tag,out limits);
            string side=p.Value>=limits.High ? "High" : p.Value<=limits.Low ? "Low" : null;
            if (open.TryGetValue(id,out var hit) && hit.Side!=side)
            {
                open.Remove(id);
                yield return hit;
                hit=null;
            }
            if (side==null) continue;
            if (hit==null)
            {
                hit=new Hit { Name=tag,Period=period,Session=id,Side=side,First=p.Time,Peak=p.Value.Value,
                    Threshold=side=="High" ? limits.High.Value : limits.Low.Value };
                open.Add(id,hit);
            }
            hit.Last=p.Time;
            hit.Count++;
            hit.Peak=side=="High" ? Math.Max(hit.Peak,p.Value.Value) : Math.Min(hit.Peak,p.Value.Value);
        }
        foreach (var hit in open.Values) yield return hit;
    }
}
