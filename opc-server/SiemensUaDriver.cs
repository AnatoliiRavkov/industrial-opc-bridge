using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace ModbusOpcServer;

internal sealed class SiemensUaDriver : NetworkScalarDriver
{
    internal const string Protocol = "Siemens OPC UA";
    private ISession session;
    private int subscriptionLost;
    internal SiemensUaDriver(DeviceConfiguration device) : base(device) { }

    internal static bool IsEndpoint(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == "opc.tcp" && !string.IsNullOrWhiteSpace(uri.Host) && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0;
    internal static bool IsNode(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try { return !ExpandedNodeId.Parse(text).IsNull; }
        catch (Exception error) when (error is ServiceResultException or FormatException or ArgumentException) { return false; }
    }

    internal static string ClientFolder => Path.Combine(UiLanguage.Folder, "siemens-ua");

    internal static string Fingerprint(byte[] raw)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "");
    }

    internal static string ProtectPassword(string value)
    {
        var raw = Encoding.UTF8.GetBytes(value);
        try { return Convert.ToBase64String(ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine)); }
        finally { Array.Clear(raw, 0, raw.Length); }
    }

    private static async Task<(ApplicationInstance App, ApplicationConfiguration Config, ITelemetryContext Telemetry)> Configuration(byte[] trusted)
    {
        var telemetry = DefaultTelemetry.Create(_ => { });
        var app = new ApplicationInstance(telemetry) { ApplicationName = "Industrial OPC Bridge client", ApplicationType = ApplicationType.Client };
        var folder = Path.Combine(ClientFolder, "peers", trusted == null ? "none" : Fingerprint(trusted).Substring(0, 32));
        if (trusted != null)
        {
            using var certificate = new X509Certificate2(trusted);
            var peers = Path.Combine(folder, "trusted", "certs");
            Directory.CreateDirectory(peers);
            var path = Path.Combine(peers, "plc.der");
            if (!File.Exists(path)) File.WriteAllBytes(path, certificate.RawData);
        }
        var config = await app.Build("urn:" + System.Net.Dns.GetHostName() + ":industrial-opc-bridge-client", "urn:modbus-tools:siemens-ua-client").AsClient()
            .AddSecurityConfiguration(new[] { new CertificateIdentifier { SubjectName = "CN=Industrial OPC Bridge client",
                StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(ClientFolder, "own") } }, folder)
            .SetAutoAcceptUntrustedCertificates(false).CreateAsync().ConfigureAwait(false);
        return (app, config, telemetry);
    }

    internal static async Task<byte[]> GetServerCertificate(string endpointUrl)
    {
        if (!IsEndpoint(endpointUrl)) throw new FormatException("Enter the OPC UA endpoint first.");
        using var timer = new CancellationTokenSource(8000);
        var setup = await Configuration(null).ConfigureAwait(false);
        var endpoint = await CoreClientUtils.SelectEndpointAsync(setup.Config, endpointUrl, true, setup.Telemetry, timer.Token).ConfigureAwait(false);
        if (endpoint.SecurityMode != MessageSecurityMode.SignAndEncrypt)
            throw new IOException("The server did not offer a SignAndEncrypt endpoint.");
        var certificate = endpoint.ServerCertificate.ToArray();
        if (certificate.Length == 0) throw new IOException("The endpoint did not return a server certificate.");
        using var leaf = new X509Certificate2(certificate);
        return leaf.RawData;
    }

    internal static async Task<byte[]> GetClientCertificate()
    {
        var setup = await Configuration(null).ConfigureAwait(false);
        if (!await setup.App.CheckApplicationInstanceCertificatesAsync(false).ConfigureAwait(false))
            throw new IOException("Could not create the OPC UA client certificate.");
        var directory = Path.Combine(ClientFolder, "own", "certs");
        var files = Directory.GetFiles(directory, "*.der");
        if (files.Length != 1) throw new IOException("The OPC UA client certificate is missing or ambiguous.");
        return File.ReadAllBytes(files[0]);
    }

    private async Task Connect(CancellationToken token, Action<string> stage = null)
    {
        if (session != null && session.Connected) return;
        session?.Dispose();
        session = null;
        var secure = Device.SiemensUaSecure;
        var user = Device.SiemensUaUser;
        stage?.Invoke(UiLanguage.T("Настройки безопасности", "Security settings"));
        if (!secure && !string.IsNullOrEmpty(user)) throw new IOException("User/password authentication requires SignAndEncrypt.");
        if (secure && string.IsNullOrEmpty(Device.SiemensUaTrustedCertificate))
            throw new IOException(UiLanguage.T("Добавь сертификат ПЛК в настройках безопасности OPC UA.", "Trust the PLC certificate in OPC UA security settings."));
        byte[] pinned;
        try { pinned = secure ? Convert.FromBase64String(Device.SiemensUaTrustedCertificate) : null; }
        catch (FormatException) { throw new IOException("The configured trusted PLC certificate is invalid."); }
        var setup = await Configuration(pinned).ConfigureAwait(false);
        stage?.Invoke(UiLanguage.T("Соединение с OPC UA", "OPC UA connection"));
        var endpoint = await CoreClientUtils.SelectEndpointAsync(setup.Config, Device.Endpoint, secure, setup.Telemetry, token).ConfigureAwait(false);
        stage?.Invoke(UiLanguage.T("Режим безопасности и сертификат", "Security mode and certificate"));
        if (endpoint.SecurityMode != (secure ? MessageSecurityMode.SignAndEncrypt : MessageSecurityMode.None))
            throw new IOException("The PLC did not offer the configured OPC UA security mode.");
        if (secure)
        {
            var presented = endpoint.ServerCertificate.ToArray();
            if (presented.Length == 0) throw new IOException("The PLC sent no certificate.");
            using var certificate = new X509Certificate2(presented);
            if (Fingerprint(certificate.RawData) != Fingerprint(pinned))
                throw new IOException(UiLanguage.T("Сертификат ПЛК изменился. Сверь отпечаток и обнови доверие.",
                    "The PLC certificate has changed. Verify the fingerprint and update trust."));
            if (!await setup.App.CheckApplicationInstanceCertificatesAsync(false).ConfigureAwait(false))
                throw new IOException("Could not prepare the OPC UA client certificate.");
        }
        stage?.Invoke(UiLanguage.T("Открытие сессии и авторизация", "Session setup and authentication"));
        byte[] password = null;
        try
        {
            if (!string.IsNullOrEmpty(user))
            {
                if (string.IsNullOrEmpty(Device.SiemensUaPassword)) throw new IOException("Enter the OPC UA password.");
                password = ProtectedData.Unprotect(Convert.FromBase64String(Device.SiemensUaPassword), null, DataProtectionScope.LocalMachine);
            }
            var identity = password == null ? new UserIdentity() : new UserIdentity(user, password);
            // Exact certificate pinning identifies the PLC even when it is configured by IP instead of its certificate hostname.
            session = await new DefaultSessionFactory(setup.Telemetry).CreateAsync(setup.Config,
                new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(setup.Config)), false, false,
                "Industrial OPC Bridge", 10000, identity, default, token).ConfigureAwait(false);
        }
        catch (CryptographicException) { throw new IOException(UiLanguage.T("Не удалось открыть пароль на этом ПК. Введи его заново.", "The password cannot be opened on this PC. Enter it again.")); }
        finally { if (password != null) Array.Clear(password, 0, password.Length); }
    }

    public override object Read(byte unit, TagConfiguration tag) => ReadTag(tag, null);

    internal object ReadTag(TagConfiguration tag, Action<string> stage, Action<DataValue> sample = null)
    {
        using var timer = new CancellationTokenSource(Timeout);
        try
        {
            Connect(timer.Token, stage).GetAwaiter().GetResult();
            stage?.Invoke(UiLanguage.T("Чтение тега", "Tag read"));
            var node = ExpandedNodeId.ToNodeId(ExpandedNodeId.Parse(tag.Symbol), session.NamespaceUris);
            if (node.IsNull) throw new NetworkReadException("The OPC UA namespace is not present on the PLC.");
            var timestamps = sample == null ? TimestampsToReturn.Neither : TimestampsToReturn.Source;
            var response = session.ReadAsync(null, 0, timestamps,
                new[] { new ReadValueId { NodeId = node, AttributeId = Attributes.Value } }, timer.Token).GetAwaiter().GetResult();
            var value = response.Results[0];
            var scalar = value.WrappedValue.AsBoxedObject(default);
            if (!StatusCode.IsGood(value.StatusCode) || scalar is not (bool or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or string))
                throw new NetworkReadException($"OPC UA variable {tag.Symbol}: {value.StatusCode} or unsupported value.");
            var converted = ConvertValue(tag, scalar);
            sample?.Invoke(value);
            return converted;
        }
        catch (ServiceResultException error)
        {
            var code = error.StatusCode;
            var detail = code == StatusCodes.BadUserAccessDenied || code == StatusCodes.BadIdentityTokenRejected || code == StatusCodes.BadIdentityTokenInvalid
                ? UiLanguage.T("ПЛК отклонил вход или доступ. Проверь пользователя, пароль и его права.", "The PLC rejected login or access. Check the user, password and permissions.")
                : error.Message;
            throw new IOException("Siemens OPC UA: " + detail + " (" + code + ")");
        }
        catch (OperationCanceledException)
        { throw new TimeoutException("Siemens OPC UA connection or read timed out."); }
    }

    internal bool SubscriptionAlive => session != null && session.Connected && Volatile.Read(ref subscriptionLost) == 0;

    internal async Task Subscribe(Action<int, DataValue> receive, CancellationToken cancellation)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timer.CancelAfter(Math.Max(Timeout, 3000));
        await Connect(timer.Token).ConfigureAwait(false);
        session.KeepAliveInterval = 1000;
        session.KeepAlive += (_, args) =>
        {
            if (ServiceResult.IsBad(args.Status)) Interlocked.Exchange(ref subscriptionLost, 1);
        };
        var subscription = new Subscription(session.DefaultSubscription, false)
        {
            PublishingInterval = Device.Interval,
            KeepAliveCount = 3,
            LifetimeCount = 30,
            PublishingEnabled = true,
            TimestampsToReturn = TimestampsToReturn.Both,
        };
        var telemetry = DefaultTelemetry.Create(_ => { });
        var monitored = new List<(int index, MonitoredItem item)>();
        for (var index = 0; index < Device.Tags.Length; index++)
        {
            var node = ExpandedNodeId.ToNodeId(ExpandedNodeId.Parse(Device.Tags[index].Symbol), session.NamespaceUris);
            if (node.IsNull)
            {
                receive(index, new DataValue((StatusCode)StatusCodes.BadNodeIdUnknown));
                continue;
            }
            var tagIndex = index;
            var item = new MonitoredItem(telemetry, new MonitoredItemOptions())
            {
                StartNodeId = node, AttributeId = Attributes.Value, SamplingInterval = Device.Interval,
                QueueSize = 1, DiscardOldest = true, MonitoringMode = MonitoringMode.Reporting,
            };
            item.Notification += (sender, args) =>
            {
                if (args.NotificationValue is MonitoredItemNotification change) receive(tagIndex, change.Value);
            };
            monitored.Add((index, item));
            subscription.AddItem(item);
        }
        if (monitored.Count == 0) throw new IOException("No configured nodes exist on the upstream OPC UA server.");
        session.AddSubscription(subscription);
        await subscription.CreateAsync(timer.Token).ConfigureAwait(false);
        foreach (var pair in monitored)
            if (ServiceResult.IsBad(pair.item.Status.Error))
                receive(pair.index, new DataValue(pair.item.Status.Error.StatusCode));
    }

    internal object DecodeNotification(int index, DataValue sample)
    {
        var scalar = sample.WrappedValue.AsBoxedObject(default);
        if (scalar is not (bool or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or string))
            throw new NetworkReadException("Unsupported OPC UA notification value.");
        return ConvertValue(Device.Tags[index], scalar);
    }

    internal async Task<TagConfiguration[]> Browse()
    {
        using var timer = new CancellationTokenSource(Math.Max(Timeout, 15000));
        var token = timer.Token;
        await Connect(token).ConfigureAwait(false);
        var browser = new Browser(session, new BrowserOptions())
        {
            BrowseDirection = BrowseDirection.Forward, ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true, NodeClassMask = (int)(NodeClass.Object | NodeClass.Variable), ContinueUntilDone = true,
        };
        var queue = new Queue<NodeId>();
        var seen = new HashSet<NodeId>();
        var tags = new List<TagConfiguration>();
        queue.Enqueue(ObjectIds.ObjectsFolder);
        seen.Add(ObjectIds.ObjectsFolder);
        while (queue.Count > 0 && seen.Count <= 5000)
        {
            var references = await browser.BrowseAsync(queue.Dequeue(), token).ConfigureAwait(false);
            for (var index = 0; index < references.Count; index++)
            {
                var item = references[index];
                var node = ExpandedNodeId.ToNodeId(item.NodeId, session.NamespaceUris);
                if (node.IsNull || node == ObjectIds.Server || !seen.Add(node)) continue;
                queue.Enqueue(node);
                if (item.NodeClass != NodeClass.Variable) continue;
                var response = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, new[] {
                    new ReadValueId { NodeId = node, AttributeId = Attributes.DataType },
                    new ReadValueId { NodeId = node, AttributeId = Attributes.ValueRank },
                }, token).ConfigureAwait(false);
                if (!StatusCode.IsGood(response.Results[0].StatusCode) || !StatusCode.IsGood(response.Results[1].StatusCode) ||
                    response.Results[1].WrappedValue.GetInt32() != -1) continue;
                var dataType = response.Results[0].WrappedValue.GetNodeId();
                foreach (TagDataType type in Enum.GetValues(typeof(TagDataType)))
                {
                    if (type == TagDataType.Auto || dataType != TagCodec.UaDataType(type)) continue;
                    var address = NodeId.ToExpandedNodeId(node, session.NamespaceUris).ToString();
                    if (Drivers.ValidSymbol(Protocol, address))
                        tags.Add(new TagConfiguration { Name = item.DisplayName.Text, Symbol = address, DataType = type });
                    break;
                }
            }
        }
        return tags.ToArray();
    }

    public override void Dispose() => session?.Dispose();
}
