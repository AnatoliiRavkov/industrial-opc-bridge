using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Opc.Ua;
using Opc.Ua.Server;

namespace ModbusOpcServer;

public enum UaRight { Deny, Read, Write }

public sealed class UaGrant
{
    public string Device { get; set; }
    // null is the device default. Empty string denotes ungrouped tags.
    public string Table { get; set; }
    public UaRight Right { get; set; }
}

public sealed class UaAccount
{
    public string Name { get; set; }
    public bool Enabled { get; set; } = true;
    public byte[] PasswordSalt { get; set; }
    public byte[] PasswordVerifier { get; set; }
    public UaGrant[] Grants { get; set; } = Array.Empty<UaGrant>();

    private static byte[] Derive(byte[] password, byte[] salt)
    {
        using var kdf = new Rfc2898DeriveBytes(password,salt,600000,HashAlgorithmName.SHA256);
        return kdf.GetBytes(32);
    }

    internal void SetPassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12 || password.Length > 128)
            throw new ArgumentException(UiLanguage.T("Введите пароль от 12 до 128 символов.","Enter a password of 12 to 128 characters."));
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            PasswordVerifier = Derive(bytes,salt);
            PasswordSalt = salt;
        }
        finally { Array.Clear(bytes,0,bytes.Length); }
    }

    internal bool Verify(byte[] password)
    {
        if (!Enabled || password == null || password.Length == 0 || password.Length > 512) return false;
        byte[] derived = Derive(password,PasswordSalt);
        try
        {
            int difference = 0;
            for (int i=0;i<derived.Length;i++) difference |= derived[i] ^ PasswordVerifier[i];
            return difference == 0;
        }
        finally { Array.Clear(derived,0,derived.Length); }
    }
}

internal sealed class UaAccounts
{
    private readonly Dictionary<string,UaAccount> users;
    private readonly Dictionary<(string user,string device,string table),UaRight> rights = new();
    private readonly SemaphoreSlim checking = new(1,1);
    internal readonly bool Required;

    internal UaAccounts(GatewayProject project)
    {
        Required = project.RequireUaLogin;
        var accounts = project.UaUsers ?? Array.Empty<UaAccount>();
        if (Required && (!project.NetworkEnabled || !accounts.Any(u => u != null && u.Enabled)))
            throw new FormatException(UiLanguage.T("Для входа OPC UA включите сетевой режим SignAndEncrypt и добавьте активного пользователя.",
                "Enable network SignAndEncrypt and add an enabled OPC UA user to require login."));
        users = new Dictionary<string,UaAccount>(StringComparer.Ordinal);
        var devices = project.Devices.ToDictionary(d => d.Name,StringComparer.OrdinalIgnoreCase);
        foreach (var user in accounts)
        {
            if (user == null || string.IsNullOrWhiteSpace(user.Name) || user.Name.Length > 64 || user.Name != user.Name.Trim() ||
                user.Name.Any(char.IsControl) || users.ContainsKey(user.Name) || user.PasswordSalt?.Length != 16 ||
                user.PasswordVerifier?.Length != 32 || user.Grants == null)
                throw new FormatException(UiLanguage.T("Проверьте логины и пароли OPC UA. Логины должны быть уникальными.",
                    "Check OPC UA credentials. User names must be unique."));
            users.Add(user.Name,user);
            foreach (var grant in user.Grants)
            {
                if (grant == null || string.IsNullOrEmpty(grant.Device) || !Enum.IsDefined(typeof(UaRight),grant.Right) ||
                    rights.ContainsKey((user.Name,grant.Device.ToUpperInvariant(),grant.Table?.ToUpperInvariant())))
                    throw new FormatException("Invalid or duplicate OPC UA permission.");
                if (!devices.TryGetValue(grant.Device,out var device) || !string.IsNullOrEmpty(grant.Table) &&
                    !(device.TagTables ?? Array.Empty<string>()).Contains(grant.Table,StringComparer.OrdinalIgnoreCase))
                    throw new FormatException(UiLanguage.T($"Проверьте права OPC UA для {user.Name}. Устройство или таблица удалены либо переименованы.",
                        $"Review OPC UA grants for {user.Name}. A device or table was removed or renamed."));
                rights.Add((user.Name,grant.Device.ToUpperInvariant(),grant.Table?.ToUpperInvariant()),grant.Right);
            }
        }
    }

    internal UaRight Right(string user,string device,string table)
    {
        if (user == null || !users.TryGetValue(user,out var account) || !account.Enabled) return UaRight.Deny;
        string key = device.ToUpperInvariant();
        if (rights.TryGetValue((user,key,table?.ToUpperInvariant()),out var right)) return right;
        return rights.TryGetValue((user,key,null),out right) ? right : UaRight.Deny;
    }

    private static string RoleName(string user) => "$BridgeUser/" + user;

    internal void Register(IServerInternal server)
    {
        if (!Required) return;
        server.IdentityRegistry.Register(new UserNamePasswordAuthenticator((token,ct) =>
            Authenticate(token,server.NamespaceUris,ct)));
    }

    internal async ValueTask<IUserIdentity> Authenticate(UserNameIdentityTokenHandler token, NamespaceTable namespaces, CancellationToken ct)
    {
        if (!Required || token?.UserName == null || !users.TryGetValue(token.UserName,out var user) || !user.Enabled)
            throw new ServiceResultException(StatusCodes.BadUserAccessDenied);
        if (!await checking.WaitAsync(0,ct).ConfigureAwait(false)) throw new ServiceResultException(StatusCodes.BadServerTooBusy);
        try
        {
            if (!await Task.Run(() => user.Verify(token.DecryptedPassword),ct).ConfigureAwait(false))
                throw new ServiceResultException(StatusCodes.BadUserAccessDenied);
            var role = new Role(new ExpandedNodeId(RoleName(user.Name),TagNodeManager.NamespaceUri),RoleName(user.Name));
            return new RoleBasedIdentity(new UserIdentity(token),new[] { role },namespaces);
        }
        finally { checking.Release(); }
    }

    internal void Protect(NodeState node, ushort ns, Func<string,UaRight> getRight, bool history=false)
    {
        if (!Required) return;
        // An empty RolePermissions collection means unrestricted in UA.
        var entries = new List<RolePermissionType> { new() { RoleId = new NodeId("$BridgeDenied",ns),Permissions = 0 } };
        foreach (var user in users.Values.Where(u => u.Enabled))
        {
            var right = getRight(user.Name);
            if (right == UaRight.Deny) continue;
            var permission = PermissionType.Browse | PermissionType.Read;
            if(history) permission |= PermissionType.ReadHistory;
            if (right == UaRight.Write) permission |= PermissionType.Write;
            entries.Add(new RolePermissionType { RoleId = new NodeId(RoleName(user.Name),ns),Permissions = (uint)permission });
        }
        node.RolePermissions = entries.ToArray();
    }

    internal UaRight DeviceAccess(string user,DeviceConfiguration device) =>
        device.Tags.Any(t => Right(user,device.Name,t.Table ?? "") != UaRight.Deny) ? UaRight.Read : UaRight.Deny;
}
