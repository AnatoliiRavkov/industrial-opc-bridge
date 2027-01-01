using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Opc.Ua;
using Opc.Ua.Server;

namespace ModbusOpcServer;

internal sealed class UaClientMonitor : StandardServer
{
    private sealed class Peer
    {
        internal readonly string Key = Guid.NewGuid().ToString("N");
        internal readonly string Address;
        internal string Reason;
        internal string Actor;
        internal Peer(string address) => Address = address;
    }

    private readonly ConditionalWeakTable<ISession,Peer> peers = new();
    private readonly UaSessionLog journal;
    private volatile bool stopping;
    internal int SessionLimit { get; set; }
    internal UaClientMonitor(ITelemetryContext telemetry,string data) : base(telemetry) => journal = new UaSessionLog(data);
    internal void Stopping() => stopping = true;

    protected override void OnServerStarted(IServerInternal server)
    {
        base.OnServerStarted(server);
        server.SessionManager.SessionClosing += OnClosing;
    }

    private static void Statistics(ISession session,XElement row)
    {
        var data = session.ReadDiagnostics(d => (total:d.TotalRequestCount.TotalCount,errors:d.TotalRequestCount.ErrorCount,
            reads:d.ReadCount.TotalCount,writes:d.WriteCount.TotalCount,publish:d.PublishCount.TotalCount));
        row.SetAttributeValue("requests",data.total);
        row.SetAttributeValue("errors",data.errors);
        row.SetAttributeValue("reads",data.reads);
        row.SetAttributeValue("writes",data.writes);
        row.SetAttributeValue("publish",data.publish);
    }

    private void Record(ISession session,Peer peer,string reason)
    {
        var row = new XElement("event",new XAttribute("utc",DateTime.UtcNow),new XAttribute("reason",reason),
            new XAttribute("id",session.Id.ToString()),new XAttribute("ip",peer.Address),
            new XAttribute("name",Text(session.SessionName)),new XAttribute("operator",Text(peer.Actor)),
            new XAttribute("user",session.Identity?.TokenType == UserTokenType.Anonymous ? "Anonymous" : Text(session.Identity?.DisplayName)));
        try { Statistics(session,row); }
        catch (ObjectDisposedException) { }
        journal.Append(row);
    }

    private void OnClosing(ISession session,SessionEventReason _)
    {
        Peer peer;
        lock (peers)
        {
            if (!peers.TryGetValue(session,out peer)) return;
            peers.Remove(session);
        }
        Record(session,peer,peer.Reason ?? (stopping ? "stop" : session.HasExpired ? "timeout" : "closed"));
    }

    public override async ValueTask<CloseSessionResponse> CloseSessionAsync(SecureChannelContext channel,RequestHeader header,
        bool deleteSubscriptions,RequestLifetime lifetime)
    {
        if (header == null || channel == null || header.AuthenticationToken.IsNull)
            return await base.CloseSessionAsync(channel,header,deleteSubscriptions,lifetime).ConfigureAwait(false);
        var session = CurrentInstance.SessionManager.GetSession(header.AuthenticationToken);
        Peer peer = null;
        lock (peers)
        {
            if (session != null && session.SecureChannelId == channel.SecureChannelId && peers.TryGetValue(session,out peer)
                && peer.Reason == null) peer.Reason = "client";
        }
        try { return await base.CloseSessionAsync(channel,header,deleteSubscriptions,lifetime).ConfigureAwait(false); }
        finally { lock (peers) if (peer?.Reason == "client") peer.Reason = null; }
    }

    private void Rejected(SecureChannelContext channel,string reason)
    {
        journal.Append(new XElement("event", new XAttribute("utc",DateTime.UtcNow),
            new XAttribute("reason",reason),new XAttribute("ip",channel?.PeerAddress?.ToString() ?? "")));
    }

    public override async ValueTask<CreateSessionResponse> CreateSessionAsync(SecureChannelContext channel,
        RequestHeader header, ApplicationDescription client,string uri,string endpoint,string name,
        ByteString nonce,ByteString certificate,double timeout,uint maxSize,RequestLifetime lifetime)
    {
        try {
            var response=await base.CreateSessionAsync(channel,header,client,uri,endpoint,name,nonce,certificate,timeout,maxSize,lifetime).ConfigureAwait(false);
            if(response.ResponseHeader.ServiceResult==StatusCodes.BadTooManySessions) Rejected(channel,"limit");
            return response;
        }
        catch(ServiceResultException ex) when(ex.StatusCode==StatusCodes.BadTooManySessions)
        { Rejected(channel,"limit"); throw; }
    }

    public override async ValueTask<ActivateSessionResponse> ActivateSessionAsync(SecureChannelContext channel,
        RequestHeader header, SignatureData signature, ArrayOf<SignedSoftwareCertificate> certificates,
        ArrayOf<string> locales, ExtensionObject token, SignatureData userSignature, RequestLifetime lifetime)
    {
        ActivateSessionResponse response;
        try {
            response = await base.ActivateSessionAsync(channel,header,signature,certificates,locales,token,userSignature,lifetime)
            .ConfigureAwait(false);
        } catch(ServiceResultException ex) {
            Rejected(channel,ex.StatusCode==StatusCodes.BadTooManySessions?"limit":"denied");
            throw;
        }
        if(StatusCode.IsBad(response.ResponseHeader.ServiceResult)) {
            Rejected(channel,response.ResponseHeader.ServiceResult==StatusCodes.BadTooManySessions?"limit":"denied");
            return response;
        }
        var session = CurrentInstance.SessionManager.GetSession(header.AuthenticationToken);
        if (session != null && session.Activated && session.SecureChannelId == channel.SecureChannelId)
        {
            var ip = channel.PeerAddress;
            if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
            var peer = new Peer(ip?.ToString() ?? "");
            bool resumed;
            lock (peers)
            {
                resumed = peers.Remove(session);
                peers.Add(session,peer);
            }
            Record(session,peer,resumed ? "reactivate" : "connect");
        }
        return response;
    }

    private static string Text(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return new string(value.Take(240).Select(c => char.IsControl(c) || !System.Xml.XmlConvert.IsXmlChar(c) ? ' ' : c).ToArray());
    }

    private XElement Snapshot()
    {
        var server = CurrentInstance;
        var sessions = server.SessionManager.GetSessions();
        var subscriptions = server.SubscriptionManager.GetSubscriptions().Where(s => !s.IsDeleted).ToLookup(s => s.SessionId);
        var result = new XElement("clients",new XAttribute("limit",SessionLimit),new XAttribute("journal",true));
        if (journal.Error != null) result.SetAttributeValue("logError",Text(journal.Error));
        foreach (var session in sessions)
        {
            if (!session.Activated || session.IsClosing || session.HasExpired) continue;
            Peer peer;
            lock (peers) peer = peers.GetValue(session,_ => new Peer(""));
            var info = session.ReadDiagnostics(d => (app:d.ClientDescription?.ApplicationName.Text,
                connected:d.ClientConnectionTime.ToDateTime()));
            var row = new XElement("client",new XAttribute("key",peer.Key),new XAttribute("id",session.Id.ToString()),
                new XAttribute("ip",peer.Address),new XAttribute("app",Text(info.app)),new XAttribute("name",Text(session.SessionName)),
                new XAttribute("user",session.Identity?.TokenType == UserTokenType.Anonymous ? "Anonymous" : Text(session.Identity?.DisplayName)),
                new XAttribute("security",session.EndpointDescription.SecurityMode.ToString()),
                new XAttribute("connected",info.connected.ToUniversalTime()),new XAttribute("last",session.ClientLastContactTime.ToUniversalTime()));
            Statistics(session,row);
            foreach (var sub in subscriptions[session.Id])
            {
                var enabled = sub.ReadDiagnostics(d => d.PublishingEnabled);
                row.Add(new XElement("subscription",new XAttribute("id",sub.Id),new XAttribute("ms",sub.PublishingInterval),
                    new XAttribute("items",sub.MonitoredItemCount),new XAttribute("priority",sub.Priority),new XAttribute("enabled",enabled)));
            }
            result.Add(row);
        }
        return result;
    }

    internal async Task<XElement> Process(XElement request,string user,ServiceHistory history = null)
    {
        if (string.IsNullOrWhiteSpace(user)) throw new UnauthorizedAccessException();
        if (request.Name == "clients") return Snapshot();
        if (request.Name == "sessionLog") return journal.Recent();
        if (request.Name != "disconnect" || !Guid.TryParseExact((string)request.Attribute("key"),"N",out var key))
            throw new InvalidOperationException("Invalid session selection.");
        var server = CurrentInstance;
        var session = server.SessionManager.GetSessions().FirstOrDefault(s => s.Activated && !s.IsClosing &&
            peers.TryGetValue(s,out var p) && p.Key == key.ToString("N"));
        if (session == null) throw new InvalidOperationException(UiLanguage.T("Сеанс уже закрыт или изменился.","Session already closed or changed."));
        var target = $"{session.Id} · {Text(session.Identity?.DisplayName)} · {Text(session.SessionName)}";
        history?.Record(user,"disconnect",target,"Requested",null);
        var outcome = "Failed";
        Peer peer = null;
        try
        {
            lock (peers)
            {
                if (!peers.TryGetValue(session,out peer) || peer.Key != key.ToString("N") || peer.Reason != null)
                    throw new InvalidOperationException("Session changed.");
                peer.Actor = user;
                peer.Reason = "operator";
            }
            using var timeout = new CancellationTokenSource(15000);
            await server.CloseSessionAsync(new OperationContext(session,DiagnosticsMasks.None),session.Id,true,timeout.Token)
                .ConfigureAwait(false);
            outcome = "Disconnected";
            return new XElement("ok");
        }
        finally
        {
            lock (peers)
            {
                if (outcome == "Failed" && peer?.Actor == user && peer.Key == key.ToString("N"))
                {
                    peer.Reason = null;
                    peer.Actor = null;
                }
            }
            history?.Finish(user,"disconnect",target,outcome,null);
        }
    }
}
