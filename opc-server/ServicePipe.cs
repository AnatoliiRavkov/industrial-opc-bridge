using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;

namespace ModbusOpcServer;

internal static class ServicePipe
{
    private const string Name = GatewayService.SystemName + ".control.v1";
    private const int Limit = 16 * 1024 * 1024;

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("advapi32.dll")]
    private static extern bool QueryServiceStatusEx(SafeHandle service, int level,
        [Out] uint[] status, int size, out int needed);

    internal static async Task<XElement> Call(XElement request)
    {
        using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(2500).ConfigureAwait(false);
        using var controller = new ServiceController(GatewayService.SystemName);
        // SERVICE_STATUS_PROCESS contains nine DWORDs, including dwProcessId at offset 28.
        var status = new uint[9];
        using var handle = controller.ServiceHandle;
        if (!QueryServiceStatusEx(handle, 0, status, 36, out _) ||
            status[1] != (uint)ServiceControllerStatus.Running ||
            !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid != status[7])
            throw new UnauthorizedAccessException("Cannot verify the Windows service process.");
        using var timeout = new Timer(_ => pipe.Dispose(), null, request.Name == "apply" || request.Name == "restore" ? 120000 :
            request.Name == "disconnect" ? 20000 : 8000, Timeout.Infinite);
        await Send(pipe, request).ConfigureAwait(false);
        return await Receive(pipe).ConfigureAwait(false);
    }

    internal static async Task Listen(Func<XElement, string, Task<XElement>> process, Action<string> log, CancellationToken stop)
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(new NTAccount(@"NT SERVICE\" + GatewayService.SystemName),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, acl);
                using var cancel = stop.Register(pipe.Dispose);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                XElement request;
                using (new Timer(_ => pipe.Dispose(), null, 10000, Timeout.Infinite))
                    request = await Receive(pipe).ConfigureAwait(false);
                XElement result;
                try { result = await process(request, request.Name == "read" ? "" : pipe.GetImpersonationUserName()).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    log(ex.Message);
                    result = new XElement("error", ex.Message);
                }
                using var timeout = new Timer(_ => pipe.Dispose(), null, 10000, Timeout.Infinite);
                await Send(pipe, result).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (stop.IsCancellationRequested) return;
                log("Control pipe: " + ex.Message);
                await Task.Delay(1500).ConfigureAwait(false);
            }
        }
    }

    internal static async Task Send(Stream stream, XElement message)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToString(SaveOptions.DisableFormatting));
        if (bytes.Length > Limit) throw new InvalidDataException("Message exceeds 16 MiB.");
        await stream.WriteAsync(BitConverter.GetBytes(bytes.Length), 0, 4).ConfigureAwait(false);
        await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
    }

    internal static async Task<XElement> Receive(Stream stream)
    {
        async Task<byte[]> Read(int length)
        {
            var buffer = new byte[length];
            for (int pos = 0; pos < length;)
            {
                var count = await stream.ReadAsync(buffer, pos, length - pos).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException();
                pos += count;
            }
            return buffer;
        }
        int size = BitConverter.ToInt32(await Read(4).ConfigureAwait(false), 0);
        if (size <= 0 || size > Limit) throw new InvalidDataException("Invalid frame size.");
        using var reader = System.Xml.XmlReader.Create(new MemoryStream(await Read(size).ConfigureAwait(false)),
            new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
