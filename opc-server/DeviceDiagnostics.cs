using System;
using System.Diagnostics;

namespace ModbusOpcServer;

internal sealed class DeviceDiagnostics
{
    internal volatile PollRun[] Plan = System.Array.Empty<PollRun>();
    internal sealed class Recovery
    {
        internal readonly int Retries,Delay;
        internal Recovery(int retries,int delay) { Retries=retries; Delay=delay; }
    }
    internal readonly Recovery PlannedRecovery;
    internal readonly bool SubscriptionOnly;
    private volatile Recovery recovery;
    internal Recovery CurrentRecovery=>recovery;
    internal bool ChangeRecovery(int retries,int delay)
    {
        lock(gate)
        {
            if(stopped || retries<0 || retries>5 || delay<0 || delay>60000 ||
               (SubscriptionOnly && retries!=PlannedRecovery.Retries))return false;
            recovery=new Recovery(retries,delay);
            return true;
        }
    }
    internal readonly TagMetrics[] Metrics;
    internal readonly System.Threading.SemaphoreSlim ScheduleChanged=new(0,1);
    private volatile bool changed;
    internal bool SetPeriod(PollRun group,int? period)
    {
        lock(gate)
        {
            if(stopped || !group.Editable || period<10 || period>3600000 || Array.IndexOf(Plan,group)<0) return false;
            foreach(var run in Plan)
                if(run.Editable && string.Equals(run.Group,group.Group,StringComparison.OrdinalIgnoreCase) && run.Period==group.Period)
                    run.Requested=period??run.Period;
            changed=true;
            if(ScheduleChanged.CurrentCount==0) ScheduleChanged.Release();
            return true;
        }
    }
    internal void ApplyPeriods(int[] periods,long[] due)
    {
        if(!changed)return;
        lock(gate)
        {
            var runs=Plan;
            for(int i=0;i<runs.Length;i++)
            {
                int next=runs[i].Requested;
                if(periods[i]==next)continue;
                if(due[i]!=0)due[i]+=next-periods[i];
                periods[i]=next;
            }
            changed=false;
        }
    }
    internal readonly ConnectionHistory History;
    public DeviceDiagnostics() : this(null) { }
    internal DeviceDiagnostics(DeviceConfiguration device)
    {
        PlannedRecovery=recovery=new Recovery(device?.ReadRetries??0,device?.ReconnectDelayMs??1000);
        SubscriptionOnly=device?.Mode==SiemensUaDriver.Protocol && device.SiemensUaSubscribe;
        Metrics=Array.ConvertAll(device?.Tags??Array.Empty<TagConfiguration>(),t=>new TagMetrics(t,TagCodec.Resolve(device,t) is not (TagDataType.Boolean or TagDataType.String)));
        History=new ConnectionHistory(device);
        route=device?.Backup==null ? "Single" : "Waiting";
    }
    private string route,lastActive="Primary",primaryError="";
    private long switches,primaryFailures;
    internal enum Preference { Auto, Primary, Backup }
    private Preference preference;
    private long requestId;
    private bool stopped,checking;
    private string probeError="";
    internal (Preference mode,long version,bool enabled,bool pending,string error) ControlState()
    {
        lock (gate) return (preference,requestId,!stopped && route!="Single",checking,probeError);
    }
    internal bool Request(Preference value)
    {
        lock (gate)
        {
            if (stopped || route=="Single") return false;
            preference=value;
            requestId++;
            checking=false;
            probeError="";
            return true;
        }
    }
    internal void StopRouting()
    {
        lock (gate) { stopped=true; checking=false; requestId++; }
    }
    internal void ProbeState(long version,bool pending,string error="")
    {
        lock (gate)
        {
            if (stopped || requestId!=version) return;
            checking=pending;
            probeError=error;
        }
    }
    internal bool SetRoute(string value,string reason="Failover",long? version=null)
    {
        lock (gate)
        {
            if (stopped || (version.HasValue && requestId!=version.Value)) return false;
            if (value=="Primary" || value=="Backup")
            {
                if (value!=lastActive)
                {
                    switches++;
                    History.RouteChanged?.Invoke(DateTime.UtcNow,value,reason);
                }
                lastActive=value;
                probeError="";
            }
            route=value;
            return true;
        }
    }
    internal void PrimaryError(Exception ex)
    {
        lock (gate) { primaryError=ex.GetBaseException().Message; primaryFailures++; }
    }
    internal (string route,long switches,long failures,string error) Route()
    {
        lock (gate) return (route,switches,primaryFailures,primaryError);
    }
    private readonly object gate = new();
    private long reads, writes, errors;
    private long responses, reconnects;
    private long finsSent;
    private DateTime? lastSuccess;
    private long lastDuration;
    private string lastError;
    private int s7Tags;
    private long s7Requests, s7PreviousRequests, s7CycleRequests;
    private double s7CycleMs;
    private readonly System.Collections.Generic.List<string> s7Fallbacks = new();

    internal void SetS7Tags(int count) { lock (gate) s7Tags = count; }
    private int lastPdu;
    private long requestedBytes,capacityBytes,splitRequests;
    internal void S7Request(int pdu,int count,bool continuation)
    {
        lock(gate)
        {
            lastPdu=pdu;
            s7Requests++;
            requestedBytes+=count;
            capacityBytes+=Math.Max(1,pdu-18);
            if(continuation)splitRequests++;
        }
    }
    internal (int pdu,long requested,long capacity,long extra) S7Payload()
    {
        lock(gate)return (lastPdu,requestedBytes,capacityBytes,splitRequests);
    }
    internal void S7Fallback(string address) { lock (gate) s7Fallbacks.Add(address); }
    internal void CompleteS7Cycle(double elapsedMs)
    {
        lock (gate)
        {
            s7CycleRequests = s7Requests - s7PreviousRequests;
            s7PreviousRequests = s7Requests;
            s7CycleMs = elapsedMs;
        }
    }
    internal (int tags, long requests, string[] fallbacks, long cycleRequests, double cycleMs) S7Snapshot()
    {
        lock (gate) return (s7Tags, s7Requests, s7Fallbacks.ToArray(), s7CycleRequests, s7CycleMs);
    }

    private string reportState;
    private DateTime? lastReport;
    private long reports, badReports;

    internal void SetReportState(string value)
    {
        lock (gate) reportState = value;
    }

    internal void ReportReceived(bool bad = false)
    {
        lock (gate)
        {
            lastReport = DateTime.Now;
            reports++;
            if (bad) badReports++;
        }
    }

    internal (string state, DateTime? timestamp, long count, long bad) ReportSnapshot()
    {
        lock (gate) return (reportState, lastReport, reports, badReports);
    }
    private string state = UiLanguage.T("Ожидание", "Waiting");

    internal void FinsDatagramSent() => System.Threading.Interlocked.Increment(ref finsSent);

    internal long FinsSent => System.Threading.Interlocked.Read(ref finsSent);

    internal void Reconnecting()
    {
        lock (gate) reconnects++;
    }

    internal long Start(bool write)
    {
        lock (gate)
        {
            if (write) writes++;
            else reads++;
        }
        return Stopwatch.GetTimestamp();
    }

    internal void Complete(long started, Exception error,bool write=false)
    {
        var elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        History.Record(DateTime.UtcNow,elapsed,error,write);
        lock (gate)
        {
            lastDuration = (long)Math.Round(elapsed);
            if (error == null || Drivers.IsDeviceReplyError(error)) responses++;
            if (error == null)
            {
                state = UiLanguage.T("На связи", "Connected");
                lastSuccess = DateTime.Now;
            }
            else
            {
                errors++;
                lastError = error.GetBaseException().Message;
                state = error is FinsReplyException ? UiLanguage.T("Ответ с ошибкой FINS", "FINS error response")
                    : error is McReplyException ? UiLanguage.T("Ответ с ошибкой MC/SLMP", "MC/SLMP error response")
                    : error is ModbusReplyException ? UiLanguage.T("Исключение Modbus", "Modbus exception") : UiLanguage.T("Ошибка связи", "Communication error");
            }
        }
    }

    internal (long reads, long writes, long errors, long duration, DateTime? success, string state, string lastError, long responses, long reconnects) Snapshot()
    {
        lock (gate) return (reads, writes, errors, lastDuration, lastSuccess, state, lastError, responses, reconnects);
    }
}
