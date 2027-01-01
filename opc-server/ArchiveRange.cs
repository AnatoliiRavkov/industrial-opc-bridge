using System;
using System.Collections.Generic;
using SamplePoint=ModbusOpcServer.ValueArchive.Point;

namespace ModbusOpcServer;

// Indices refer to the original sorted archive. Both time boundaries are inclusive.
internal sealed class ArchiveRange
{
    internal readonly List<SamplePoint> Points;
    internal readonly long From,To;
    internal readonly int First,Limit,Valid;
    internal readonly double? Min,Max,Mean;

    internal ArchiveRange(List<SamplePoint> points,long from,long to)
    {
        if (to<from) throw new ArgumentOutOfRangeException(nameof(to));
        Points=points;
        From=from;
        To=to;
        First=Bound(from,false);
        Limit=Bound(to,true);
        double min=double.PositiveInfinity,max=double.NegativeInfinity;
        for (int i=First;i<Limit;i++)
        {
            if (!(points[i].Value is double n)) continue;
            min=Math.Min(min,n);
            max=Math.Max(max,n);
            Valid++;
        }
        if (Valid==0) return;
        Min=min;
        Max=max;
        // Scale before addition so finite extremes do not overflow the sum.
        double scale=Math.Max(Math.Abs(min),Math.Abs(max)),sum=0,correction=0;
        if (scale>0)
            for (int i=First;i<Limit;i++)
            {
                if (!(points[i].Value is double n)) continue;
                var v=n/scale;
                var next=sum+v;
                correction+=Math.Abs(sum)>=Math.Abs(v) ? (sum-next)+v : (v-next)+sum;
                sum=next;
            }
        Mean=scale*((sum+correction)/Valid);
    }

    private int Bound(long ticks,bool after)
    {
        int lo=0,hi=Points.Count;
        while (lo<hi)
        {
            int mid=lo+(hi-lo)/2;
            var value=Points[mid].Time.Ticks;
            if (value<ticks || (after && value==ticks)) lo=mid+1;
            else hi=mid;
        }
        return lo;
    }

    internal SamplePoint? Nearest(long elapsed)
    {
        if (First==Limit || elapsed<0 || elapsed>To-From) return null;
        var ticks=From+elapsed;
        int i=Bound(ticks,false);
        if (i==Limit || (i>First && ticks-Points[i-1].Time.Ticks<=Points[i].Time.Ticks-ticks)) i--;
        return Points[i];
    }
}
