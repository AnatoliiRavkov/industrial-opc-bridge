using System;
using System.Collections.Generic;
using System.Linq;

namespace ModbusOpcServer;

internal sealed class ConnectionHistory
{
    internal const int Window=300;
    internal ConnectionJournal Journal;
    internal Action<int,DateTime,string> Changed;
    internal Action<DateTime,string,string> RouteChanged;
    internal enum Outcome { Success, ReplyError, NoResponse, Other }
    internal readonly struct Attempt
    {
        internal readonly DateTime Time;
        internal readonly double Ms;
        internal readonly Outcome Result;
        internal readonly bool Write;
        internal bool Replied=>Result==Outcome.Success || Result==Outcome.ReplyError;
        internal Attempt(DateTime time,double ms,Outcome result,bool write)
        { Time=time; Ms=ms; Result=result; Write=write; }
    }
    internal sealed class Interruption
    {
        internal bool Subscription,Initial;
        internal DateTime From;
        internal DateTime? Restored;
        internal string Reason;
        internal long Failures;
        internal Interruption Copy()=>(Interruption)MemberwiseClone();
    }
    internal sealed class View
    {
        internal long Revision,LogRevision,Completed,Unanswered,Rejected,Other;
        internal int Timeout,Retries,SlowCycles,Cycles;
        internal DateTime? Stopped;
        internal Attempt[] Samples;
        internal Interruption[] Interruptions;
        internal double? Min,Average,P95,Max;
        internal double? LastCycleMs,MeanCycleMs,MaxCycleMs,GoodPerSecond;
        internal string Advice()
        {
            string T(string ru,string en)=>UiLanguage.T(ru,en);
            var tips=new List<string>();
            int missing=Samples.Count(p=>p.Result==Outcome.NoResponse);
            if (Interruptions.Any(i=>!i.Restored.HasValue && i.Subscription))
                tips.Add(T("Проверьте соединение и настройки подписки.","Check the subscription connection and configuration."));
            if (missing>0)
                tips.Add(T($"Без ответа {missing} из {Samples.Length}. Проверьте доступность устройства и параметры канала.",
                    $"No response on {missing} of {Samples.Length} attempts. Check the device and link settings."));
            if (missing>0 && Retries>0)
                tips.Add(T($"Учитывайте повторы чтения ({Retries}) при расчёте времени цикла.",
                    $"Allow for read retries ({Retries}) in the cycle budget."));
            if (Samples.Any(p=>p.Result==Outcome.ReplyError))
                tips.Add(T("Устройство ответило с ошибкой. Проверьте адреса, типы и права доступа.",
                    "Device returned an error. Check addresses, types and access rights."));
            if (Samples.Any(p=>p.Result==Outcome.Other))
                tips.Add(T("Проверьте последнюю ошибку драйвера.","Review the last driver error."));
            if (Cycles>=10 && SlowCycles*10>=Cycles)
                tips.Add(T($"Пропущен срок опроса в {SlowCycles} из {Cycles} циклов. Увеличьте период медленных групп или объедините соседние чтения.",
                    $"Missed deadline in {SlowCycles} of {Cycles} cycles. Increase slow group periods or combine adjacent reads."));
            if (Cycles>=10 && SlowCycles*10>=Cycles && MeanCycleMs.HasValue)
                tips.Add(T($"При выборе периода учтите среднее время работы {MeanCycleMs:0.##} мс и пик {MaxCycleMs:0.##} мс.",
                    $"Allow for an average processing time of {MeanCycleMs:0.##} ms and a peak of {MaxCycleMs:0.##} ms."));
            if (Timeout>0 && Samples.Count(p=>p.Replied)>=10 && P95>=Timeout*0.8)
                tips.Add(T($"P95 близок к тайм-ауту {Timeout} мс или выше. Проверьте время подключения и запас тайм-аута.",
                    $"P95 is near or above the {Timeout} ms timeout. Check connection delays and timeout margin."));
            if (tips.Count==0) return Samples.Length<10 ?
                T("Для оценки опроса нужно 10 операций. Для подписок смотрите журнал и уведомления.",
                    "Poll analysis needs 10 operations. For subscriptions see the log and notifications.") :
                T("По последним операциям менять опрос не требуется.","Recent operations suggest no polling changes.");
            return string.Join(" ",tips);
        }
    }
    private readonly object gate=new();
    private readonly Queue<Attempt> samples=new();
    private readonly Queue<(bool late,double ms)> cycles=new();
    private double? lastCycleMs,goodPerSecond;
    private long goodValues;
    private long rateStart=System.Diagnostics.Stopwatch.GetTimestamp();
    internal void GoodValue() => System.Threading.Interlocked.Increment(ref goodValues);

    internal void UpdateRate(long timestamp)
    {
        lock (gate)
        {
            if (stopped.HasValue) return;
            double seconds=(timestamp-rateStart)/(double)System.Diagnostics.Stopwatch.Frequency;
            if (seconds<0.9) return;
            rateStart=timestamp;
            var rate=System.Threading.Interlocked.Exchange(ref goodValues,0)/seconds;
            if (goodPerSecond!=rate) { goodPerSecond=rate; revision++; }
        }
    }

    internal (double? ms,double? rate,int late,int count) Performance()
    {
        lock (gate) return (lastCycleMs,goodPerSecond,slowCycles,cycles.Count);
    }
    private readonly Queue<Interruption> closed=new();
    private readonly Interruption[] active=new Interruption[2];
    private readonly bool[] seen=new bool[2];
    private long revision,logRevision,completed,unanswered,rejected,other;
    private int slowCycles;
    private readonly int timeout,retries;
    private DateTime? stopped;
    internal ConnectionHistory(DeviceConfiguration device=null)
    {
        timeout=device?.TimeoutMs ?? 0;
        retries=device?.ReadRetries ?? 0;
    }
    internal long Revision { get { lock (gate) return revision; } }
    internal void Record(DateTime time,double ms,Exception error,bool write)
    {
        var result=error==null ? Outcome.Success : Drivers.IsDeviceReplyError(error) ? Outcome.ReplyError :
            Drivers.IsCommunicationError(error) ? Outcome.NoResponse : Outcome.Other;
        lock (gate)
        {
            if (stopped.HasValue) return;
            if (samples.Count==Window) samples.Dequeue();
            samples.Enqueue(new Attempt(time,ms,result,write));
            completed++;
            if (result==Outcome.NoResponse) unanswered++;
            if (result==Outcome.ReplyError) rejected++;
            if (result==Outcome.Other) other++;
            if (result!=Outcome.Other) Transition(0,time,result==Outcome.NoResponse ? error.GetBaseException().Message : null);
            revision++;
        }
    }
    internal void Subscription(DateTime time,string error)
    {
        lock (gate)
        {
            if (stopped.HasValue) return;
            Transition(1,time,error);
            revision++;
        }
    }
    private void Transition(int channel,DateTime time,string error)
    {
        if (error!=null)
        {
            if (active[channel]==null)
            {
                logRevision++;
                Changed?.Invoke(channel,time,error);
            }
            active[channel]??=new Interruption { From=time,Reason=error,Subscription=channel==1,Initial=!seen[channel] };
            active[channel].Failures++;
            return;
        }
        if (!seen[channel] || active[channel]!=null) Changed?.Invoke(channel,time,null);
        seen[channel]=true;
        if (active[channel]==null) return;
        var item=active[channel];
        logRevision++;
        item.Restored=time;
        if (closed.Count==200) closed.Dequeue();
        closed.Enqueue(item);
        active[channel]=null;
    }
    internal void Cycle(bool late,double ms=0)
    {
        lock (gate)
        {
            if (stopped.HasValue) return;
            if (cycles.Count==Window && cycles.Dequeue().late) slowCycles--;
            cycles.Enqueue((late,ms));
            lastCycleMs=ms;
            if (late) slowCycles++;
            revision++;
        }
    }
    internal void Stop(DateTime time) { lock (gate) { stopped??=time; goodPerSecond=null; revision++; } }
    internal View Snapshot()
    {
        View view;
        lock (gate)
        {
            view=new View { Revision=revision,LogRevision=logRevision,Completed=completed,Unanswered=unanswered,Rejected=rejected,Other=other,
                Timeout=timeout,Retries=retries,SlowCycles=slowCycles,Cycles=cycles.Count,Stopped=stopped,
                GoodPerSecond=goodPerSecond,LastCycleMs=lastCycleMs,
                MeanCycleMs=cycles.Count==0 ? null : cycles.Average(c=>c.ms),
                MaxCycleMs=cycles.Count==0 ? null : cycles.Max(c=>c.ms),
                Samples=samples.ToArray(),Interruptions=closed.Concat(active.Where(i=>i!=null)).Select(i=>i.Copy()).ToArray() };
        }
        var ms=view.Samples.Where(p=>p.Replied).Select(p=>p.Ms).OrderBy(n=>n).ToArray();
        if (ms.Length>0)
        {
            view.Min=ms[0]; view.Average=ms.Average(); view.Max=ms[ms.Length-1];
            view.P95=ms[(int)Math.Ceiling(ms.Length*0.95)-1];
        }
        view.Interruptions=view.Interruptions.OrderByDescending(i=>i.From).ToArray();
        return view;
    }
}
