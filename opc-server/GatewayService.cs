using System;
using System.ComponentModel;
using System.IO;
using System.ServiceProcess;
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
    private readonly UaRuntime runtime = new();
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

    protected override void OnStart(string[] args) => WaitFor(Task.Run(StartBridge));

    protected override void OnStop() => WaitFor(Task.Run(StopBridge));

    protected override void OnShutdown() => Task.Run(StopBridge).GetAwaiter().GetResult();

    internal async Task StartBridge()
    {
        try
        {
            File.WriteAllText(Path.Combine(data, "service.log"), "");
            var project = ProjectFiles.Load(Path.Combine(directory, "project.xml"));
            WriteLog($"Starting {project.EndpointUrl()}");
            await runtime.Start(project, data, null).ConfigureAwait(false);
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
            await runtime.Stop().ConfigureAwait(false);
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
