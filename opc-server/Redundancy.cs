using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace ModbusOpcServer;

public sealed class BackupChannel
{
    public string Endpoint { get; set; }="";
    public int Port { get; set; }
    public byte? Unit { get; set; }
    public int CheckSeconds { get; set; }=30;
    public bool AllowWrites { get; set; }

    internal static bool Supported(string mode)=>mode is "TCP" or "S7" or McDriver.Protocol or "FINS/UDP"
        or LogixDriver.Protocol or BacnetIpDriver.Protocol;
    internal void Validate(DeviceConfiguration d)
    {
        if (!Supported(d.Mode) || (d.Mode=="FINS/UDP" && d.FinsLocalPort!=0))
            throw new FormatException(UiLanguage.T("Для этого режима резерв недоступен. Для FINS нужен автоматический локальный порт.",
                "Backup unavailable for this mode. FINS requires an automatic local port."));
        if (string.IsNullOrWhiteSpace(Endpoint) || Uri.CheckHostName(Endpoint)==UriHostNameType.Unknown ||
            Port<1 || Port>65535 || CheckSeconds<1 || CheckSeconds>3600)
            throw new FormatException(UiLanguage.T("Проверьте адрес резерва, порт и период проверки (1–3600 с).",
                "Check backup host, port and probe interval (1–3600 s)."));
        if (string.Equals(Endpoint,d.Endpoint,StringComparison.OrdinalIgnoreCase) && Port==d.Port &&
            (d.Mode!="TCP" || (Unit ?? d.Unit)==d.Unit))
            throw new FormatException(UiLanguage.T("Резерв совпадает с основным устройством.","Backup matches the primary device."));
    }
}

internal sealed class RouteWriteException : InvalidOperationException
{
    internal RouteWriteException(string message):base(message) { }
}

// Serialized by DriverConnection.gate. Only a successful poll may select a new route.
internal sealed class RedundantLink : IDisposable
{
    private readonly DeviceConfiguration primary,backup;
    private readonly Func<DeviceConfiguration,DeviceDiagnostics,IDeviceDriver> connect;
    private readonly Func<long> clock;
    private long probeAt;
    private long lastRequest;
    private Task<(IDeviceDriver link,Exception error)> probe;
    private long probeRequest;
    private bool probeBackup;
    internal Task PendingProbe=>probe ?? Task.CompletedTask;
    private IDeviceDriver current;
    private bool standby;
    private int generation;
    internal int Generation=>generation;
    internal RedundantLink(DeviceConfiguration device,Func<DeviceConfiguration,DeviceDiagnostics,IDeviceDriver> factory=null,
        Func<long> milliseconds=null)
    {
        device.Backup.Validate(device);
        primary=device;
        backup=device.BackupConfiguration();
        connect=factory ?? Drivers.Connect;
        clock=milliseconds ?? (()=>(long)(Stopwatch.GetTimestamp()*(1000d/Stopwatch.Frequency)));
    }
    private static bool Lost(Exception ex)=>Drivers.IsCommunicationError(ex) && !Drivers.IsDeviceReplyError(ex);
    private static void Close(IDeviceDriver driver)
    {
        try { driver?.Dispose(); }
        catch (Exception e) when (Drivers.IsCommunicationError(e)) { }
    }
    private void Drop(DeviceDiagnostics d)
    {
        DiscardProbe();
        d.ProbeState(d.ControlState().version,false);
        var old=current;
        current=null;
        Close(old);
        d.SetRoute("Offline");
    }
    private void Schedule()=>probeAt=clock()+primary.Backup.CheckSeconds*1000L;
    private object TryNew(bool reserve,DeviceDiagnostics d,Func<IDeviceDriver,byte,object> read,string reason="Failover")
    {
        var target=reserve ? backup : primary;
        IDeviceDriver next=null;
        try
        {
            next=connect(target,d);
            next.SetTimeout(target.TimeoutMs);
            var result=read(next,target.Unit);
            if (standby!=reserve) generation++;
            standby=reserve;
            var old=current;
            current=next;
            next=null;
            Schedule();
            d.SetRoute(standby ? "Backup" : "Primary",reason);
            Close(old);
            return result;
        }
        finally { Close(next); }
    }
    // The worker owns its own driver and never enters DriverConnection.gate.
    // Only the polling thread can take ownership of a completed probe.
    private void DiscardProbe()
    {
        var old=probe;
        probe=null;
        if (old!=null) _=old.ContinueWith(t=>Close(t.Result.link),TaskScheduler.Default);
    }
    private void CheckPreferred(DeviceDiagnostics d,Func<IDeviceDriver,byte,object> read)
    {
        var request=d.ControlState();
        if (!request.enabled) { DiscardProbe(); return; }
        bool wantBackup=request.mode==DeviceDiagnostics.Preference.Backup;
        if (lastRequest!=request.version)
        {
            lastRequest=request.version;
            probeAt=clock();
        }
        if (probe!=null)
        {
            if (!probe.IsCompleted) return;
            var result=probe.GetAwaiter().GetResult();
            probe=null;
            if (probeRequest!=request.version || probeBackup!=wantBackup || standby==wantBackup)
                Close(result.link);
            else
            {
                Schedule();
                d.ProbeState(request.version,false,result.error?.GetBaseException().Message ?? "");
                if (result.error!=null)
                {
                    if (!wantBackup) d.PrimaryError(result.error);
                    return;
                }
                string reason=request.mode==DeviceDiagnostics.Preference.Auto ? "Failback" : "Manual";
                if (!d.SetRoute(wantBackup ? "Backup" : "Primary",reason,request.version))
                {
                    Close(result.link);
                    return;
                }
                var old=current;
                current=result.link;
                standby=wantBackup;
                generation++;
                Close(old);
                return;
            }
        }
        if (standby==wantBackup || clock()<probeAt) return;
        probeRequest=request.version;
        probeBackup=wantBackup;
        var target=wantBackup ? backup : primary;
        d.ProbeState(request.version,true);
        probe=Task.Run<(IDeviceDriver link,Exception error)>(()=>{
            IDeviceDriver candidate=null;
            try
            {
                if (d.ControlState().version!=request.version) return (null,new OperationCanceledException());
                candidate=connect(target,d);
                candidate.SetTimeout(target.TimeoutMs);
                read(candidate,target.Unit);
                // Discard sampled data. The next poll reads its own tag on the verified link.
                return (candidate,null);
            }
            catch (Exception error)
            {
                Close(candidate);
                return (null,error);
            }
        });
    }
    internal object Read(DeviceDiagnostics d,Func<IDeviceDriver,byte,object> read)
    {
        if (current!=null) CheckPreferred(d,read);
        bool previous=current!=null && standby;
        if (current==null) previous=d.ControlState().mode==DeviceDiagnostics.Preference.Backup;
        try
        {
            if (current==null) return TryNew(previous,d,read,previous ? "Manual" : "Failover");
            return read(current,standby ? backup.Unit : primary.Unit);
        }
        catch (Exception ex) when (Lost(ex))
        {
            if (!previous) d.PrimaryError(ex);
            Drop(d);
            return TryNew(!previous,d,read);
        }
    }
    internal void CheckWrite()
    {
        if (current==null) throw new RouteWriteException(UiLanguage.T("Запись заблокирована до успешного чтения.",
            "Writes are blocked until a successful read."));
        if (standby && !primary.Backup.AllowWrites) throw new RouteWriteException(UiLanguage.T(
            "На резервном канале запись отключена.","Backup writes are disabled."));
    }
    internal object Pinned(DeviceDiagnostics d,Func<IDeviceDriver,byte,object> operation)
    {
        CheckWrite();
        try { return operation(current,standby ? backup.Unit : primary.Unit); }
        catch (Exception ex) when (Lost(ex))
        {
            if (!standby) d.PrimaryError(ex);
            Drop(d);
            throw;
        }
    }
    public void Dispose() { DiscardProbe(); Close(current); current=null; }
}
