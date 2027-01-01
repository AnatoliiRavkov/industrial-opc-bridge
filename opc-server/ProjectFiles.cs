using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace ModbusOpcServer;

internal static class ProjectFiles
{
    private static readonly XmlSerializer Current = new(typeof(GatewayProject));
    private static readonly XmlSerializer Legacy = new(typeof(DeviceConfiguration));

    internal static GatewayProject Load(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        GatewayProject project;
        if (Current.CanDeserialize(reader))
            project = (GatewayProject)Current.Deserialize(reader);
        else if (Legacy.CanDeserialize(reader))
        {
            var old = (DeviceConfiguration)Legacy.Deserialize(reader);
            project = new GatewayProject { UaPort = old.UaPort, Devices = new[] { old } };
        }
        else throw new FormatException(UiLanguage.T("Неизвестный формат проекта OPC Bridge.", "Unrecognized OPC Bridge project format."));
        Validate(project);
        return project;
    }

    internal static void Save(string path, GatewayProject project)
    {
        Validate(project);
        var target = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(target);
        Directory.CreateDirectory(directory);
        var pending = Path.Combine(directory, $".opc-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Current.Serialize(file, project);
            if (File.Exists(target)) File.Replace(pending, target, null);
            else File.Move(pending, target);
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
    }

    internal static string Snapshot(GatewayProject project)
    {
        using var text = new StringWriter();
        Current.Serialize(text, project);
        return text.ToString();
    }

    internal static GatewayProject FromSnapshot(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var project = (GatewayProject)Current.Deserialize(reader);
        Validate(project);
        return project;
    }

    private static void Validate(GatewayProject project)
    {
        if (project == null || project.UaPort < 1 || project.UaPort > 65535 ||
            project.Devices == null)
            throw new FormatException(UiLanguage.T("В проекте нужен корректный порт OPC UA.", "The project requires a valid OPC UA port."));
        project.ListenAddress();
        project.ValidateSessionLimit();
        var devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var finsPorts = new HashSet<int>();
        var serialModes = new Dictionary<string, DeviceConfiguration>(StringComparer.OrdinalIgnoreCase);
        var hdlcPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in project.Devices)
        {
            if (device == null || string.IsNullOrWhiteSpace(device.Name) ||
                device.Name.Any(character => !char.IsLetterOrDigit(character) && character != '_' && character != '-') ||
                !devices.Add(device.Name))
                throw new FormatException(UiLanguage.T("Имена устройств должны быть непустыми и уникальными.", "Device names must be nonempty and unique."));
            if (!Iec61850Driver.Available && device.Mode == Iec61850Driver.Protocol)
                throw new FormatException(Iec61850Driver.UnavailableMessage);
            device.Backup?.Validate(device);
            var fins = device.Mode == "FINS/UDP";
            var mc = device.Mode == McDriver.Protocol;
            var mbus = device.Mode == MbusDriver.Protocol;
            var iec = device.Mode == Iec104Driver.Protocol;
            var dlms = device.Mode == DlmsDriver.Protocol;
            var serial = Drivers.IsSerialModbus(device.Mode);
            if (!Drivers.IsModbus(device.Mode) && device.Mode != "S7" && !fins && !mc && !mbus && !iec && !dlms && !Drivers.UsesSymbol(device.Mode))
                throw new FormatException(UiLanguage.T($"{device.Name}: неизвестный протокол «{device.Mode}».", $"{device.Name}: unknown protocol “{device.Mode}”."));
            if (string.IsNullOrWhiteSpace(device.Endpoint) || device.Interval < 10 || device.Interval > 3600000 ||
                device.TimeoutMs < 50 || device.TimeoutMs > 30000 || device.ReadRetries < 0 || device.ReadRetries > 5 ||
                device.ReconnectDelayMs < 0 || device.ReconnectDelayMs > 60000)
                throw new FormatException(UiLanguage.T($"{device.Name}: проверь адрес, период, таймаут, повторы и паузу после сбоя.", $"{device.Name}: check the address, interval, timeout, retries and reconnect delay."));
            if (!serial && (device.Port < 1 || device.Port > 65535))
                throw new FormatException(UiLanguage.T($"{device.Name}: порт должен быть от 1 до 65535.", $"{device.Name}: port must be between 1 and 65535."));
            if (device.Mode == AdsDriver.Protocol && (device.AdsPort == 0 ||
                !AdsDriver.NetId(device.AdsSource, out _) || !AdsDriver.NetId(device.AdsTarget, out _)))
                throw new FormatException($"{device.Name}: invalid AMS Net ID or ADS port.");
            if (device.Mode == SiemensUaDriver.Protocol && !SiemensUaDriver.IsEndpoint(device.Endpoint))
                throw new FormatException($"{device.Name}: invalid OPC UA endpoint.");
            if (device.Mode == LogixDriver.Protocol && device.LogixSlot is < -1 or > 255)
                throw new FormatException($"{device.Name}: invalid Logix processor slot.");
            if (mbus && device.Unit > 250)
                throw new FormatException(UiLanguage.T($"{device.Name}: адрес M-Bus должен быть от 0 до 250.",
                    $"{device.Name}: M-Bus address must be between 0 and 250."));
            if (iec && (device.IecStation == 0 || device.IecStation == ushort.MaxValue ||
                device.IecInterrogationSeconds < 0 || device.IecInterrogationSeconds > 86400 ||
                device.IecCounterSeconds < 0 || device.IecCounterSeconds > 86400))
                throw new FormatException(UiLanguage.T($"{device.Name}: укажи адрес станции от 1 до 65534 и интервал общего опроса от 0 до 86400 секунд.",
                    $"{device.Name}: enter a station address from 1 to 65534 and a general interrogation interval from 0 to 86400 seconds."));
            if (dlms && (device.DlmsClient == 0 || device.DlmsServer == 0))
                throw new FormatException(UiLanguage.T($"{device.Name}: укажи адрес клиента и счётчика DLMS от 1 до 65535.",
                    $"{device.Name}: enter DLMS client and meter addresses from 1 to 65535."));
            if (dlms && device.DlmsSerial && (device.DlmsClient > 127 || device.DlmsServer > 16383 ||
                device.Baud < 300 || device.Baud > 4000000))
                throw new FormatException($"{device.Name}: invalid DLMS HDLC baud rate or address (client 1–127, meter 1–16383).");
            if (dlms && device.DlmsSerial && (serialModes.ContainsKey(device.Endpoint) || !hdlcPorts.Add(device.Endpoint)) ||
                serial && hdlcPorts.Contains(device.Endpoint))
                throw new FormatException(UiLanguage.T($"COM-порт {device.Endpoint} уже назначен другому устройству.",
                    $"COM port {device.Endpoint} is already assigned to another device."));
            if (fins && (device.FinsSourceNode == 255 || device.FinsDestinationNode == 255))
                throw new FormatException(UiLanguage.T($"{device.Name}: укажи узлы FINS от 1 до 254 или 0 для авто.", $"{device.Name}: enter FINS nodes from 1 to 254 or 0 for automatic selection."));
            if (fins && (device.FinsLocalPort < 0 || device.FinsLocalPort > 65535))
                throw new FormatException(UiLanguage.T($"{device.Name}: локальный UDP-порт должен быть от 0 до 65535.", $"{device.Name}: local UDP port must be between 0 and 65535."));
            if (fins && device.FinsLocalPort != 0 && !finsPorts.Add(device.FinsLocalPort))
                throw new FormatException(UiLanguage.T($"{device.Name}: локальный UDP-порт уже используется другим устройством FINS.", $"{device.Name}: local UDP port is already used by another FINS device."));
            if (serial && (device.Unit < 1 || device.Unit > 247 || device.Baud < 300 ||
                device.Baud > 4000000 || device.StopBits != 1 && device.StopBits != 2 ||
                device.Parity != "None" && device.Parity != "Even" && device.Parity != "Odd"))
                throw new FormatException(UiLanguage.T($"{device.Name}: неверные параметры Modbus {device.Mode}.", $"{device.Name}: invalid Modbus {device.Mode} settings."));
            if (serial)
            {
                if (!serialModes.TryGetValue(device.Endpoint, out var existing)) serialModes.Add(device.Endpoint, device);
                else if (existing.Mode != device.Mode || existing.Baud != device.Baud ||
                    existing.Parity != device.Parity || existing.StopBits != device.StopBits)
                    throw new FormatException(UiLanguage.T($"{device.Endpoint}: у Modbus-устройств на одном порту должны совпадать режим, скорость, чётность и стоп-биты.", $"{device.Endpoint}: Modbus devices sharing this port must use the same mode, baud rate, parity and stop bits."));
            }
            if (device.Mode == "S7" && (device.Rack < 0 || device.Rack > 7 || device.Slot < 0 || device.Slot > 31 ||
                !Enum.TryParse(device.Cpu, out S7.Net.CpuType cpu) || !Enum.IsDefined(typeof(S7.Net.CpuType), cpu)))
                throw new FormatException(UiLanguage.T($"{device.Name}: неверный тип CPU, Rack или Slot.", $"{device.Name}: invalid CPU type, rack or slot."));
            if (device.Tags == null || device.Tags.Length == 0)
                throw new FormatException(UiLanguage.T($"{device.Name}: укажи хотя бы один тег.", $"{device.Name}: add at least one tag."));
            if (device.Mode == Iec61850Driver.Protocol && device.Tags.Any(tag => tag?.MmsFromReport == true) &&
                !Iec61850Driver.ValidReportReference(device.MmsReportReference))
                throw new FormatException(UiLanguage.T($"{device.Name}: укажи адрес RCB для тегов «Из отчёта».",
                    $"{device.Name}: set the RCB reference for tags marked From report."));
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in device.TagTables ?? Array.Empty<string>())
                if (string.IsNullOrWhiteSpace(table) || table != table.Trim() || table.Length > 60 || !tables.Add(table))
                    throw new FormatException(UiLanguage.T($"{device.Name}: имена таблиц должны быть уникальными и содержать от 1 до 60 символов.", $"{device.Name}: table names must be unique and contain 1 to 60 characters."));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in device.Tags)
            {
                if (tag == null || !Enum.IsDefined(typeof(TagDataType), tag.DataType))
                    throw new FormatException(UiLanguage.T($"{device.Name}: неверный тип тега.", $"{device.Name}: invalid tag type."));
                if (!string.IsNullOrEmpty(tag.Table) && !tables.Contains(tag.Table))
                    throw new FormatException(UiLanguage.T($"{device.Name} / {tag.Name}: таблица «{tag.Table}» отсутствует в проекте.", $"{device.Name} / {tag.Name}: table “{tag.Table}” is missing from the project."));
                TagProcessing.Validate(device, tag);
                try { TagCsv.Validate(tag, device.Mode == "S7", names, fins, mc, mbus, iec, dlms, device.Mode); }
                catch (FormatException error) { throw new FormatException($"{device.Name} / {tag.Name}: {error.Message}", error); }
            }
            PollBlock.ValidateGroups(device.Tags);
        }
        _ = new UaAccounts(project);
        CalculationEngine.Validate(project);
    }
}
