using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace ModbusOpcServer;

internal interface IDeviceDriver : IDisposable
{
    void SetTimeout(int milliseconds);
    object Read(byte unit, TagConfiguration tag);
    void Write(byte unit, TagConfiguration tag, object value);
}

internal interface IBlockReadDriver
{
    byte[] ReadBlock(byte unit, byte function, ushort start, ushort quantity);
}

public sealed class GatewayProject
{
    public int UaSessionLimit { get; set; }
    public bool ShouldSerializeUaSessionLimit() => UaSessionLimit != 0;
    internal void ValidateSessionLimit()
    {
        if (UaSessionLimit < 0 || UaSessionLimit > 65535)
            throw new FormatException(UiLanguage.T("Лимит сеансов OPC UA должен быть от 0 до 65535.",
                "OPC UA session limit must be between 0 and 65535."));
    }
    public bool RequireUaLogin { get; set; }
    public UaAccount[] UaUsers { get; set; } = Array.Empty<UaAccount>();
    public bool ShouldSerializeUaUsers() => UaUsers?.Length > 0;
    public bool ShouldSerializeRequireUaLogin() => RequireUaLogin;
    public Calculation[] Calculations { get; set; } = Array.Empty<Calculation>();
    public bool ShouldSerializeCalculations() => Calculations?.Length > 0;
    public int UaPort { get; set; } = 4841;
    public bool NetworkEnabled { get; set; }
    public string UaAddress { get; set; } = "127.0.0.1";
    public bool AllowNetworkWrites { get; set; }
    public DeviceConfiguration[] Devices { get; set; } = Array.Empty<DeviceConfiguration>();

    internal IPAddress ListenAddress()
    {
        if (!NetworkEnabled) return IPAddress.Loopback;
        if (!IPAddress.TryParse(UaAddress, out var address) || address.AddressFamily != AddressFamily.InterNetwork ||
            address.ToString() != UaAddress || address.GetAddressBytes()[0] == 0 || address.GetAddressBytes()[0] >= 224)
            throw new FormatException(UiLanguage.T("Укажи конкретный IPv4-адрес этого компьютера для OPC UA.", "Enter a specific local IPv4 address for OPC UA."));
        return address;
    }

    internal string EndpointUrl() => $"opc.tcp://{ListenAddress()}:{UaPort}/Modbus";
}

public sealed class DeviceConfiguration
{
    public BackupChannel Backup { get; set; }
    internal DeviceConfiguration BackupConfiguration()
    {
        var copy=(DeviceConfiguration)MemberwiseClone();
        copy.Endpoint=Backup.Endpoint;
        copy.Port=Backup.Port;
        if (Mode=="TCP") copy.Unit=Backup.Unit ?? Unit;
        copy.Backup=null;
        return copy;
    }
    public string Name { get; set; } = "Modbus";
    public string Mode { get; set; } = "TCP";
    public string Endpoint { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1502;
    public string AdsSource { get; set; } = "127.0.0.1.1.1";
    public string AdsTarget { get; set; } = "127.0.0.1.1.1";
    public ushort AdsPort { get; set; } = 851;
    public bool SiemensUaSecure { get; set; }
    public bool SiemensUaSubscribe { get; set; }
    public string SiemensUaTrustedCertificate { get; set; }
    public string SiemensUaUser { get; set; }
    public string SiemensUaPassword { get; set; }
    public int LogixSlot { get; set; } = -1;
    public string MmsReportReference { get; set; } = "";
    public int Baud { get; set; } = 9600;
    public string Parity { get; set; } = "Even";
    public int StopBits { get; set; } = 1;
    public byte Unit { get; set; } = 1;
    public int Interval { get; set; } = 500;
    public int TimeoutMs { get; set; } = 1000;
    public int ReadRetries { get; set; }
    public int ReconnectDelayMs { get; set; } = 1000;
    public int UaPort { get; set; } = 4840;
    public string Cpu { get; set; } = "S71500";
    public short Rack { get; set; }
    public short Slot { get; set; } = 1;
    public byte FinsSourceNode { get; set; }
    public byte FinsDestinationNode { get; set; }
    public int FinsLocalPort { get; set; }
    public bool MbusScaleValues { get; set; }
    [System.ComponentModel.DefaultValue(typeof(ushort), "1")]
    public ushort IecStation { get; set; } = 1;
    [System.ComponentModel.DefaultValue(60)]
    public int IecInterrogationSeconds { get; set; } = 60;
    public int IecCounterSeconds { get; set; }
    public bool IecTimeIsUtc { get; set; }
    public bool DlmsScaleValues { get; set; }
    public bool DlmsSerial { get; set; }
    public string DlmsPasswordProtected { get; set; }
    [System.ComponentModel.DefaultValue(typeof(ushort), "16")]
    public ushort DlmsClient { get; set; } = 16;
    [System.ComponentModel.DefaultValue(typeof(ushort), "1")]
    public ushort DlmsServer { get; set; } = 1;
    [System.ComponentModel.DefaultValue(typeof(byte), "0")]
    public byte McNetwork { get; set; }
    [System.ComponentModel.DefaultValue(typeof(byte), "255")]
    public byte McStation { get; set; } = 0xFF;
    [System.ComponentModel.DefaultValue(typeof(ushort), "1023")]
    public ushort McModuleIo { get; set; } = 0x03FF;
    [System.ComponentModel.DefaultValue(typeof(byte), "0")]
    public byte McMultidropStation { get; set; }
    public TagConfiguration[] Tags { get; set; } = new[] { new TagConfiguration() };
    public string[] TagTables { get; set; } = Array.Empty<string>();
}

public sealed class TagConfiguration
{
    [System.ComponentModel.DefaultValue("")]
    public string ScanGroup { get; set; } = "";
    [System.ComponentModel.DefaultValue(0)]
    public int ReadGap { get; set; }
    [System.ComponentModel.DefaultValue(0)]
    public int ScanMs { get; set; }
    [System.ComponentModel.DefaultValue(1.0)]
    public double Gain { get; set; } = 1;
    [System.ComponentModel.DefaultValue(0.0)]
    public double Offset { get; set; }
    [System.ComponentModel.DefaultValue("")]
    public string EngineeringUnit { get; set; } = "";
    [System.ComponentModel.DefaultValue(0.0)]
    public double Deadband { get; set; }
    [System.ComponentModel.DefaultValue(false)]
    public bool VerifyWrite { get; set; }
    public string Symbol { get; set; } = "";
    public bool MmsFromReport { get; set; }
    internal TagConfiguration Copy() => (TagConfiguration)MemberwiseClone();

    public string Name { get; set; } = "Register0";
    [System.ComponentModel.DefaultValue("")]
    public string Table { get; set; } = "";
    [System.ComponentModel.DefaultValue("")]
    public string Comment { get; set; } = "";
    public byte Function { get; set; } = 3;
    public ushort DataBlock { get; set; } = 1;
    [System.ComponentModel.DefaultValue(S7Area.DB)]
    public S7Area S7Area { get; set; }
    [System.ComponentModel.DefaultValue(-1)]
    public int S7Bit { get; set; } = -1;
    public FinsArea FinsArea { get; set; }
    [System.ComponentModel.DefaultValue(McArea.D)]
    public McArea McArea { get; set; } = McArea.D;
    [System.ComponentModel.DefaultValue(-1)]
    public int FinsBit { get; set; } = -1;
    public ushort Address { get; set; }
    [System.ComponentModel.DefaultValue(0)]
    public int IecIoa { get; set; }
    [System.ComponentModel.DefaultValue("")]
    public string DlmsObis { get; set; } = "";
    public bool Writable { get; set; }
    public TagDataType DataType { get; set; }
    public bool SwapBytes { get; set; }
    public bool ReverseWords { get; set; }
    public int StringLength { get; set; } = 16;
}

internal static class Drivers
{
    internal static bool UsesSymbol(string mode) => mode is BacnetIpDriver.Protocol or AdsDriver.Protocol or Iec61850Driver.Protocol or LogixDriver.Protocol or SiemensUaDriver.Protocol;
    internal static bool ValidSymbol(string mode, string symbol) =>
        !string.IsNullOrWhiteSpace(symbol) && symbol.Length <= 240 && symbol.All(ch => ch is >= ' ' and <= '~') &&
        (mode == BacnetIpDriver.Protocol ? BacnetIpDriver.Address(symbol, out _) :
            mode == LogixDriver.Protocol ? LogixDriver.ValidAddress(symbol) :
            mode == SiemensUaDriver.Protocol ? SiemensUaDriver.IsNode(symbol) :
            mode != Iec61850Driver.Protocol || Iec61850Driver.Address(symbol, out _, out _));
    internal static bool IsSerialModbus(string mode) => mode is "RTU" or "ASCII";

    internal static bool IsModbus(string mode) => mode == "TCP" || IsSerialModbus(mode);

    internal static bool IsBit(DeviceConfiguration device, TagConfiguration tag) =>
        device.Mode == "S7" ? tag.S7Bit >= 0
            : device.Mode == "FINS/UDP" ? tag.FinsBit >= 0
            : device.Mode == McDriver.Protocol ? McDriver.IsBit(tag.McArea)
            : IsModbus(device.Mode) && tag.Function <= 2;

    internal static bool CanWrite(DeviceConfiguration device, TagConfiguration tag) =>
        device.Mode is MbusDriver.Protocol or Iec104Driver.Protocol or DlmsDriver.Protocol || UsesSymbol(device.Mode) ? false
            : device.Mode == McDriver.Protocol ? tag.McArea != McArea.X
            : device.Mode == "S7" ? tag.S7Area != S7Area.I
            : device.Mode == "FINS/UDP" || tag.Function == 1 || tag.Function == 3;

    internal static IDeviceDriver Connect(DeviceConfiguration device, DeviceDiagnostics diagnostics) => device.Mode switch
    {
        "TCP" or "RTU" or "ASCII" => new ModbusDriver(device),
        "S7" => new SiemensDriver(device, diagnostics),
        "FINS/UDP" => new FinsDriver(device, diagnostics),
        McDriver.Protocol => new McDriver(device),
        MbusDriver.Protocol => new MbusDriver(device),
        Iec104Driver.Protocol => new Iec104Driver(device),
        DlmsDriver.Protocol => new DlmsDriver(device),
        BacnetIpDriver.Protocol => new BacnetIpDriver(device),
        AdsDriver.Protocol => new AdsDriver(device),
        Iec61850Driver.Protocol => Iec61850Driver.Available ? new Iec61850Driver(device) : throw new NotSupportedException(Iec61850Driver.UnavailableMessage),
        LogixDriver.Protocol => new LogixDriver(device),
        SiemensUaDriver.Protocol => new SiemensUaDriver(device),
        _ => throw new NotSupportedException(UiLanguage.T($"Неизвестный протокол: {device.Mode}", $"Unknown protocol: {device.Mode}")),
    };

    internal static bool IsCommunicationError(Exception error) =>
        error is IOException || error is TimeoutException || error is System.Net.Sockets.SocketException
        || error is AggregateException || error is UnauthorizedAccessException || error is InvalidOperationException
        || error is S7.Net.PlcException;

    internal static bool IsDeviceReplyError(Exception error) =>
        error is ModbusReplyException or FinsReplyException or McReplyException or MbusRecordException or DlmsReadException or NetworkReadException;
}

internal sealed class DriverConnection : IDisposable
{
    private readonly DeviceConfiguration configuration;
    private readonly object gate = new();
    private IDeviceDriver driver;
    private bool reconnecting;
    private bool disposed;

    private readonly RedundantLink routes;
    internal int RouteGeneration=>routes?.Generation ?? 0;
    internal System.Threading.Tasks.Task PendingProbe=>routes?.PendingProbe ?? System.Threading.Tasks.Task.CompletedTask;
    internal DriverConnection(DeviceConfiguration configuration,Func<DeviceConfiguration,DeviceDiagnostics,IDeviceDriver> factory=null,
        Func<long> milliseconds=null)
    {
        this.configuration=configuration;
        if (configuration.Backup!=null) routes=new RedundantLink(configuration,factory,milliseconds);
    }

    internal object Read(DeviceConfiguration device, TagConfiguration tag, DeviceDiagnostics diagnostics) =>
        Exchange(diagnostics, false, device.TimeoutMs,device.Unit,(link,unit) => link.Read(unit, tag));

    internal byte[] ReadBlock(DeviceConfiguration device, PollBlock block, DeviceDiagnostics diagnostics) =>
        (byte[])Exchange(diagnostics, false, device.TimeoutMs,device.Unit,(link,unit) =>
        link is SiemensDriver s7 ? s7.ReadBlock(device.Tags[block.Tags[0]], block.Start, block.Quantity)
            : ((IBlockReadDriver)link).ReadBlock(unit, block.Function, block.Start, block.Quantity));

    internal System.Collections.Generic.IReadOnlyDictionary<int, Iec104Driver.Point> ReadIec(DeviceConfiguration device, DeviceDiagnostics diagnostics) =>
        (System.Collections.Generic.IReadOnlyDictionary<int, Iec104Driver.Point>)Exchange(diagnostics, false, device.TimeoutMs,device.Unit,
            (link,unit) => ((Iec104Driver)link).ReadPoints());

    internal void Write(DeviceConfiguration device, TagConfiguration tag, object value, DeviceDiagnostics diagnostics)
    {
        lock (gate)
        {
            routes?.CheckWrite();
            Exchange(diagnostics,true,device.TimeoutMs,device.Unit,(link,unit)=>{ link.Write(unit,tag,value); return null; });
            if (tag.VerifyWrite)
            {
                var actual=Exchange(diagnostics,false,device.TimeoutMs,device.Unit,(link,unit)=>link.Read(unit,tag),true);
                if (!object.Equals(actual, value))
                    throw new WriteMismatchException(UiLanguage.T("Проверка записи не пройдена", "Write verification failed")
                        + $" ({tag.Name})  {TagCodec.Display(value)} ≠ {TagCodec.Display(actual)}");
            }
        }
    }

    private object Exchange(DeviceDiagnostics diagnostics,bool write,int timeout,byte unit,Func<IDeviceDriver,byte,object> operation,bool verify=false)
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(DriverConnection));
            var started = diagnostics.Start(write);
            try
            {
                if (reconnecting)
                {
                    diagnostics.Reconnecting();
                    reconnecting = false;
                }
                object value;
                if (routes!=null)
                    value=write || verify ? routes.Pinned(diagnostics,operation) : routes.Read(diagnostics,operation);
                else
                {
                    driver ??= Drivers.Connect(configuration, diagnostics);
                    driver.SetTimeout(timeout);
                    value=operation(driver,unit);
                }
                diagnostics.Complete(started, null,write);
                return value;
            }
            catch (Exception error)
            {
                diagnostics.Complete(started, error,write);
                if (Drivers.IsCommunicationError(error) && !Drivers.IsDeviceReplyError(error))
                {
                    Reset();
                    reconnecting = true;
                }
                throw;
            }
        }
    }

    private void Reset()
    {
        driver?.Dispose();
        driver = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            routes?.Dispose();
            Reset();
        }
    }
}

internal sealed class WriteMismatchException : Exception { internal WriteMismatchException(string message) : base(message) { } }
