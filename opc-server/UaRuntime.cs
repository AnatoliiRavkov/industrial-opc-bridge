using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace ModbusOpcServer;

internal sealed class UaRuntime
{
    private ApplicationInstance application;
    private CancellationTokenSource cancellation;
    private Task worker;
    private DriverConnection[] connections;
    private TagNodeManager nodes;
    internal DeviceDiagnostics[] Diagnostics { get; private set; } = Array.Empty<DeviceDiagnostics>();

    internal static string NetworkPki(string dataFolder) => Path.Combine(dataFolder, "network-pki");
    internal static string NetworkOwn(string dataFolder, GatewayProject project) =>
        Path.Combine(NetworkPki(dataFolder), $"own-{project.ListenAddress()}");
    internal static string NetworkTrusted(string dataFolder) => Path.Combine(NetworkPki(dataFolder), "trusted");

    internal async Task Start(GatewayProject project, string dataFolder, Action<int, int, string, string> update,
        IProgress<string> progress = null)
    {
        if (!Iec61850Driver.Available && project.Devices.Any(device => device.Mode == Iec61850Driver.Protocol))
            throw new NotSupportedException(Iec61850Driver.UnavailableMessage);
        if (project.Devices.Length == 0)
            throw new InvalidOperationException(UiLanguage.T("Добавь хотя бы одно устройство перед запуском OPC UA.", "Add at least one device before starting OPC UA."));
        progress?.Report(UiLanguage.T("Подготовка конфигурации OPC UA…", "Preparing OPC UA configuration…"));
        foreach (var device in project.Devices)
            foreach (var tag in device.Tags) TagProcessing.Validate(device, tag);
        var endpointUrl = project.EndpointUrl();
        var certificateFolder = project.NetworkEnabled ? NetworkPki(dataFolder) : Path.Combine(dataFolder, "pki");
        var telemetry = DefaultTelemetry.Create(_ => { });
        var server = new StandardServer(telemetry);
        var serialLines = new Dictionary<string, (DeviceConfiguration config, DriverConnection link)>(StringComparer.OrdinalIgnoreCase);
        var meterGateways = new Dictionary<string, DriverConnection>(StringComparer.OrdinalIgnoreCase);
        var links = Array.ConvertAll(project.Devices, device =>
        {
            if (device.Mode == MbusDriver.Protocol)
            {
                var address = $"{device.Endpoint}:{device.Port}";
                if (!meterGateways.TryGetValue(address, out var gateway))
                    meterGateways.Add(address, gateway = new DriverConnection(device));
                return gateway;
            }
            if (!Drivers.IsSerialModbus(device.Mode)) return new DriverConnection(device);
            if (!serialLines.TryGetValue(device.Endpoint, out var line))
            {
                line = (device, new DriverConnection(device));
                serialLines.Add(device.Endpoint, line);
            }
            if (line.config.Mode != device.Mode || line.config.Baud != device.Baud ||
                line.config.Parity != device.Parity || line.config.StopBits != device.StopBits)
                throw new InvalidOperationException(UiLanguage.T($"У устройств на {device.Endpoint} должны совпадать режим, скорость, чётность и стоп-биты.", $"Devices on {device.Endpoint} must use the same mode, baud rate, parity and stop bits."));
            return line.link;
        });
        Diagnostics = Array.ConvertAll(project.Devices, _ => new DeviceDiagnostics());
        var factory = new TagNodeFactory(project.Devices, links, Diagnostics, !project.NetworkEnabled || project.AllowNetworkWrites);
        server.AddNodeManager(factory);
        var instance = new ApplicationInstance(telemetry)
        {
            ApplicationName = "Modbus OPC Bridge",
            ApplicationType = ApplicationType.Server,
        };
        var builder = instance.Build("urn:localhost:ModbusOpcBridge", "urn:modbus-tools:opc-bridge")
            .AsServer(new[] { endpointUrl });
        if (project.NetworkEnabled)
            builder.AddPolicy(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic256Sha256);
        else builder.AddUnsecurePolicyNone();
        await builder
            .AddUserTokenPolicy(UserTokenType.Anonymous)
            .AddSecurityConfiguration(new[] { new CertificateIdentifier
            {
                SubjectName = "CN=Modbus OPC Bridge",
                StoreType = CertificateStoreType.Directory,
                StorePath = project.NetworkEnabled ? NetworkOwn(dataFolder, project) : Path.Combine(certificateFolder, "own"),
            } }, certificateFolder)
            .SetAutoAcceptUntrustedCertificates(false)
            .SetAddAppCertToTrustedStore(false)
            .CreateAsync().ConfigureAwait(false);
        progress?.Report(UiLanguage.T("Проверка сертификата OPC UA…", "Checking the OPC UA certificate…"));
        if (!await instance.CheckApplicationInstanceCertificatesAsync(false).ConfigureAwait(false))
        {
            throw new InvalidOperationException(UiLanguage.T("Не удалось подготовить сертификат OPC UA.", "Could not prepare the OPC UA certificate."));
        }
        try
        {
            progress?.Report(UiLanguage.T("Загрузка адресного пространства OPC UA…", "Loading the OPC UA address space…"));
            await instance.StartAsync(server).ConfigureAwait(false);
        }
        catch
        {
            await instance.StopAsync().ConfigureAwait(false);
            throw;
        }
        application = instance;
        nodes = factory.Nodes;
        cancellation = new CancellationTokenSource();
        connections = links;
        var workers = new Task[links.Length];
        for (var index = 0; index < links.Length; index++)
        {
            var deviceIndex = index;
            var device = project.Devices[index];
            var diagnostics = Diagnostics[index];
            var token = cancellation.Token;
            if (device.Mode == SiemensUaDriver.Protocol && device.SiemensUaSubscribe)
            {
                workers[index] = Task.Run(() => PollSiemensSubscription(factory.Nodes, device, diagnostics, deviceIndex, update, token));
                continue;
            }
            var polling = Task.Run(() => Poll(factory.Nodes, device, links[deviceIndex], diagnostics, deviceIndex, update, token));
            workers[index] = device.Mode == Iec61850Driver.Protocol && device.Tags.Any(tag => tag.MmsFromReport)
                ? Task.WhenAll(polling, Task.Run(() => PollReports(factory.Nodes, device, diagnostics, deviceIndex, update, token)))
                : polling;
        }
        worker = Task.WhenAll(Task.WhenAll(workers), MonitorDiagnostics(factory.Nodes, cancellation.Token));
    }

    private static async Task MonitorDiagnostics(TagNodeManager manager, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            manager.UpdateDiagnostics();
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
    }

    internal Task<ServiceResult> WriteFromMonitor(int deviceIndex, int tagIndex, Variant value) =>
        Task.Run(() => nodes.WriteFromMonitor(deviceIndex, tagIndex, value));

    internal async Task Stop()
    {
        if (application == null) return;
        cancellation.Cancel();
        try
        {
            try { await worker.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        finally
        {
            try { await application.StopAsync().ConfigureAwait(false); }
            finally
            {
                cancellation.Dispose();
                foreach (var link in new HashSet<DriverConnection>(connections)) link.Dispose();
                application = null;
            }
        }
    }

    private static async Task Poll(TagNodeManager nodes, DeviceConfiguration device, DriverConnection driver,
        DeviceDiagnostics diagnostics, int deviceIndex, Action<int, int, string, string> update, CancellationToken cancellation)
    {
        var iec = device.Mode == Iec104Driver.Protocol;
        var blocks = iec ? Array.Empty<PollBlock>() : PollBlock.Build(device);
        var periods = blocks.Select(block => block.Tags.Length == 0 ? device.Interval :
            TagProcessing.Period(device, device.Tags[block.Tags[0]])).ToArray();
        var due = new long[blocks.Length];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (device.Mode == "S7") diagnostics.SetS7Tags(device.Tags.Length);
        T ReadWithRetry<T>(Func<T> read)
        {
            for (var attempt = 0;; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                try { return read(); }
                catch (Exception error) when (attempt < device.ReadRetries &&
                    Drivers.IsCommunicationError(error) && !Drivers.IsDeviceReplyError(error)) { }
            }
        }
        void Publish(int index, object value, string message, StatusCode? quality = null, DateTime? sourceTime = null)
        {
            value = TagProcessing.Engineering(device.Tags[index], value);
            if (!nodes.Publish(deviceIndex, index, value, quality, sourceTime)) return;
            update?.Invoke(deviceIndex, index, value == null ? null : TagCodec.Display(value), message);
        }

        while (!cancellation.IsCancellationRequested)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var cycle = clock.ElapsedMilliseconds;
            var disconnected = false;
            if (iec)
            {
                try
                {
                    var points = ReadWithRetry(() => driver.ReadIec(device, diagnostics));
                    for (var index = 0; index < device.Tags.Length; index++)
                    {
                        var tag = device.Tags[index];
                        if (!points.TryGetValue(tag.IecIoa, out var point))
                        {
                            Publish(index, null, "BadWaitingForInitialData", StatusCodes.BadWaitingForInitialData);
                            continue;
                        }
                        var type = TagCodec.Resolve(device, tag);
                        if (type == TagDataType.Boolean && !(point.Value is bool))
                        {
                            Publish(index, null, "BadTypeMismatch", StatusCodes.BadTypeMismatch, point.Timestamp);
                            continue;
                        }
                        var value = type == TagDataType.Boolean ? point.Value : Convert.ToDouble(point.Value);
                        var code = point.Quality;
                        Publish(index, value, StatusCode.IsGood(code) ? "Good" : code.ToString(), code, point.Timestamp);
                    }
                }
                catch (Exception error) when (Drivers.IsCommunicationError(error))
                {
                    disconnected = true;
                    for (var index = 0; index < device.Tags.Length; index++)
                        Publish(index, null, error.GetBaseException().Message);
                }
            }
            for (var blockIndex = 0; blockIndex < blocks.Length && !cancellation.IsCancellationRequested; blockIndex++)
            {
                if (due[blockIndex] > cycle) continue;
                due[blockIndex] = cycle + periods[blockIndex];
                var block = blocks[blockIndex];
                var slot = 0;
                try
                {
                    byte[] payload = null;
                    if (!block.ReadSeparately)
                    {
                        try { payload = ReadWithRetry(() => driver.ReadBlock(device, block, diagnostics)); }
                        catch (Exception error) when (Drivers.IsDeviceReplyError(error))
                        {
                            block.ReadSeparately = true;
                            if (device.Mode == "S7")
                            {
                                var first = device.Tags[block.Tags[0]];
                                var area = first.S7Area == S7Area.DB ? $"DB{first.DataBlock}" : first.S7Area.ToString();
                                diagnostics.S7Fallback($"{area} [{block.Start}–{block.Start + block.Quantity - 1}]");
                            }
                        }
                    }
                    for (; slot < block.Tags.Length && !cancellation.IsCancellationRequested; slot++)
                    {
                        var index = block.Tags[slot];
                        if (device.Mode == Iec61850Driver.Protocol && device.Tags[index].MmsFromReport) continue;
                        try
                        {
                            var tag = device.Tags[index];
                            var value = payload == null ? ReadWithRetry(() => driver.Read(device, tag, diagnostics)) : block.Decode(device, tag, payload);
                            Publish(index, value, "Good");
                        }
                        catch (Exception error) when (Drivers.IsDeviceReplyError(error))
                        {
                            Publish(index, null, error.Message, StatusCodes.BadDeviceFailure);
                        }
                    }
                }
                catch (Exception error) when (Drivers.IsCommunicationError(error))
                {
                    disconnected = true;
                    var message = error.GetBaseException().Message;
                    Array.Clear(due, 0, due.Length);
                    for (var pending = 0; pending < blocks.Length; pending++)
                    {
                        var members = blocks[pending].Tags;
                        for (var index = 0; index < members.Length; index++)
                            if (device.Mode != Iec61850Driver.Protocol || !device.Tags[members[index]].MmsFromReport)
                                Publish(members[index], null, message);
                    }
                    break;
                }
            }
            if (device.Mode == "S7") diagnostics.CompleteS7Cycle(started.Elapsed.TotalMilliseconds);
            var delay = Math.Max(0, device.Interval - (int)started.ElapsedMilliseconds);
            if (disconnected) delay = Math.Max(delay, device.ReconnectDelayMs);
            else if (due.Length > 0) delay = (int)Math.Max(1L, due.Min() - clock.ElapsedMilliseconds);
            await Task.Delay(delay, cancellation).ConfigureAwait(false);
        }
    }

    private static async Task PollSiemensSubscription(TagNodeManager nodes, DeviceConfiguration device,
        DeviceDiagnostics diagnostics, int deviceIndex, Action<int, int, string, string> update, CancellationToken cancellation)
    {
        void Publish(int index, object value, StatusCode quality, DateTime? sourceTime = null)
        {
            value = TagProcessing.Engineering(device.Tags[index], value);
            if (!nodes.Publish(deviceIndex, index, value, quality, sourceTime)) return;
            update?.Invoke(deviceIndex, index, value == null ? null : TagCodec.Display(value),
                StatusCode.IsGood(quality) ? "Good" : quality.ToString());
        }
        for (var index = 0; index < device.Tags.Length; index++)
            Publish(index, null, StatusCodes.BadWaitingForInitialData);
        var attempts = 0;
        while (!cancellation.IsCancellationRequested)
        {
            if (attempts++ > 0) diagnostics.Reconnecting();
            diagnostics.SetReportState(UiLanguage.T("Подключение", "Connecting"));
            try
            {
                using var driver = new SiemensUaDriver(device);
                driver.SetTimeout(device.TimeoutMs);
                var pending = new System.Collections.Concurrent.ConcurrentDictionary<int, DataValue>();
                await driver.Subscribe((index, value) =>
                {
                    pending[index] = value;
                    diagnostics.ReportReceived(StatusCode.IsBad(value.StatusCode));
                }, cancellation).ConfigureAwait(false);
                diagnostics.SetReportState(UiLanguage.T("Активна", "Active"));
                while (driver.SubscriptionAlive && !cancellation.IsCancellationRequested)
                {
                    foreach (var entry in pending)
                    {
                        if (!pending.TryRemove(entry.Key, out var sample)) continue;
                        DateTime time = (DateTime)sample.SourceTimestamp;
                        if (time == DateTime.MinValue) time = (DateTime)sample.ServerTimestamp;
                        if (time == DateTime.MinValue) time = DateTime.UtcNow;
                        try
                        {
                            var value = StatusCode.IsBad(sample.StatusCode) ? null : driver.DecodeNotification(entry.Key, sample);
                            Publish(entry.Key, value, sample.StatusCode, time);
                        }
                        catch (NetworkReadException) { Publish(entry.Key, null, StatusCodes.BadTypeMismatch, time); }
                    }
                    await Task.Delay(50, cancellation).ConfigureAwait(false);
                }
                if (!cancellation.IsCancellationRequested) throw new IOException("Upstream OPC UA subscription lost.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            catch (Exception error) when (Drivers.IsCommunicationError(error) || error is ServiceResultException or OperationCanceledException or FormatException)
            {
                diagnostics.SetReportState(error.Message);
                for (var index = 0; index < device.Tags.Length; index++)
                    Publish(index, null, StatusCodes.BadNoCommunication);
                await Task.Delay(Math.Max(250, device.ReconnectDelayMs), cancellation).ConfigureAwait(false);
            }
        }
    }

    private static async Task PollReports(TagNodeManager nodes, DeviceConfiguration device,
        DeviceDiagnostics diagnostics, int deviceIndex, Action<int, int, string, string> update, CancellationToken cancellation)
    {
        var mapped = device.Tags.Select((tag, index) => (tag, index)).Where(item => item.tag.MmsFromReport)
            .ToLookup(item => Iec61850Driver.ReportSymbol(item.tag.Symbol), StringComparer.Ordinal);
        void Publish(int index, object value, string message, StatusCode quality, DateTime? time = null)
        {
            value = TagProcessing.Engineering(device.Tags[index], value);
            if (!nodes.Publish(deviceIndex, index, value, quality, time)) return;
            update?.Invoke(deviceIndex, index, value == null ? null : TagCodec.Display(value), message);
        }
        foreach (var group in mapped)
            foreach (var tag in group)
                Publish(tag.index, null, "BadWaitingForInitialData", StatusCodes.BadWaitingForInitialData);
        while (!cancellation.IsCancellationRequested)
        {
            diagnostics.SetReportState(UiLanguage.T("Подключение", "Connecting"));
            try
            {
                using var driver = new Iec61850Driver(device);
                driver.SetTimeout(device.TimeoutMs);
                var pending = new System.Collections.Concurrent.ConcurrentDictionary<string, (object value, DateTime time)>(StringComparer.Ordinal);
                using var subscription = driver.SubscribeValues(device.MmsReportReference, (symbol, value, time) =>
                {
                    diagnostics.ReportReceived();
                    if (mapped.Contains(symbol)) pending[symbol] = (value, time);
                }, out var members);
                diagnostics.SetReportState(UiLanguage.T("Активна", "Active"));
                var available = new HashSet<string>(members.Select(Iec61850Driver.ReportSymbol), StringComparer.Ordinal);
                foreach (var group in mapped.Where(group => !available.Contains(group.Key)))
                    foreach (var tag in group)
                        Publish(tag.index, null, UiLanguage.T("Атрибут отсутствует в наборе данных RCB.", "Attribute is missing from the RCB dataset."),
                            StatusCodes.BadConfigurationError);
                while (driver.ReportConnected && !cancellation.IsCancellationRequested)
                {
                    foreach (var pair in pending)
                    {
                        if (!pending.TryRemove(pair.Key, out var sample)) continue;
                        foreach (var tag in mapped[pair.Key])
                        {
                            try
                            {
                                if (sample.value == null) throw new NetworkReadException("Unsupported MMS report value.");
                                var value = driver.ConvertReport(tag.tag, sample.value);
                                Publish(tag.index, value, "Good", StatusCodes.Good, sample.time);
                            }
                            catch (NetworkReadException error)
                            {
                                Publish(tag.index, null, error.Message, StatusCodes.BadTypeMismatch);
                            }
                        }
                    }
                    await Task.Delay(50, cancellation).ConfigureAwait(false);
                }
                if (!cancellation.IsCancellationRequested) throw new IOException("IEC 61850 report connection closed.");
            }
            catch (Exception error) when (Drivers.IsCommunicationError(error) ||
                error is FormatException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                var detail = error.GetBaseException().Message;
                diagnostics.SetReportState(detail);
                foreach (var group in mapped)
                    foreach (var tag in group)
                        Publish(tag.index, null, detail, StatusCodes.BadNoCommunication);
                await Task.Delay(Math.Max(250, device.ReconnectDelayMs), cancellation).ConfigureAwait(false);
            }
        }
    }
}

internal sealed class TagNodeFactory : INodeManagerFactory
{
    private readonly DeviceConfiguration[] devices;
    private readonly DriverConnection[] links;
    private readonly DeviceDiagnostics[] diagnostics;
    private readonly bool uaWrites;


    internal TagNodeFactory(DeviceConfiguration[] devices, DriverConnection[] links, DeviceDiagnostics[] diagnostics, bool uaWrites)
    {
        this.devices = devices;
        this.links = links;
        this.diagnostics = diagnostics;
        this.uaWrites = uaWrites;
    }

    internal TagNodeManager Nodes { get; private set; }

    public ArrayOf<string> NamespacesUris => new[] { TagNodeManager.NamespaceUri };

    public INodeManager Create(IServerInternal server, ApplicationConfiguration configuration)
    {
        Nodes = new TagNodeManager(server, configuration, devices, links, diagnostics, uaWrites);
        return Nodes;
    }
}

internal sealed class TagNodeManager : CustomNodeManager2
{
    internal const string NamespaceUri = "urn:modbus-tools:tags";
    private readonly DeviceConfiguration[] devices;
    private readonly DriverConnection[] links;
    private readonly DeviceDiagnostics[] diagnostics;
    private readonly BaseDataVariableState[][] variables;
    private readonly bool uaWrites;
    private readonly List<Action> systemUpdates = new();

    internal void UpdateDiagnostics()
    {
        lock (Lock)
            foreach (var update in systemUpdates) update();
    }

    private void AddSystemTags(FolderState parent, string path, DeviceDiagnostics source, BaseDataVariableState[] tags)
    {
        var folder = CreateFolder(parent, "$System/" + path, "_System");
        var fields = new Dictionary<string, BaseDataVariableState>();
        void Set(string name, object value)
        {
            var field = fields[name];
            var next = TagCodec.ToVariant(value);
            if (field.StatusCode == StatusCodes.Good && field.Value.Equals(next)) return;
            field.Value = next;
            field.Timestamp = DateTime.UtcNow;
            field.StatusCode = StatusCodes.Good;
            field.ClearChangeMasks(SystemContext, false);
        }
        void Add(string name, NodeId type)
        {
            var field = new BaseDataVariableState(folder)
            {
                NodeId = new NodeId($"$System/{path}/{name}", NamespaceIndex),
                BrowseName = new QualifiedName(name, NamespaceIndex),
                DisplayName = new LocalizedText(name),
                TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                ReferenceTypeId = ReferenceTypeIds.Organizes,
                DataType = type,
                ValueRank = ValueRanks.Scalar,
                AccessLevel = AccessLevels.CurrentRead,
                UserAccessLevel = AccessLevels.CurrentRead,
                StatusCode = StatusCodes.BadWaitingForInitialData
            };
            fields.Add(name, field);
            folder.AddChild(field);
        }
        Add("GoodTagCount", DataTypeIds.Int32);
        Add("TagCount", DataTypeIds.Int32);
        Add("ReadCount", DataTypeIds.Int64);
        Add("WriteCount", DataTypeIds.Int64);
        Add("ErrorCount", DataTypeIds.Int64);
        Add("ResponseCount", DataTypeIds.Int64);
        Add("ReconnectCount", DataTypeIds.Int64);
        Add("LastDurationMs", DataTypeIds.Int64);
        Add("LastSuccessUtc", DataTypeIds.String);
        systemUpdates.Add(() =>
        {
            var d = source.Snapshot();
            Set("GoodTagCount", tags.Count(t => StatusCode.IsGood(t.StatusCode)));
            Set("TagCount", tags.Length);
            Set("ReadCount", d.reads);
            Set("WriteCount", d.writes);
            Set("ErrorCount", d.errors);
            Set("ResponseCount", d.responses);
            Set("ReconnectCount", d.reconnects);
            Set("LastDurationMs", d.duration);
            Set("LastSuccessUtc", d.success?.ToUniversalTime().ToString("O") ?? "");
        });
    }

    internal TagNodeManager(IServerInternal server, ApplicationConfiguration configuration,
        DeviceConfiguration[] devices, DriverConnection[] links, DeviceDiagnostics[] diagnostics, bool uaWrites)
        : base(server, configuration, new[] { NamespaceUri })
    {
        this.devices = devices;
        this.links = links;
        this.diagnostics = diagnostics;
        this.uaWrites = uaWrites;
        variables = new BaseDataVariableState[devices.Length][];
    }

    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        var channel = CreateFolder(null, "$Devices", "Devices");
        if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out var references))
        {
            references = new List<IReference>();
            externalReferences[ObjectIds.ObjectsFolder] = references;
        }
        channel.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
        references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, channel.NodeId));
        for (var index = 0; index < devices.Length; index++)
        {
            var device = devices[index];
            var driver = links[index];
            var diagnostic = diagnostics[index];
            var path = Drivers.IsModbus(device.Mode) ? $"{device.Name}.Unit{device.Unit}" : device.Name;
            var slave = CreateFolder(channel, path, device.Name);
            variables[index] = new BaseDataVariableState[device.Tags.Length];
            for (var offset = 0; offset < device.Tags.Length; offset++)
            {
                var tag = device.Tags[offset];
                var type = TagProcessing.Output(device, tag);
                var canWrite = uaWrites && tag.Writable && Drivers.CanWrite(device, tag);
                var access = (byte)(AccessLevels.CurrentRead | (canWrite ? AccessLevels.CurrentWrite : 0));
                var variable = new BaseDataVariableState(slave)
                {
                    NodeId = new NodeId($"{path}.{tag.Name}", NamespaceIndex),
                    BrowseName = new QualifiedName(tag.Name, NamespaceIndex),
                    DisplayName = new LocalizedText(tag.Name),
                    TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    DataType = TagCodec.UaDataType(type),
                    ValueRank = ValueRanks.Scalar,
                    AccessLevel = access,
                    UserAccessLevel = access,
                    StatusCode = StatusCodes.BadWaitingForInitialData,
                };
                if (!string.IsNullOrEmpty(tag.EngineeringUnit))
                {
                    var unit = new PropertyState(variable)
                    {
                        NodeId = new NodeId($"$Units/{path}/{tag.Name}", NamespaceIndex),
                        BrowseName = new QualifiedName("EngineeringUnits",0),
                        DisplayName = new LocalizedText("EngineeringUnits"),
                        ReferenceTypeId = ReferenceTypeIds.HasProperty,
                        TypeDefinitionId = VariableTypeIds.PropertyType,
                        DataType = DataTypeIds.EUInformation,
                        ValueRank = ValueRanks.Scalar,
                        AccessLevel = AccessLevels.CurrentRead,
                        UserAccessLevel = AccessLevels.CurrentRead,
                        Value = Variant.From(new ExtensionObject(new EUInformation { NamespaceUri = "urn:scadora:units", UnitId = -1,
                            DisplayName = new LocalizedText(tag.EngineeringUnit), Description = new LocalizedText(tag.EngineeringUnit) })),
                        StatusCode = StatusCodes.Good,
                        Timestamp = DateTime.UtcNow
                    };
                    variable.AddChild(unit);
                }
                if (canWrite)
                    variable.OnSimpleWriteValue = (ISystemContext _, NodeState _, ref Variant value) =>
                        WriteTag(driver, diagnostic, device, tag, type, value);
                slave.AddChild(variable);
                variables[index][offset] = variable;
            }
            AddSystemTags(slave, path, diagnostic, variables[index]);
        }
        AddPredefinedNode(SystemContext, channel);
    }

    private FolderState CreateFolder(NodeState parent, string id, string name)
    {
        var folder = new FolderState(parent)
        {
            NodeId = new NodeId(id, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = new LocalizedText(name),
            TypeDefinitionId = ObjectTypeIds.FolderType,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
        };
        parent?.AddChild(folder);
        return folder;
    }

    private static ServiceResult WriteTag(DriverConnection driver, DeviceDiagnostics diagnostics, DeviceConfiguration device, TagConfiguration tag,
        TagDataType type, Variant value)
    {
        try
        {
            if (value.TypeInfo.BuiltInType != TagCodec.UaType(type)
                || value.TypeInfo.ValueRank != ValueRanks.Scalar)
                return StatusCodes.BadTypeMismatch;
            var decoded = TagCodec.FromVariant(type, value);
            driver.Write(device, tag, TagProcessing.ToRaw(device,tag,decoded), diagnostics);
            return ServiceResult.Good;
        }
        catch (Exception error) when (Drivers.IsDeviceReplyError(error))
        {
            return new ServiceResult(StatusCodes.BadDeviceFailure, new LocalizedText(error.Message));
        }
        catch (WriteMismatchException error)
        {
            return new ServiceResult(StatusCodes.BadDeviceFailure, new LocalizedText(error.Message));
        }
        catch (ArgumentException error)
        {
            return new ServiceResult(StatusCodes.BadOutOfRange, new LocalizedText(error.Message));
        }
        catch (Exception error) when (Drivers.IsCommunicationError(error))
        {
            return new ServiceResult(StatusCodes.BadNoCommunication, new LocalizedText(error.GetBaseException().Message));
        }
    }

    internal ServiceResult WriteFromMonitor(int deviceIndex, int tagIndex, Variant value)
    {
        var device = devices[deviceIndex];
        var tag = device.Tags[tagIndex];
        if (!tag.Writable || !Drivers.CanWrite(device, tag))
            return StatusCodes.BadNotWritable;
        var type = TagProcessing.Output(device, tag);
        var result = WriteTag(links[deviceIndex], diagnostics[deviceIndex], device, tag, type, value);
        if (!ServiceResult.IsBad(result))
            Publish(deviceIndex, tagIndex, TagCodec.FromVariant(type, value), force: true);
        return result;
    }

    internal bool Publish(int deviceIndex, int index, object value, StatusCode? error = null, DateTime? sourceTime = null, bool force = false)
    {
        lock (Lock)
        {
            var tag = variables[deviceIndex][index];
            var config = devices[deviceIndex].Tags[index];
            if (!force && config.Deadband > 0 && value != null && StatusCode.IsGood(tag.StatusCode) &&
                tag.StatusCode.Equals(error ?? StatusCodes.Good) &&
                TagProcessing.Suppress(TagCodec.FromVariant(TagProcessing.Output(devices[deviceIndex],config),tag.Value), value, config.Deadband))
                return false;
            if (value != null) tag.Value = TagCodec.ToVariant(value);
            tag.StatusCode = error ?? (value == null ? StatusCodes.BadNoCommunication : StatusCodes.Good);
            if (value != null || sourceTime.HasValue) tag.Timestamp = sourceTime ?? DateTime.UtcNow;
            tag.ClearChangeMasks(SystemContext, false);
            return true;
        }
    }
}
