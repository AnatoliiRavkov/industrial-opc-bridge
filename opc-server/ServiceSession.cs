using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace ModbusOpcServer;

internal sealed class ServiceSession
{
    private readonly Func<GatewayProject, Action<int,int,string,string>, Task<DeviceDiagnostics[]>> start;
    private readonly Func<Task> stop;
    private readonly Action<GatewayProject> persist;
    private readonly ServiceHistory history;
    private string revision;
    private GatewayProject project;
    private DeviceDiagnostics[] devices;
    private Sample[][] samples;
    private sealed class Sample
    {
        internal readonly string Value, Quality;
        internal readonly DateTime Time;
        internal Sample(string value, string quality, DateTime time) { Value = value; Quality = quality; Time = time; }
    }

    internal ServiceSession(Func<GatewayProject, Action<int,int,string,string>, Task<DeviceDiagnostics[]>> start,
        Func<Task> stop, Action<GatewayProject> persist, ServiceHistory history)
    {
        this.start = start;
        this.stop = stop;
        this.persist = persist;
        this.history = history;
    }

    internal async Task Start(GatewayProject next)
    {
        var cache = next.Devices.Select(d => new Sample[d.Tags.Length]).ToArray();
        devices = await start(next, (d,t,v,q) =>
            Volatile.Write(ref cache[d][t], new Sample(v, q, DateTime.UtcNow))).ConfigureAwait(false);
        samples = cache;
        project = next;
        revision = Guid.NewGuid().ToString("N");
    }

    // One listener serializes all requests. Shutdown joins it before stopping the runtime.
    internal async Task<XElement> Process(XElement request, string user)
    {
        if (request.Name == "read") return Snapshot((int?)request.Attribute("device") ?? 0, (int?)request.Attribute("page") ?? 0);
        if (string.IsNullOrWhiteSpace(user)) throw new UnauthorizedAccessException();
        if (request.Name == "history") return history.List();
        if (request.Name == "compare")
        {
            if ((string)request.Attribute("revision") != revision) throw new InvalidOperationException("Refresh the monitor.");
            return ServiceHistory.Compare(project, request.Attribute("id") == null
                ? ProjectFiles.FromSnapshot(request.Value) : history.Load((string)request.Attribute("id")));
        }
        if (request.Name != "apply" && request.Name != "route" && request.Name != "restore")
            throw new InvalidDataException("Unknown command.");
        var action = request.Name.LocalName;
        var target = "";
        if (action == "restore" && Guid.TryParseExact((string)request.Attribute("id"),"N",out var id)) target = id.ToString("N");
        if (action == "route" && int.TryParse((string)request.Attribute("device"),out int i) && (uint)i < project.Devices.Length &&
            Enum.TryParse((string)request.Attribute("mode"),out DeviceDiagnostics.Preference pref))
            target = project.Devices[i].Name + " → " + pref;
        string copy = null;
        string result = "Rejected";
        history.Record(user,action,target,"Requested",null);
        try
        {
            if ((string)request.Attribute("revision") != revision)
                throw new InvalidOperationException("Service project changed. Refresh and retry.");
            if (request.Name == "route")
            {
                var index = (int)request.Attribute("device");
                if (devices == null || (uint)index >= devices.Length ||
                    !Enum.TryParse((string)request.Attribute("mode"), out DeviceDiagnostics.Preference mode) ||
                    !Enum.IsDefined(typeof(DeviceDiagnostics.Preference), mode) || !devices[index].Request(mode))
                    throw new InvalidOperationException("Channel preference unavailable.");
                result = "Accepted";
                return new XElement("ok");
            }
            var next = action == "restore" ? history.Load(target) : ProjectFiles.FromSnapshot(request.Value);
            if (next.Devices.Length == 0 || (!Iec61850Driver.Available && next.Devices.Any(d => d.Mode == Iec61850Driver.Protocol)))
                throw new InvalidOperationException("Empty project or IEC 61850 driver unavailable.");
            var previous = project;
            copy = history.Backup(previous);
            devices = null;
            revision = Guid.NewGuid().ToString("N");
            try
            {
                await stop().ConfigureAwait(false);
                await Start(next).ConfigureAwait(false);
                persist(next);
                result = "Applied";
                return new XElement("ok");
            }
            catch (Exception failure)
            {
                devices = null;
                project = previous;
                try
                {
                    await stop().ConfigureAwait(false);
                    await Start(previous).ConfigureAwait(false);
                }
                catch (Exception rollback)
                {
                    result = "Offline";
                    throw new InvalidOperationException($"OPC UA offline. {failure.Message} Rollback failed. {rollback.Message}");
                }
                result = "Rolled back";
                throw new InvalidOperationException($"Previous project restored. {failure.Message}");
            }
        }
        finally
        {
            history.Finish(user,action,target,result,copy);
            if (copy != null) history.Trim(copy);
        }
    }

    private static string Display(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Length > 2048) value = value.Substring(0,2048) + "…";
        try { return System.Xml.XmlConvert.VerifyXmlChars(value); }
        catch (System.Xml.XmlException) { return new string(value.Select(c => System.Xml.XmlConvert.IsXmlChar(c) ? c : '�').ToArray()); }
    }

    private XElement Snapshot(int index, int page)
    {
        var root = new XElement("status", new XAttribute("revision", revision),
            new XAttribute("history",true),
            new XAttribute("writes",true),
            new XAttribute("uaAccounts",true),
            new XAttribute("clients",devices != null),
            new XAttribute("sessionLimit",true),
            new XAttribute("endpoint", devices == null ? "OPC UA offline" : project.EndpointUrl()));
        if (devices == null) return root;
        if ((uint)index >= devices.Length) index = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            var d = devices[i];
            var s = d.Snapshot();
            var route = d.Route();
            var control = d.ControlState();
            var config = project.Devices[i];
            var perf = d.History.Performance();
            root.Add(new XElement("device", new XAttribute("name", config.Name), new XAttribute("driver", config.Mode),
                new XAttribute("cycleMs", perf.ms?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? ""),
                new XAttribute("goodRate", perf.rate?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? ""),
                new XAttribute("late", perf.count == 0 ? "" : $"{perf.late}/{perf.count}"),
                new XAttribute("state", s.state ?? ""), new XAttribute("reads", s.reads), new XAttribute("writes", s.writes),
                new XAttribute("errors", s.errors), new XAttribute("ms", s.duration), new XAttribute("route", route.route),
                new XAttribute("mode", control.enabled ? control.mode.ToString() : ""), new XAttribute("switches", route.switches),
                new XAttribute("detail", Display(string.Join(" · ", new[] {control.pending ? "Checking…" : "", control.error, route.error, s.lastError}
                    .Where(x => !string.IsNullOrEmpty(x)).Distinct())))));
        }
        const int size = 200;
        var tags = project.Devices[index].Tags;
        var pages = Math.Max(1, (tags.Length + size - 1) / size);
        page = Math.Max(0, Math.Min(page, pages - 1));
        root.Add(new XAttribute("device",index), new XAttribute("page",page), new XAttribute("pages",pages));
        for (int i = page * size; i < Math.Min(tags.Length, (page + 1) * size); i++)
        {
            var sample = Volatile.Read(ref samples[index][i]);
            root.Add(new XElement("tag", new XAttribute("name",tags[i].Name), new XAttribute("type", tags[i].DataType),
                new XAttribute("value",Display(sample?.Value)), new XAttribute("quality",Display(sample?.Quality ?? "BadWaitingForInitialData")),
                new XAttribute("time",sample?.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "")));
        }
        return root;
    }
}
