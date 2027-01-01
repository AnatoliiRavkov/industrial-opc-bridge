using System;
using System.ComponentModel;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace ModbusOpcServer;

internal sealed class GatewayService : ServiceBase
{
    internal const string SystemName = "ModbusOpcBridge";

    internal static ServiceControllerStatus? GetStatus()
    {
        try
        {
            using var service = new ServiceController(SystemName);
            return service.Status;
        }
        catch (InvalidOperationException error) when (error.InnerException is Win32Exception native && native.NativeErrorCode == 1060)
        {
            return null;
        }
    }
    private UaRuntime runtime = new();
    private readonly CancellationTokenSource shutdown = new();
    private Task listener;
    private ServiceSession session;
    private readonly string directory;
    private readonly string data;

    internal GatewayService() : this(AppDomain.CurrentDomain.BaseDirectory) { }

    internal GatewayService(string directory)
    {
        this.directory = directory;
        ServiceName = SystemName;
        CanShutdown = true;
        AutoLog = false;
        data = Path.Combine(directory, "service-data");
    }

    protected override void OnStart(string[] args)
    {
        WaitFor(Task.Run(StartBridge));
        listener = Task.Run(() => ServicePipe.Listen((request,user) =>
        {
            if (request.Name == "clients" || request.Name == "disconnect" || request.Name == "sessionLog")
                return (runtime.Clients ?? throw new InvalidOperationException("OPC UA offline"))
                    .Process(request,user,new ServiceHistory(data,WriteLog));
            if (request.Name == "writes" && !string.IsNullOrWhiteSpace(user))
                return Task.FromResult((runtime.Writes ?? new WriteJournal(data)).Recent());
            return session.Process(request,user);
        }, WriteLog, shutdown.Token));
    }

    protected override void OnStop() => WaitFor(Task.Run(StopBridge));

    protected override void OnShutdown() => Task.Run(StopBridge).GetAwaiter().GetResult();

    internal async Task StartBridge()
    {
        try
        {
            File.WriteAllText(Path.Combine(data, "service.log"), "");
            var active = Path.Combine(data, "active-project.xml");
            var project = ProjectFiles.Load(File.Exists(active) ? active : Path.Combine(directory, "project.xml"));
            WriteLog($"Starting {project.EndpointUrl()}");
            session = new ServiceSession(async (next, publish) =>
            {
                runtime = new UaRuntime();
                await runtime.Start(next, data, publish).ConfigureAwait(false);
                return runtime.Diagnostics;
            }, () => runtime.Stop(), next =>
            {
                ProjectFiles.Save(active, next);
                WriteLog("Applied " + next.EndpointUrl());
            }, new ServiceHistory(data, WriteLog));
            await session.Start(project).ConfigureAwait(false);
            WriteLog("OPC UA started.");
        }
        catch (Exception error)
        {
            ExitCode = 1064;
            WriteLog(error.ToString());
            throw;
        }
    }

    internal async Task StopBridge()
    {
        try
        {
            shutdown.Cancel();
            try { if (listener != null) await listener.ConfigureAwait(false); }
            finally { await runtime.Stop().ConfigureAwait(false); }
            WriteLog("OPC UA stopped.");
        }
        catch (Exception error)
        {
            ExitCode = 1064;
            WriteLog(error.ToString());
            throw;
        }
    }

    private void WaitFor(Task operation)
    {
        while (!operation.IsCompleted)
        {
            RequestAdditionalTime(20000);
            Task.WhenAny(operation, Task.Delay(5000)).GetAwaiter().GetResult();
        }
        operation.GetAwaiter().GetResult();
    }

    private void WriteLog(string message)
    {
        try { File.AppendAllText(Path.Combine(data, "service.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
