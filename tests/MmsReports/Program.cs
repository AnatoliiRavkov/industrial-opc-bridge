using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ModbusOpcServer;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

static class Smoke
{
    static Task Main(string[] args) => CheckMmsReports(args[0]);

    static async Task CheckMmsReports(string fixture)
    {
        int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
        var mmsPort = FreePort();
        var uaPort = FreePort();
        var device = new DeviceConfiguration
        {
            Mode = Iec61850Driver.Protocol, Name = "IED", Port = mmsPort, TimeoutMs = 1000, ReconnectDelayMs = 250,
            MmsReportReference = "simpleIOGenericIO/LLN0.BR.Measurements01",
            Tags = new[] {
                new TagConfiguration { Name = "Reported", Symbol = "simpleIOGenericIO/GGIO1.AnIn1.mag.f@MX", MmsFromReport = true },
                new TagConfiguration { Name = "Polled", Symbol = "simpleIOGenericIO/GGIO1.AnIn2.mag.f@MX" },
                new TagConfiguration { Name = "Unmapped", Symbol = "simpleIOGenericIO/GGIO1.None.stVal@ST", MmsFromReport = true },
            },
        };
        var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke-data", "mms-report-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "project.xml");
        ProjectFiles.Save(file, new GatewayProject { UaPort = uaPort, Devices = new[] { device } });
        var project = ProjectFiles.Load(file);
        var csv = Path.Combine(root, "tags.csv");
        TagCsv.Export(csv, device.Tags, mode: device.Mode);
        if (project.Devices[0].MmsReportReference != device.MmsReportReference || !project.Devices[0].Tags[0].MmsFromReport ||
            !TagCsv.Import(csv, false, mode: device.Mode)[0].MmsFromReport)
            throw new Exception("MMS report settings were lost on reload.");
        System.Diagnostics.Process StartFixture() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.GetFullPath(fixture), Arguments = mmsPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            UseShellExecute = false, CreateNoWindow = true,
        });
        var server = StartFixture();
        var runtime = new UaRuntime();
        try
        {
            await runtime.Start(project, Path.Combine(root, "server"), null);
            var telemetry = DefaultTelemetry.Create(_ => { });
            var app = new ApplicationInstance(telemetry) { ApplicationName = "MMS report smoke", ApplicationType = ApplicationType.Client };
            var clientRoot = Path.Combine(root, "client");
            var config = await app.Build("urn:localhost:mms-report-smoke", "urn:modbus-tools:mms-report-smoke").AsClient()
                .AddSecurityConfiguration(new[] { new CertificateIdentifier { SubjectName = "CN=MMS report smoke",
                    StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(clientRoot, "own") } }, clientRoot).CreateAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var endpoint = await CoreClientUtils.SelectEndpointAsync(config, project.EndpointUrl(), false, telemetry, timeout.Token);
            using var session = await new DefaultSessionFactory(telemetry).CreateAsync(config,
                new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(config)), false,
                "mms-report-test", 10000, new UserIdentity(), default, timeout.Token);
            var ns = (ushort)session.NamespaceUris.GetIndex(TagNodeManager.NamespaceUri);
            async Task<DataValue> Wait(string tag, Func<DataValue, bool> ready)
            {
                var deadline = DateTime.UtcNow.AddSeconds(25);
                DataValue last = default;
                while (DateTime.UtcNow < deadline)
                {
                    var reply = await session.ReadAsync(null, 0, TimestampsToReturn.Both,
                        new[] { new ReadValueId { NodeId = new NodeId("IED." + tag, ns), AttributeId = Attributes.Value } }, timeout.Token);
                    var value = last = reply.Results[0];
                    if (ready(value)) return value;
                    await Task.Delay(55, timeout.Token);
                }
                throw new Exception($"MMS report did not reach expected state for {tag}: status {last.StatusCode}, value {last.WrappedValue.AsBoxedObject(default)}, source time {(DateTime)last.SourceTimestamp:O}, diagnostics {runtime.Diagnostics[0].ReportSnapshot()}");
            }
            var first = await Wait("Reported", value => StatusCode.IsGood(value.StatusCode));
            var firstValue = Convert.ToDouble(first.WrappedValue.AsBoxedObject(default));
            var changed = await Wait("Reported", value => StatusCode.IsGood(value.StatusCode) &&
                Convert.ToDouble(value.WrappedValue.AsBoxedObject(default)) != firstValue);
            if ((DateTime)changed.SourceTimestamp == DateTime.MinValue)
                throw new Exception("Changed MMS report has no source timestamp.");
            await Wait("Polled", value => StatusCode.IsGood(value.StatusCode));
            await Wait("Unmapped", value => value.StatusCode == StatusCodes.BadConfigurationError);
            if (runtime.Diagnostics[0].ReportSnapshot().timestamp == null) throw new Exception("Last report time was not recorded.");
            server.Kill();
            server.WaitForExit();
            server.Dispose();
            server = null;
            var stale = await Wait("Reported", value => value.StatusCode == StatusCodes.BadNoCommunication);
            if (stale.SourceTimestamp < changed.SourceTimestamp)
                throw new Exception("MMS report source timestamp was lost at disconnect.");
            server = StartFixture();
            await Wait("Reported", value => StatusCode.IsGood(value.StatusCode) && value.SourceTimestamp > stale.SourceTimestamp);
            await Wait("Polled", value => StatusCode.IsGood(value.StatusCode));
            Console.WriteLine("MMS report to OPC UA: changed value and timestamp, independent polling, missing mapping, bad quality at disconnect, and automatic resubscription passed.");
        }
        finally
        {
            await runtime.Stop();
            if (server != null)
            {
                if (!server.HasExited) { server.Kill(); server.WaitForExit(); }
                server.Dispose();
            }
        }
    }

}
