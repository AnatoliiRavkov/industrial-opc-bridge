using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal static class Program
{
    internal const string ProductName = "Industrial OPC Bridge";
#if IEC61850_MMS
    private const string Version = "0.1.70";
#else
    private const string Version = "0.1.95";
#endif
    internal const string WindowTitle = ProductName + " " + Version;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--service")
        {
            using var service = new GatewayService();
            ServiceBase.Run(service);
            return;
        }
        UiLanguage.Load();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new GatewayForm());
    }
}

internal sealed partial class GatewayForm : Form
{
    private static readonly string DataFolder = UiLanguage.Folder;
    private static string ProjectFilter => UiLanguage.T("Проект OPC Bridge (*.xml)|*.xml|Все файлы (*.*)|*.*", "OPC Bridge project (*.xml)|*.xml|All files (*.*)|*.*");
    private static readonly string RecoveryProject = Path.Combine(DataFolder, "project.xml");
    private static readonly string[] ModbusFunctionLabels = { "Coils", "Discrete", "Holding", "Input" };
    private readonly List<DeviceConfiguration> devices = new();
    private Calculation[] calculations = Array.Empty<Calculation>();
    private UaAccount[] uaUsers = Array.Empty<UaAccount>();
    private bool requireUaLogin;
    private CalculationEngine lastCalculations;
    private readonly ListBox deviceList = new() { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None };
    private readonly TextBox deviceName = new() { Width = 120 };
    private readonly Button addDevice = new() { Text = UiLanguage.T("+ Устройство", "+ Device"), AutoSize = true };
    private readonly Button removeDevice = new() { Text = UiLanguage.T("Удалить", "Delete"), AutoSize = true };
    private readonly ComboBox cpu = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 92 };
    private readonly NumericUpDown rack = Numeric(0, 7, 46);
    private readonly NumericUpDown slot = Numeric(0, 31, 46);
    private readonly NumericUpDown s7Port = Numeric(1, 65535, 68);
    private readonly NumericUpDown finsPort = Numeric(1, 65535, 68);
    private readonly NumericUpDown mcPort = Numeric(1, 65535, 68);
    private readonly NumericUpDown mbusPort = Numeric(1, 65535, 68);
    private readonly NumericUpDown bacnetPort = Numeric(1, 65535, 67);
    private readonly NumericUpDown adsTcp = Numeric(1, 65535, 67);
    private readonly NumericUpDown mmsPort = Numeric(1, 65535, 67);
    private readonly TextBox mmsReport = new() { Width = 270, MaxLength = 240 };
    private readonly NumericUpDown logixPort = Numeric(1, 65535, 67);
    private readonly NumericUpDown logixSlot = Numeric(-1, 255, 61);
    private readonly NumericUpDown adsAmsPort = Numeric(1, 65535, 61);
    private readonly TextBox adsSource = new() { Width = 102 };
    private readonly TextBox adsTarget = new() { Width = 102 };
    private readonly CheckBox mbusScale = new() { Text = UiLanguage.T("Пересчёт по VIF", "Apply VIF scaling"), AutoSize = true };
    private readonly NumericUpDown iecPort = Numeric(1, 65535, 68);
    private readonly NumericUpDown iecStation = Numeric(1, 65534, 65);
    private readonly NumericUpDown iecInterrogation = Numeric(0, 86400, 65);
    private readonly NumericUpDown iecCounters = Numeric(0, 86400, 65);
    private readonly NumericUpDown dlmsPort = Numeric(1, 65535, 68);
    private readonly CheckBox dlmsSerial = new() { Text = "HDLC", AutoSize = true };
    private readonly ComboBox dlmsCom = new() { Width = 84 };
    private readonly NumericUpDown dlmsBaud = Numeric(300, 4000000, 68);
    private readonly NumericUpDown dlmsClient = Numeric(1, 65535, 64);
    private readonly CheckBox dlmsLogin = new() { Text = UiLanguage.T("Пароль (LLS)", "Password (LLS)"), AutoSize = true };
    private readonly TextBox dlmsPassword = new() { UseSystemPasswordChar = true, Width = 114, MaxLength = 64, Enabled = false };
    private string dlmsStoredPassword;
    private readonly CheckBox dlmsScale = new() { Text = UiLanguage.T("Пересчёт регистров", "Scale registers"), AutoSize = true };
    private readonly NumericUpDown dlmsServer = Numeric(1, 65535, 64);
    private readonly CheckBox iecUtc = new() { Text = UiLanguage.T("Время станции UTC", "Station time is UTC"), AutoSize = true };
    private readonly NumericUpDown mcNetwork = HexNumber(255, 0, 42);
    private readonly NumericUpDown mcStation = HexNumber(255, 0xFF, 42);
    private readonly NumericUpDown mcModuleIo = HexNumber(65535, 0x03FF, 58);
    private readonly NumericUpDown mcMultidropStation = HexNumber(255, 0, 42);
    private readonly NumericUpDown finsLocalPort = Numeric(0, 65535, 68);
    private readonly NumericUpDown finsSource = Numeric(0, 254, 48);
    private readonly NumericUpDown finsDestination = Numeric(0, 254, 48);
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox parity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox endpoint = new() { Width = 135 };
    private readonly NumericUpDown tcpPort = Numeric(1, 65535, 68);
    private readonly NumericUpDown baud = Numeric(300, 4000000, 78);
    private readonly NumericUpDown stops = Numeric(1, 2, 42);
    private readonly NumericUpDown unit = Numeric(0, 255, 50);
    private Label unitLabel;
    private readonly NumericUpDown interval = Numeric(10, 3600000, 75);
    private readonly ToolStripMenuItem uaSettings = new(UiLanguage.T("Сетевые настройки…", "Network settings…"));
    private readonly ToolStripMenuItem uaCertificates = new(UiLanguage.T("Сертификаты…", "Certificates…"));
    private readonly NumericUpDown timeout = Numeric(50, 30000, 70);
    private readonly NumericUpDown retries = Numeric(0, 5, 43);
    private readonly NumericUpDown reconnect = Numeric(0, 60000, 70);
    private readonly TagGrid tags = new() { Dock = DockStyle.Fill, AllowUserToResizeRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly FlowLayoutPanel connection = new() { Dock = DockStyle.Fill, AutoScroll = true,
        FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(15, 10, 15, 0) };
    private readonly FlowLayoutPanel transport = new() { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
    private readonly FlowLayoutPanel dlmsOptions = new() { AutoSize = true, Margin = Padding.Empty, WrapContents = false, Visible = false };
    private readonly Button start = new() { Text = UiLanguage.T("Запустить", "Start"), AutoSize = true };
    private readonly Button stop = new() { Text = UiLanguage.T("Остановить", "Stop"), AutoSize = true, Enabled = false };
    private readonly Button write = new() { Text = UiLanguage.T("Записать…", "Write value…"), AutoSize = true, Enabled = false };
    private readonly Button diagnosticButton = new() { Text = UiLanguage.T("Диагностика…", "Diagnostics…"), AutoSize = true };
    private readonly ToolStripMenuItem importTags = new(UiLanguage.T("Импорт CSV…", "Import CSV…"));
    private readonly ToolStripMenuItem exportTags = new(UiLanguage.T("Экспорт CSV…", "Export CSV…"));
    private readonly ToolStripMenuItem openProject = new(UiLanguage.T("Открыть проект…", "Open project…"));
    private readonly ToolStripMenuItem saveProject = new(UiLanguage.T("Сохранить", "Save"));
    private readonly ToolStripMenuItem saveProjectAs = new(UiLanguage.T("Сохранить как…", "Save as…"));
    private readonly Label status = new() { Dock = DockStyle.Bottom, Padding = new Padding(6), AutoSize = true };
    private readonly Timer refresh = new() { Interval = 300 };
    private readonly object resultsLock = new();
    private readonly Dictionary<(int device, int tag), (string value, string quality)> results = new();
    private UaRuntime runtime;
    private DiagnosticsForm diagnosticWindow;
    private (string name, string mode, DeviceDiagnostics diagnostics)[] diagnosticRows =
        Array.Empty<(string, string, DeviceDiagnostics)>();
    private int selected = -1;
    private string projectPath;
    private string savedSnapshot;
    private bool busy, closing, changingDevice;
    private bool networkEnabled, allowNetworkWrites;
    private int uaPort;
    private int uaSessionLimit;
    private string uaAddress = "127.0.0.1";
    private readonly DemoDevices demo;
    private string SelectedProtocol => (string)mode.SelectedItem ?? "";

    internal GatewayForm() : this(null) { }

    private GatewayForm(DemoDevices demo)
    {
        this.demo = demo;
        Icon = Icon.ExtractAssociatedIcon(typeof(GatewayForm).Assembly.Location);
        UpdateTitle();
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(900, 480);
        ClientSize = new Size(1200, 700);
        StartPosition = FormStartPosition.CenterScreen;
        mode.Items.AddRange(new object[] { "TCP", "RTU", "ASCII", "S7", "FINS/UDP", McDriver.Protocol, MbusDriver.Protocol,
            Iec104Driver.Protocol, DlmsDriver.Protocol, BacnetIpDriver.Protocol, AdsDriver.Protocol, LogixDriver.Protocol, SiemensUaDriver.Protocol });
#if IEC61850_MMS
        mode.Items.Insert(mode.Items.IndexOf(LogixDriver.Protocol), Iec61850Driver.Protocol);
#endif
        mode.FormattingEnabled = true;
        mode.Format += (_, e) => e.Value = ProtocolName((string)e.ListItem);
        cpu.Items.AddRange(new object[] { "S7200", "S7200Smart", "S7300", "S7400", "S71200", "S71500" });
        s7Port.Value = 102;
        finsPort.Value = 9600;
        mcPort.Value = 5000;
        mbusPort.Value = 2001;
        bacnetPort.Value = 47808;
        adsTcp.Value = 48898;
        mmsPort.Value = 102;
        logixPort.Value = 44818;
        iecPort.Value = 2404;
        iecInterrogation.Value = 60;
        dlmsPort.Value = 4059;
        dlmsClient.Value = 16;
        dlmsLogin.CheckedChanged += (_, _) => dlmsPassword.Enabled = dlmsLogin.Checked;
        dlmsServer.Value = 1;
        parity.Items.AddRange(new object[] { "None", "Even", "Odd" });
        mode.Width = 168;
        parity.Width = 70;
        BuildConnectionFields();
        tags.Columns.Add("Name", UiLanguage.T("Имя тега", "Tag name"));
        tags.Columns.Add("Function", UiLanguage.T("Функция Modbus (1–4)", "Modbus function (1–4)"));
        tags.Columns.Add("Address", UiLanguage.T("Адрес с 0", "Zero-based address"));
        var types = new DataGridViewComboBoxColumn { Name = "Type", HeaderText = UiLanguage.T("Тип", "Type"), FillWeight = 85 };
        types.Items.AddRange(Enum.GetNames(typeof(TagDataType)));
        tags.Columns.Add(types);
        tags.Columns.Add(new DataGridViewTextBoxColumn { Name = "StringLength", HeaderText = UiLanguage.T("Строка, байт", "String bytes"), FillWeight = 65 });
        tags.Columns.Add(new DataGridViewCheckBoxColumn { Name = "SwapBytes", HeaderText = "Swap bytes", FillWeight = 60 });
        tags.Columns.Add(new DataGridViewCheckBoxColumn { Name = "ReverseWords", HeaderText = "Reverse words", FillWeight = 65 });
        tags.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Writable", HeaderText = UiLanguage.T("Запись из UA", "UA write") });
        tags.Columns.Add("Value", UiLanguage.T("Значение", "Value"));
        tags.Columns.Add("Quality", UiLanguage.T("Качество / ошибка", "Quality / error"));
        tags.Columns.Add(new DataGridViewTextBoxColumn { Name = "TableKey", Visible = false });
        tags.Columns.Add(new DataGridViewTextBoxColumn { Name = "Comment", HeaderText = UiLanguage.T("Комментарий", "Comment"), Visible = false });
        tags.Columns.Add(new DataGridViewCheckBoxColumn { Name = "MmsFromReport", HeaderText = UiLanguage.T("Из отчёта", "From report"), Visible = false, FillWeight = 70 });
        tags.Columns.Add(new DataGridViewTextBoxColumn { Name="Processing",Visible=false,ReadOnly=true,ValueType=typeof(object) });
        tags.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != tags.Columns["Value"].Index || e.Value == null) return;
            var t = tags.Rows[e.RowIndex].Cells["Processing"].Value as TagConfiguration;
            if (string.IsNullOrEmpty(t?.EngineeringUnit)) return;
            e.Value = $"{e.Value} {t.EngineeringUnit}";
            e.FormattingApplied = true;
        };
        tags.Columns["Value"].ReadOnly = true;
        tags.Columns["Quality"].ReadOnly = true;
        WireTagEditors();
        BuildWorkspace();
        mode.SelectedIndexChanged += (_, _) => UpdateTransport();
        dlmsSerial.CheckedChanged += (_, _) => UpdateTransport();
        siemensSecurity.Click += (_, _) => EditSiemensSecurity();
        dlmsCom.DropDown += (_, _) =>
        {
            var selectedPort = dlmsCom.Text;
            dlmsCom.Items.Clear();
            dlmsCom.Items.AddRange(System.IO.Ports.SerialPort.GetPortNames().OrderBy(name => name).ToArray());
            dlmsCom.Text = selectedPort;
        };
        deviceList.SelectedIndexChanged += (_, _) => SelectDevice();
        addDevice.Click += (_, _) => AddDevice();
        removeDevice.Click += (_, _) => RemoveDevice();
        start.Click += async (_, _) => await StartServer();
        stop.Click += async (_, _) => await StopServer();
        write.Click += async (_, _) => await EditValue(tags.CurrentCell?.RowIndex ?? -1);
        diagnosticButton.Click += (_, _) => OpenDiagnostics();
        uaSettings.Click += (_, _) => EditUaSettings();
        uaCertificates.Click += (_, _) =>
        {
            using var dialog = new UaCertificatesForm(DataFolder, UaSettings(), runtime == null && !busy);
            dialog.ShowDialog(this);
        };
        importTags.Click += (_, _) => ImportTags();
        exportTags.Click += (_, _) => ExportTags();
        openProject.Click += (_, _) => OpenProject();
        saveProject.Click += (_, _) => SaveProject(false);
        saveProjectAs.Click += (_, _) => SaveProject(true);
        tags.CellDoubleClick += async (_, args) =>
        {
            if (args.ColumnIndex == tags.Columns["Value"].Index) await EditValue(args.RowIndex);
        };
        tags.SelectionChanged += (_, _) => RefreshWriteButton();
        refresh.Tick += (_, _) => ShowResults();
        FormClosing += HandleClosing;
        if (demo == null) LoadSettings();
        else
        {
            ApplyProject(demo.Project());
            status.Text = UiLanguage.T("Демо. Выбери устройство для поиска тегов или запусти OPC UA. Пароль DLMS для LLS — demo.",
                "Demo. Select a device to discover tags or start OPC UA. The DLMS LLS password is demo.");
        }
    }

    private void OpenDemo()
    {
        try
        {
            using var simulators = new DemoDevices();
            using var window = new GatewayForm(simulators);
            window.ShowDialog(this);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, UiLanguage.T("Ошибка демо", "Demo failed"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private GatewayProject UaSettings() => new()
    {
        UaPort = uaPort, NetworkEnabled = networkEnabled, UaAddress = uaAddress,
        UaSessionLimit = uaSessionLimit,
        AllowNetworkWrites = allowNetworkWrites,
    };

    private void EditUaSettings()
    {
        using var dialog = new UaSettingsForm(UaSettings());
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var settings = dialog.Settings;
        uaPort = settings.UaPort;
        uaSessionLimit = settings.UaSessionLimit;
        networkEnabled = settings.NetworkEnabled;
        uaAddress = settings.UaAddress;
        allowNetworkWrites = settings.AllowNetworkWrites;
    }

    private void OpenDiagnostics()
    {
        if (diagnosticWindow == null || diagnosticWindow.IsDisposed)
        {
            diagnosticWindow = new DiagnosticsForm(() => diagnosticRows);
            diagnosticWindow.Show(this);
        }
        else diagnosticWindow.Activate();
    }

    private static NumericUpDown Numeric(int min, int max, int width) =>
        new() { Minimum = min, Maximum = max, Width = width };

    private static NumericUpDown HexNumber(int max, int value, int width) =>
        new() { Maximum = max, Value = value, Width = width, Hexadecimal = true };

    private static Label Add(FlowLayoutPanel panel, string label, Control control)
    {
        var caption = new Label { Text = label, AutoSize = true, Margin = new Padding(5, 7, 2, 0) };
        panel.Controls.Add(caption);
        panel.Controls.Add(control);
        return caption;
    }

    private void UpdateTransport()
    {
        transport.Controls.Clear();
        dlmsOptions.Visible = SelectedProtocol == DlmsDriver.Protocol;
        endpoint.Enabled = !(SelectedProtocol == DlmsDriver.Protocol && dlmsSerial.Checked);
        if (Drivers.IsSerialModbus(SelectedProtocol))
        {
            Add(transport, UiLanguage.T("Бод", "Baud"), baud);
            transport.Controls.Add(parity);
            Add(transport, UiLanguage.T("Стоп", "Stop bits"), stops);
            if (SelectedProtocol == "ASCII")
                transport.Controls.Add(new Label { Text = UiLanguage.T("7 бит", "7 data bits"), AutoSize = true, Margin = new Padding(3, 7, 0, 0) });
        }
        else if (SelectedProtocol == "S7")
        {
            Add(transport, "TCP", s7Port);
            transport.Controls.Add(cpu);
            Add(transport, "Rack", rack);
            Add(transport, "Slot", slot);
        }
        else if (SelectedProtocol == "FINS/UDP")
        {
            Add(transport, "UDP", finsPort);
            Add(transport, UiLanguage.T("UDP ПК", "Local UDP"), finsLocalPort);
            Add(transport, UiLanguage.T("Узел ПК", "Local node"), finsSource);
            Add(transport, UiLanguage.T("Узел ПЛК", "PLC node"), finsDestination);
            transport.Controls.Add(new Label { Text = UiLanguage.T("0 = авто", "0 = auto"), AutoSize = true, Margin = new Padding(3, 7, 0, 0) });
        }
        else if (SelectedProtocol == McDriver.Protocol)
        {
            Add(transport, "TCP", mcPort);
            Add(transport, "Net (hex)", mcNetwork);
            Add(transport, "Station", mcStation);
            Add(transport, "Module I/O", mcModuleIo);
            Add(transport, "Multidrop", mcMultidropStation);
        }
        else if (SelectedProtocol == Iec104Driver.Protocol)
        {
            Add(transport, "TCP", iecPort);
            Add(transport, UiLanguage.T("Адрес станции", "Station address"), iecStation);
            Add(transport, UiLanguage.T("Общий опрос, с", "General poll, s"), iecInterrogation);
            Add(transport, UiLanguage.T("Счётчики, с", "Counters, s"), iecCounters);
            commandTips.SetToolTip(iecCounters, UiLanguage.T("0 отключает отдельный опрос счётчиков. Запрос читает текущие значения без заморозки и сброса.",
                "0 disables separate counter interrogation. The request reads current values without freezing or resetting."));
            transport.Controls.Add(iecUtc);
            commandTips.SetToolTip(iecStation, UiLanguage.T("Общий адрес (CA) из настроек станции IEC-104. Это отдельный параметр от IP.",
                "Common address (CA) in the station configuration. It is separate from the IP address."));
            commandTips.SetToolTip(iecInterrogation, UiLanguage.T("0 — общий опрос только после подключения.",
                "0 sends a general interrogation only after connecting."));
            commandTips.SetToolTip(iecUtc, UiLanguage.T("Отметь, если станция передаёт время UTC. Иначе используется часовой пояс этого ПК.",
                "Check this if the station sends UTC. Otherwise the PC time zone is used."));
        }
        else if (SelectedProtocol == DlmsDriver.Protocol)
        {
            transport.Controls.Add(dlmsSerial);
            if (dlmsSerial.Checked)
            {
                Add(transport, "COM", dlmsCom);
                Add(transport, "8N1", dlmsBaud);
            }
            else Add(transport, "TCP", dlmsPort);
            Add(transport, UiLanguage.T("Клиент", "Client address"), dlmsClient);
            Add(transport, UiLanguage.T("Счётчик", "Meter address"), dlmsServer);
            commandTips.SetToolTip(dlmsPassword, UiLanguage.T("Новый пароль. Пустое поле сохраняет ранее заданный. LLS передаёт пароль без шифрования.",
                "New password. Leave blank to keep the stored one. LLS sends the password without encryption."));
            commandTips.SetToolTip(dlmsClient, UiLanguage.T("Адрес клиента (SAP). Для открытого профиля начни с 16.",
                "Client address (SAP). Try 16 for the public profile."));
            commandTips.SetToolTip(dlmsServer, UiLanguage.T("Адрес логического устройства из настроек счётчика или шлюза.",
                "The logical device address from the meter or gateway settings."));
        }
        else if (SelectedProtocol == MbusDriver.Protocol)
        {
            Add(transport, "TCP", mbusPort);
            transport.Controls.Add(mbusScale);
            commandTips.SetToolTip(mbusScale, UiLanguage.T("Пересчитывает энергию, объём, расход, мощность, температуру, массу и давление по основным кодам VIF. Расширенные коды выдаются без пересчёта.",
                "Scales energy, volume, flow, power, temperature, mass and pressure using primary VIF codes. Extended codes are returned raw."));
        }
        else if (SelectedProtocol == BacnetIpDriver.Protocol) Add(transport, "UDP", bacnetPort);
        else if (SelectedProtocol == Iec61850Driver.Protocol)
        {
            Add(transport, "TCP", mmsPort);
            Add(transport, "RCB", mmsReport);
            commandTips.SetToolTip(mmsReport, UiLanguage.T("Свободный блок отчётов, например IEDLD0/LLN0.RP.Report01.",
                "An unused report control block, for example IEDLD0/LLN0.RP.Report01."));
        }
        else if (SelectedProtocol == LogixDriver.Protocol)
        {
            Add(transport, "TCP", logixPort);
            Add(transport, UiLanguage.T("Слот процессора", "CPU slot"), logixSlot);
            transport.Controls.Add(new Label { AutoSize = true, Margin = new Padding(5, 7, 0, 0),
                Text = UiLanguage.T("−1 = прямое подключение", "−1 = direct connection") });
        }
        else if (SelectedProtocol == AdsDriver.Protocol)
        {
            Add(transport, "TCP", adsTcp);
            Add(transport, UiLanguage.T("AMS клиента", "Client AMS"), adsSource);
            Add(transport, UiLanguage.T("AMS ПЛК", "PLC AMS"), adsTarget);
            Add(transport, "ADS", adsAmsPort);
            commandTips.SetToolTip(adsSource, UiLanguage.T("AMS Net ID этого ПК, указанный в маршруте на контроллере.", "The client AMS Net ID configured in the controller's route."));
            commandTips.SetToolTip(adsAmsPort, UiLanguage.T("851 — первый PLC Runtime TwinCAT 3.", "851 is the first TwinCAT 3 PLC runtime."));
        }
        else if (SelectedProtocol == SiemensUaDriver.Protocol)
        {
            transport.Controls.Add(siemensSecurity);
            transport.Controls.Add(siemensSubscribe);
            commandTips.SetToolTip(endpoint, UiLanguage.T("Адрес OPC UA сервера ПЛК. Поддерживается анонимное подключение без защиты канала.",
                "PLC OPC UA endpoint, for example opc.tcp://192.168.1.10:4840."));
        }
        else if (SelectedProtocol == "TCP")
            Add(transport, "TCP", tcpPort);
        var mbus = SelectedProtocol == MbusDriver.Protocol;
        var iec = SelectedProtocol == Iec104Driver.Protocol;
        var dlms = SelectedProtocol == DlmsDriver.Protocol;
        unitLabel.Text = mbus ? UiLanguage.T("Адрес счётчика", "Meter address") : "Unit ID";
        unitLabel.Visible = unit.Visible = mbus || Drivers.IsModbus(SelectedProtocol);
        var symbolic = Drivers.UsesSymbol(SelectedProtocol);
        tags.Columns["Function"].Visible = !mbus && !iec && !symbolic;
        tags.Columns["Writable"].Visible = !mbus && !iec && !dlms && !symbolic;
        tags.Columns["MmsFromReport"].Visible = SelectedProtocol == Iec61850Driver.Protocol;
        QueueTagWarnings();
        tags.Columns["Function"].MinimumWidth = Drivers.IsModbus(SelectedProtocol) ? 126 : 40;
        tags.Columns[1].HeaderText = SelectedProtocol switch
        {
            "S7" => UiLanguage.T("Область DBn/I/Q/M", "Area DBn/I/Q/M"),
            "FINS/UDP" => UiLanguage.T("Область DM/CIO/WR/HR", "Area DM/CIO/WR/HR"),
            McDriver.Protocol => UiLanguage.T("Область D/M/X/Y/B/W/R", "Area D/M/X/Y/B/W/R"),
            DlmsDriver.Protocol => UiLanguage.T("Класс / атрибут", "Class / attribute"),
            _ => UiLanguage.T("Функция", "Function"),
        };
        tags.Columns[2].HeaderText = SelectedProtocol switch
        {
            "S7" => UiLanguage.T("Байт или байт.бит", "Byte or byte.bit"),
            "FINS/UDP" => UiLanguage.T("Слово или слово.бит", "Word or word.bit"),
            McDriver.Protocol => UiLanguage.T("Адрес (X/Y/B/W — hex)", "Address (X/Y/B/W hex)"),
            MbusDriver.Protocol => UiLanguage.T("Запись (с 0)", "Record (from 0)"),
            Iec104Driver.Protocol => UiLanguage.T("Номер сигнала (IOA)", "Signal number (IOA)"),
            DlmsDriver.Protocol => "OBIS",
            BacnetIpDriver.Protocol => UiLanguage.T("Объект (AI:0)", "Object (AI:0)"),
            AdsDriver.Protocol => UiLanguage.T("Переменная (MAIN.Speed)", "Symbol (MAIN.Speed)"),
            Iec61850Driver.Protocol => UiLanguage.T("Атрибут IEC 61850", "IEC 61850 attribute"),
            SiemensUaDriver.Protocol => "OPC UA NodeId",
            LogixDriver.Protocol => UiLanguage.T("Имя тега (Speed)", "Tag name (Speed)"),
            _ => UiLanguage.T("Адрес с 0", "Zero-based address"),
        };
    }

    private void LoadSettings()
    {
        var project = new GatewayProject();
        try
        {
            if (File.Exists(RecoveryProject)) project = ProjectFiles.Load(RecoveryProject);
            status.Text = UiLanguage.T("Укажи устройство и теги, затем запусти сервер.", "Add a device and tags, then start the server.");
        }
        catch (Exception error)
        {
            status.Text = error.GetBaseException().Message;
        }
        ApplyProject(project);
    }

    private void ApplyProject(GatewayProject project)
    {
        devices.Clear();
        devices.AddRange(project.Devices);
        calculations = project.Calculations ?? Array.Empty<Calculation>();
        uaUsers = project.UaUsers ?? Array.Empty<UaAccount>();
        requireUaLogin = project.RequireUaLogin;
        lastCalculations = null;
        lock (resultsLock) results.Clear();
        diagnosticRows = Array.Empty<(string, string, DeviceDiagnostics)>();
        uaPort = project.UaPort;
        uaSessionLimit = project.UaSessionLimit;
        networkEnabled = project.NetworkEnabled;
        uaAddress = project.UaAddress;
        allowNetworkWrites = project.AllowNetworkWrites;
        RefreshDevices(devices.Count == 0 ? -1 : 0);
        savedSnapshot = ProjectFiles.Snapshot(CaptureProject());
        UpdateTitle();
    }

    private GatewayProject CaptureProject()
    {
        if (selected >= 0) devices[selected] = GetConfiguration();
        var project = UaSettings();
        project.Devices = devices.ToArray();
        project.Calculations = calculations;
        project.UaUsers = uaUsers;
        project.RequireUaLogin = requireUaLogin;
        return project;
    }

    private void UpdateTitle() => Text = demo != null ? $"{Program.WindowTitle} · {UiLanguage.T("Демо", "Demo")}"
        : projectPath == null ? Program.WindowTitle
        : $"{Program.WindowTitle} — {Path.GetFileName(projectPath)}";

    private bool HasUnsavedChanges()
    {
        try { return ProjectFiles.Snapshot(CaptureProject()) != savedSnapshot; }
        catch (Exception error) when (error is InvalidOperationException || error is FormatException) { return true; }
    }

    private void OpenProject()
    {
        if (runtime != null || busy) return;
        using var dialog = new OpenFileDialog { Filter = ProjectFilter, Title = UiLanguage.T("Открыть проект", "Open project") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var project = ProjectFiles.Load(dialog.FileName);
            if (HasUnsavedChanges())
            {
                var choice = MessageBox.Show(this, UiLanguage.T("Сохранить изменения текущего проекта перед открытием другого?", "Save changes to this project before opening another one?"),
                    UiLanguage.T("Открыть проект", "Open project"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (choice == DialogResult.Cancel || choice == DialogResult.Yes && !SaveProject(false)) return;
                if (choice == DialogResult.Yes && string.Equals(projectPath, dialog.FileName, StringComparison.OrdinalIgnoreCase))
                    project = ProjectFiles.Load(dialog.FileName);
            }
            projectPath = dialog.FileName;
            ApplyProject(project);
            status.Text = UiLanguage.T($"Проект открыт. Устройств: {devices.Count}.", $"Project opened. Devices: {devices.Count}.");
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, UiLanguage.T("Ошибка открытия проекта", "Could not open project"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private bool SaveProject(bool choosePath)
    {
        if (runtime != null || busy) return false;
        try
        {
            var project = CaptureProject();
            var path = projectPath;
            if (choosePath || path == null)
            {
                using var dialog = new SaveFileDialog
                {
                    Filter = ProjectFilter, Title = UiLanguage.T("Сохранить проект", "Save project"), DefaultExt = "xml",
                    FileName = path == null ? "opc-project.xml" : Path.GetFileName(path),
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                path = dialog.FileName;
            }
            ProjectFiles.Save(path, project);
            projectPath = path;
            savedSnapshot = ProjectFiles.Snapshot(project);
            UpdateTitle();
            status.Text = UiLanguage.T($"Проект сохранён. Устройств: {devices.Count}.", $"Project saved. Devices: {devices.Count}.");
            return true;
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, UiLanguage.T("Ошибка сохранения проекта", "Could not save project"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void LoadConnection(DeviceConfiguration config)
    {
        backupChannel=config.Backup;
        backupProtocol=config.Mode;
        deviceName.Text = config.Name;
        mode.SelectedItem = mode.Items.Contains(config.Mode) ? config.Mode : "TCP";
        parity.SelectedItem = parity.Items.Contains(config.Parity) ? config.Parity : "Even";
        cpu.SelectedItem = cpu.Items.Contains(config.Cpu) ? config.Cpu : "S71500";
        endpoint.Text = config.Endpoint;
        siemensSecure = config.SiemensUaSecure;
        siemensSubscribe.Checked = config.SiemensUaSubscribe;
        siemensCertificate = config.SiemensUaTrustedCertificate;
        siemensUser = config.SiemensUaUser;
        siemensPassword = config.SiemensUaPassword;
        dlmsCom.Text = config.DlmsSerial ? config.Endpoint : "";
        dlmsSerial.Checked = config.DlmsSerial;
        SetValue(dlmsBaud, config.Baud);
        if (config.Mode == "S7") SetValue(s7Port, config.Port);
        else if (config.Mode == "FINS/UDP") SetValue(finsPort, config.Port);
        else if (config.Mode == McDriver.Protocol) SetValue(mcPort, config.Port);
        else if (config.Mode == MbusDriver.Protocol) SetValue(mbusPort, config.Port);
        else if (config.Mode == Iec104Driver.Protocol) SetValue(iecPort, config.Port);
        else if (config.Mode == DlmsDriver.Protocol) SetValue(dlmsPort, config.Port);
        else if (config.Mode == BacnetIpDriver.Protocol) SetValue(bacnetPort, config.Port);
        else if (config.Mode == AdsDriver.Protocol) SetValue(adsTcp, config.Port);
        else if (config.Mode == Iec61850Driver.Protocol) SetValue(mmsPort, config.Port);
        else if (config.Mode == LogixDriver.Protocol) SetValue(logixPort, config.Port);
        else SetValue(tcpPort, config.Port);
        SetValue(logixSlot, config.LogixSlot);
        mmsReport.Text = config.MmsReportReference;
        adsSource.Text = config.AdsSource;
        adsTarget.Text = config.AdsTarget;
        SetValue(adsAmsPort, config.AdsPort);
        SetValue(iecStation, config.IecStation);
        SetValue(iecInterrogation, config.IecInterrogationSeconds);
        SetValue(iecCounters, config.IecCounterSeconds);
        iecUtc.Checked = config.IecTimeIsUtc;
        mbusScale.Checked = config.MbusScaleValues;
        SetValue(dlmsClient, config.DlmsClient);
        dlmsStoredPassword = config.DlmsPasswordProtected;
        dlmsLogin.Checked = !string.IsNullOrEmpty(dlmsStoredPassword);
        dlmsPassword.Clear();
        dlmsScale.Checked = config.DlmsScaleValues;
        SetValue(dlmsServer, config.DlmsServer);
        SetValue(mcNetwork, config.McNetwork);
        SetValue(mcStation, config.McStation);
        SetValue(mcModuleIo, config.McModuleIo);
        SetValue(mcMultidropStation, config.McMultidropStation);
        SetValue(finsSource, config.FinsSourceNode);
        SetValue(finsDestination, config.FinsDestinationNode);
        SetValue(finsLocalPort, config.FinsLocalPort);
        SetValue(rack, config.Rack);
        SetValue(slot, config.Slot);
        SetValue(baud, config.Baud);
        SetValue(stops, config.StopBits);
        SetValue(unit, config.Unit);
        SetValue(interval, config.Interval);
        SetValue(timeout, config.TimeoutMs);
        SetValue(retries, config.ReadRetries);
        SetValue(reconnect, config.ReconnectDelayMs);
    }

    private void LoadDevice(DeviceConfiguration config)
    {
        LoadConnection(config);
        tableNames.Clear();
        tableNames.AddRange(config.TagTables ?? Array.Empty<string>());
        ShowTags(config.Tags ?? Array.Empty<TagConfiguration>());
        RefreshTables(0);
        ShowResults();
    }

    private void ShowTags(IEnumerable<TagConfiguration> values)
    {
        tags.Rows.Clear();
        foreach (var tag in values) AppendTagRow(tag);
    }

    private int AppendTagRow(TagConfiguration tag) => tags.Rows.Add(TagCells(tag));

    private object[] TagCells(TagConfiguration tag) => new object[]
    {
        tag.Name, SelectedProtocol == "FINS/UDP" ? tag.FinsArea.ToString()
                : SelectedProtocol == McDriver.Protocol ? tag.McArea.ToString()
                : SelectedProtocol == "S7" ? (tag.S7Area == S7Area.DB ? $"DB{tag.DataBlock}" : tag.S7Area.ToString())
                : SelectedProtocol == DlmsDriver.Protocol ? $"{tag.DataBlock}/{tag.Function}"
                : tag.Function.ToString(),
                SelectedProtocol == "FINS/UDP" ? TagCsv.FinsAddress(tag)
                    : SelectedProtocol == McDriver.Protocol ? TagCsv.McAddress(tag)
                    : SelectedProtocol == Iec104Driver.Protocol ? tag.IecIoa.ToString()
                    : SelectedProtocol == DlmsDriver.Protocol ? tag.DlmsObis
                    : Drivers.UsesSymbol(SelectedProtocol) ? tag.Symbol
                    : SelectedProtocol == "S7" ? TagCsv.S7Address(tag) : tag.Address.ToString(),
                tag.DataType.ToString(), tag.StringLength, tag.SwapBytes, tag.ReverseWords, tag.Writable,
                null, null, tag.Table, tag.Comment, tag.MmsFromReport, tag.Copy(),
    };

    private void RefreshDevices(int index)
    {
        changingDevice = true;
        deviceList.Items.Clear();
        foreach (var device in devices) deviceList.Items.Add(device.Name);
        deviceList.SelectedIndex = index;
        selected = index;
        if (index >= 0) LoadDevice(devices[index]);
        else
        {
            tableNames.Clear();
            tags.Rows.Clear();
            RefreshTables(-1);
        }
        tags.AllowUserToAddRows = runtime == null && index >= 0;
        changingDevice = false;
        UpdateDeviceHeading();
    }

    private bool CommitDevice()
    {
        if (runtime != null || selected < 0) return true;
        try
        {
            devices[selected] = GetConfiguration();
            return true;
        }
        catch (Exception error)
        {
            status.Text = error.Message;
            return false;
        }
    }

    private void SelectDevice()
    {
        if (changingDevice || deviceList.SelectedIndex < 0 || selected == deviceList.SelectedIndex) return;
        if (CommitDevice()) RefreshDevices(deviceList.SelectedIndex);
        else
        {
            changingDevice = true;
            deviceList.SelectedIndex = selected;
            changingDevice = false;
        }
    }

    private void AddDevice()
    {
        if (!CommitDevice()) return;
        var number = devices.Count + 1;
        while (devices.Any(device => device.Name.Equals($"Device{number}", StringComparison.OrdinalIgnoreCase))) number++;
        var device = EditConnection(new DeviceConfiguration { Name = $"Device{number}", Endpoint = "" });
        if (device == null) return;
        devices.Add(device);
        RefreshDevices(devices.Count - 1);
    }

    private void RemoveDevice()
    {
        if (selected < 0) return;
        if (MessageBox.Show(this, UiLanguage.T($"Удалить устройство «{devices[selected].Name}» и его теги?", $"Delete device “{devices[selected].Name}” and its tags?"),
            UiLanguage.T("Удаление устройства", "Delete device"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        DeleteSelectedDevice();
    }

    private void DeleteSelectedDevice()
    {
        devices.RemoveAt(selected);
        RefreshDevices(Math.Min(selected, devices.Count - 1));
        if (devices.Count == 0 && projectPath == null)
        {
            try
            {
                var project = CaptureProject();
                if (demo == null) ProjectFiles.Save(RecoveryProject, project);
                savedSnapshot = ProjectFiles.Snapshot(project);
            }
            catch (Exception error) { status.Text = error.GetBaseException().Message; }
        }
    }

    private static void SetValue(NumericUpDown field, int value) =>
        field.Value = Math.Max(field.Minimum, Math.Min(field.Maximum, value));

    private static bool TryS7Area(string value, out ushort db, out S7Area area)
    {
        db = 0;
        var text = value ?? "";
        if (Enum.TryParse(text, true, out area) && area is S7Area.I or S7Area.Q or S7Area.M &&
            string.Equals(text, area.ToString(), StringComparison.OrdinalIgnoreCase)) return true;
        area = S7Area.DB;
        if (text.StartsWith("DB", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);
        return ushort.TryParse(text, out db) && db > 0;
    }

    private TagConfiguration[] ReadTagGrid()
    {
        tags.EndEdit();
        var isS7 = SelectedProtocol == "S7";
        var fins = SelectedProtocol == "FINS/UDP";
        var mc = SelectedProtocol == McDriver.Protocol;
        var mbus = SelectedProtocol == MbusDriver.Protocol;
        var iec = SelectedProtocol == Iec104Driver.Protocol;
        var dlms = SelectedProtocol == DlmsDriver.Protocol;
        var symbolic = Drivers.UsesSymbol(SelectedProtocol);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configuredTags = new List<TagConfiguration>();
        foreach (DataGridViewRow row in tags.Rows)
        {
            if (row.IsNewRow) continue;
            var name = Convert.ToString(row.Cells[0].Value)?.Trim() ?? "";
            var enteredArea = Convert.ToString(row.Cells[1].Value)?.Trim();
            ushort area = 3;
            FinsArea finsArea = FinsArea.DM;
            McArea mcArea = McArea.D;
            S7Area s7Area = S7Area.DB;
            int ioa = 0, bit = -1;
            ushort address = 0;
            var enteredAddress = Convert.ToString(row.Cells[2].Value).Trim();
            ushort classId = 0;
            byte attribute = 0;
            if (dlms)
            {
                if (!DlmsDriver.TryObject(enteredArea ?? "", out classId, out attribute) || !DlmsDriver.TryObis(enteredAddress, out var obis))
                    throw new FormatException(UiLanguage.T($"Строка {row.Index + 1}: укажи OBIS и класс/атрибут, например 3/2.",
                        $"Row {row.Index + 1}: enter the OBIS and class/attribute, for example 3/2."));
                enteredAddress = string.Join(".", obis);
            }
            else if (!symbolic && ((!mbus && !iec && (fins ? !TagCsv.TryFinsArea(enteredArea, out finsArea)
                : mc ? !TagCsv.TryMcArea(enteredArea, out mcArea)
                : isS7 ? !TryS7Area(enteredArea, out area, out s7Area)
                : !ushort.TryParse(enteredArea, out area) || area < 1 || !isS7 && area > 4))
                || (iec ? !TagCsv.TryIecAddress(enteredAddress, out ioa)
                    : !TagCsv.TryAddress(enteredAddress, fins ? 15 : isS7 ? 7 : -1, out address, out bit, mc ? mcArea : (McArea?)null))))
            {
                throw new InvalidOperationException(iec ? UiLanguage.T($"Строка {row.Index + 1}: укажи номер сигнала от 0 до 16777215.",
                    $"Row {row.Index + 1}: enter a signal number from 0 to 16777215.")
                    : mbus ? UiLanguage.T($"Строка {row.Index + 1}: укажи номер записи M-Bus с нуля.", $"Row {row.Index + 1}: enter a zero-based M-Bus record number.")
                    : fins ? UiLanguage.T($"Строка {row.Index + 1}: укажи область DM, CIO, WR или HR и адрес слова или бита, например 100.03.", $"Row {row.Index + 1}: enter area DM, CIO, WR or HR, and a word or bit address such as 100.03.")
                    : mc ? UiLanguage.T($"Строка {row.Index + 1}: укажи область D/M/X/Y/B/W/R и адрес. Для X/Y/B/W адрес шестнадцатеричный.", $"Row {row.Index + 1}: enter area D/M/X/Y/B/W/R and an address. Use hex for X/Y/B/W.")
                    : isS7
                    ? UiLanguage.T($"Строка {row.Index + 1}: укажи область DBn, I, Q или M и адрес байта или бита, например 20.3.", $"Row {row.Index + 1}: enter area DBn, I, Q or M, and a byte or bit address such as 20.3.")
                    : UiLanguage.T($"Строка {row.Index + 1}: укажи уникальное имя, функцию 1–4 и адрес 0–65535.", $"Row {row.Index + 1}: enter a unique name, function 1–4 and address 0–65535."));
            }
            var write = row.Cells["Writable"].Value is bool enabled && enabled;
            var selectedType = Convert.ToString(row.Cells["Type"].Value);
            if (!Enum.TryParse(selectedType, out TagDataType type)) type = TagDataType.Auto;
            var length = 16;
            var swapBytes = row.Cells["SwapBytes"].Value is true;
            var reverseWords = row.Cells["ReverseWords"].Value is true;
            if (type == TagDataType.String)
            {
                var entered = Convert.ToString(row.Cells["StringLength"].Value);
                if (!string.IsNullOrWhiteSpace(entered) && !int.TryParse(entered, out length) || length < 1 || length > 246)
                    throw new InvalidOperationException(UiLanguage.T($"Строка {row.Index + 1}: длина String должна быть от 1 до 246 байт.", $"Row {row.Index + 1}: string length must be between 1 and 246 bytes."));
            }
            var tag = new TagConfiguration
            {
                Name = name, Function = dlms ? attribute : isS7 ? (byte)3 : (byte)area,
                DataBlock = dlms ? classId : isS7 ? area : (ushort)1,
                DlmsObis = dlms ? enteredAddress : "",
                Symbol = symbolic ? enteredAddress : "",
                MmsFromReport = SelectedProtocol == Iec61850Driver.Protocol && row.Cells["MmsFromReport"].Value is true,
                FinsArea = finsArea, FinsBit = fins ? bit : -1,
                S7Area = s7Area, S7Bit = isS7 ? bit : -1,
                Table = Convert.ToString(row.Cells["TableKey"].Value),
                Comment = Convert.ToString(row.Cells["Comment"].Value),
                McArea = mcArea,
                Address = address, IecIoa = ioa, Writable = write, DataType = type, StringLength = length,
                SwapBytes = swapBytes, ReverseWords = reverseWords,
            };
            if (row.Cells["Processing"].Value is TagConfiguration settings) TagProcessing.Copy(settings,tag);
            if (!tag.Writable) tag.VerifyWrite=false;
            try { TagCsv.Validate(tag, isS7, names, fins, mc, mbus, iec, dlms, SelectedProtocol); }
            catch (FormatException error)
            {
                throw new FormatException(UiLanguage.T($"Строка {row.Index + 1}: {error.Message}", $"Row {row.Index + 1}: {error.Message}"), error);
            }
            configuredTags.Add(tag);
        }
        return configuredTags.ToArray();
    }

    private DeviceConfiguration GetConfiguration() => ReadConnection(ReadTagGrid());

    private DeviceConfiguration ReadConnection(TagConfiguration[] configuredTags, bool adding = false)
    {
        var configuredName = deviceName.Text.Trim();
        if (configuredName.Length == 0 || configuredName.Any(character => !char.IsLetterOrDigit(character) && character != '_' && character != '-')
            || devices.Where((_, index) => adding || index != selected).Any(device => device.Name.Equals(configuredName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(UiLanguage.T("Имя устройства должно быть уникальным. Используй буквы, цифры, «_» и «-».", "Use a unique device name with letters, digits, underscores or hyphens."));
        if (SelectedProtocol.Length == 0)
            throw new InvalidOperationException(UiLanguage.T("Выбери драйвер устройства.", "Select a device driver."));
        var serialDlms = SelectedProtocol == DlmsDriver.Protocol && dlmsSerial.Checked;
        var targetEndpoint = (serialDlms ? dlmsCom.Text : endpoint.Text).Trim();
        if (string.IsNullOrWhiteSpace(targetEndpoint))
            throw new InvalidOperationException(UiLanguage.T("Укажи адрес устройства.", "Enter the device address."));
        if (Drivers.IsSerialModbus(SelectedProtocol) && (unit.Value < 1 || unit.Value > 247))
            throw new InvalidOperationException(UiLanguage.T($"Для Modbus {SelectedProtocol} укажи Unit ID 1–247.", $"Enter a unit ID from 1 to 247 for Modbus {SelectedProtocol}."));
        if (SelectedProtocol == MbusDriver.Protocol && unit.Value > 250)
            throw new InvalidOperationException(UiLanguage.T("Укажи адрес счётчика M-Bus от 0 до 250.", "Enter an M-Bus meter address from 0 to 250."));
        if (SelectedProtocol == SiemensUaDriver.Protocol && !SiemensUaDriver.IsEndpoint(targetEndpoint))
            throw new InvalidOperationException("OPC UA endpoint example: opc.tcp://192.168.1.10:4840");
        string password = null;
        if (SelectedProtocol == AdsDriver.Protocol && (!AdsDriver.NetId(adsSource.Text.Trim(), out _) || !AdsDriver.NetId(adsTarget.Text.Trim(), out _)))
            throw new InvalidOperationException(UiLanguage.T("Укажи AMS Net ID клиента и ПЛК из шести чисел через точку.",
                "Enter the client and PLC AMS Net IDs as six dot-separated numbers."));
        if (SelectedProtocol == DlmsDriver.Protocol && dlmsLogin.Checked)
        {
            if (dlmsPassword.Text.Length > 0)
            {
                dlmsStoredPassword = DlmsDriver.ProtectPassword(dlmsPassword.Text);
                dlmsPassword.Clear();
            }
            password = dlmsStoredPassword;
            if (string.IsNullOrEmpty(password))
                throw new InvalidOperationException(UiLanguage.T("Введи пароль для профиля LLS.", "Enter the password for the LLS profile."));
        }
        var resultDevice = new DeviceConfiguration
        {
            Name = configuredName, Mode = SelectedProtocol, Endpoint = targetEndpoint,
            Backup=backupProtocol==SelectedProtocol ? backupChannel : null,
            Port = (int)(SelectedProtocol switch
            {
                "FINS/UDP" => finsPort.Value,
                McDriver.Protocol => mcPort.Value,
                MbusDriver.Protocol => mbusPort.Value,
                Iec104Driver.Protocol => iecPort.Value,
                DlmsDriver.Protocol => dlmsPort.Value,
                BacnetIpDriver.Protocol => bacnetPort.Value,
                AdsDriver.Protocol => adsTcp.Value,
                Iec61850Driver.Protocol => mmsPort.Value,
                LogixDriver.Protocol => logixPort.Value,
                "S7" => s7Port.Value,
                _ => tcpPort.Value,
            }),
            FinsSourceNode = (byte)finsSource.Value, FinsDestinationNode = (byte)finsDestination.Value,
            FinsLocalPort = (int)finsLocalPort.Value,
            AdsSource = adsSource.Text.Trim(), AdsTarget = adsTarget.Text.Trim(), AdsPort = (ushort)adsAmsPort.Value,
            LogixSlot = (int)logixSlot.Value,
            SiemensUaSecure = SelectedProtocol == SiemensUaDriver.Protocol && siemensSecure,
            SiemensUaSubscribe = SelectedProtocol == SiemensUaDriver.Protocol && siemensSubscribe.Checked,
            SiemensUaTrustedCertificate = SelectedProtocol == SiemensUaDriver.Protocol ? siemensCertificate : null,
            SiemensUaUser = SelectedProtocol == SiemensUaDriver.Protocol ? siemensUser : null,
            SiemensUaPassword = SelectedProtocol == SiemensUaDriver.Protocol ? siemensPassword : null,
            MmsReportReference = mmsReport.Text.Trim(),
            MbusScaleValues = mbusScale.Checked,
            IecStation = (ushort)iecStation.Value, IecInterrogationSeconds = (int)iecInterrogation.Value, IecTimeIsUtc = iecUtc.Checked,
            IecCounterSeconds = (int)iecCounters.Value,
            DlmsClient = (ushort)dlmsClient.Value, DlmsServer = (ushort)dlmsServer.Value,
            DlmsScaleValues = dlmsScale.Checked,
            DlmsSerial = serialDlms,
            DlmsPasswordProtected = password,
            McNetwork = (byte)mcNetwork.Value, McStation = (byte)mcStation.Value, McModuleIo = (ushort)mcModuleIo.Value,
            McMultidropStation = (byte)mcMultidropStation.Value,
            Cpu = cpu.Text, Rack = (short)rack.Value, Slot = (short)slot.Value,
            Baud = (int)(serialDlms ? dlmsBaud.Value : baud.Value), StopBits = (int)stops.Value, Parity = parity.Text,
            Unit = (byte)unit.Value, Interval = (int)interval.Value, UaPort = uaPort, Tags = configuredTags,
            TagTables = adding ? Array.Empty<string>() : tableNames.ToArray(),
            TimeoutMs = (int)timeout.Value, ReadRetries = (int)retries.Value, ReconnectDelayMs = (int)reconnect.Value,
        };
        resultDevice.Backup?.Validate(resultDevice);
        foreach (var item in configuredTags) TagProcessing.Validate(resultDevice,item);
        PollBlock.ValidateGroups(configuredTags);
        return resultDevice;
    }

    private void ImportTags()
    {
        if (runtime != null || busy || selected < 0) return;
        using var dialog = new OpenFileDialog { Filter = UiLanguage.T("CSV (*.csv)|*.csv|Все файлы (*.*)|*.*", "CSV (*.csv)|*.csv|All files (*.*)|*.*"), Title = UiLanguage.T("Импорт тегов", "Import tags") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var issues = new List<string>();
            var incoming = TagCsv.Import(dialog.FileName, SelectedProtocol == "S7", SelectedProtocol == "FINS/UDP",
                SelectedProtocol == McDriver.Protocol, SelectedProtocol == MbusDriver.Protocol,
                SelectedProtocol == Iec104Driver.Protocol, SelectedProtocol == DlmsDriver.Protocol, issues, SelectedProtocol);
            if (!PreviewImport(incoming, issues)) return;
            var current = ReadTagGrid();
            var table = ActiveTable;
            foreach (var tag in incoming) tag.Table = table;
            var otherTables = tables.SelectedIndex == 0 ? Array.Empty<TagConfiguration>()
                : current.Where(tag => !string.Equals(tag.Table, table, StringComparison.OrdinalIgnoreCase)).ToArray();
            IEnumerable<TagConfiguration> kept = otherTables;
            if (current.Length > otherTables.Length)
            {
                var replaceTarget = tables.SelectedIndex == 0 ? UiLanguage.T("устройства", "the device") : UiLanguage.T("выбранной таблицы", "the selected table");
                var choice = MessageBox.Show(this,
                    UiLanguage.T($"Да — заменить теги {replaceTarget}. Нет — добавить к существующим.", $"Yes replaces the tags in {replaceTarget}. No appends to the existing tags."),
                    UiLanguage.T("Импорт тегов", "Import tags"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (choice == DialogResult.Cancel) return;
                if (choice == DialogResult.No)
                {
                    kept = current;
                }
            }
            var names = new HashSet<string>(kept.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var tag in incoming)
                if (!names.Add(tag.Name)) throw new FormatException(UiLanguage.T($"Тег «{tag.Name}» уже есть у устройства.", $"The device already has a tag named “{tag.Name}”."));
            var merged = kept.Concat(incoming).ToArray();
            PollBlock.ValidateGroups(merged);
            ShowTags(merged);
            FilterTags();
            status.Text = UiLanguage.T($"CSV: импортировано тегов — {incoming.Length}.", $"CSV import completed. Tags: {incoming.Length}.");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is FormatException || error is InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, UiLanguage.T("Ошибка импорта", "Import failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportTags()
    {
        if (busy || selected < 0) return;
        try
        {
            var values = runtime == null ? ReadTagGrid() : devices[selected].Tags;
            if (tables.SelectedIndex > 0)
                values = values.Where(tag => string.Equals(tag.Table, ActiveTable, StringComparison.OrdinalIgnoreCase)).ToArray();
            using var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", Title = UiLanguage.T("Экспорт тегов", "Export tags"),
                DefaultExt = "csv", FileName = "tags.csv" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            TagCsv.Export(dialog.FileName, values, SelectedProtocol == "FINS/UDP", SelectedProtocol == McDriver.Protocol,
                SelectedProtocol == "S7", SelectedProtocol == Iec104Driver.Protocol, SelectedProtocol == DlmsDriver.Protocol, SelectedProtocol);
            if (runtime == null) status.Text = UiLanguage.T($"CSV: экспортировано тегов — {values.Length}.", $"CSV export completed. Tags: {values.Length}.");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is FormatException)
        {
            MessageBox.Show(this, error.Message, UiLanguage.T("Ошибка экспорта", "Export failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task StartServer()
    {
        if (devices.Count == 0) return;
        busy = true;
        start.Enabled = false;
        importTags.Enabled = false;
        openProject.Enabled = false;
        saveProject.Enabled = false;
        saveProjectAs.Enabled = false;
        connection.Enabled = false;
        RefreshTableActions();
        uaSettings.Enabled = false;
        deviceList.Enabled = false;
        deviceName.Enabled = false;
        addDevice.Enabled = false;
        removeDevice.Enabled = false;
        var next = new UaRuntime();
        try
        {
            var config = CaptureProject();
            tags.ReadOnly = true;
            tags.AllowUserToAddRows = false;
            tags.AllowUserToDeleteRows = false;
            if (demo == null) ProjectFiles.Save(RecoveryProject, config);
            if (projectPath == null) savedSnapshot = ProjectFiles.Snapshot(config);
            status.Text = UiLanguage.T("Запуск OPC UA…", "Starting OPC UA…");
            var progress = new Progress<string>(message =>
            {
                if (busy && runtime == null) status.Text = message;
            });
            var runtimeFolder = demo == null ? DataFolder : Path.Combine(DataFolder, "demo");
            await Task.Run(() => next.Start(config, runtimeFolder, (device, tag, value, quality) =>
            {
                lock (resultsLock)
                {
                    if (value == null && results.TryGetValue((device, tag), out var previous) && previous.value != null)
                    {
                        value = previous.value;
                        quality = UiLanguage.T($"Устарело · {quality}", $"Stale · {quality}");
                    }
                    results[(device, tag)] = (value, quality);
                }
            }, progress));
            runtime = next;
            lastCalculations = next.Calculations;
            diagnosticRows = config.Devices.Select((device, index) =>
                (device.Name, device.Mode, next.Diagnostics[index])).ToArray();
            var security = config.NetworkEnabled
                ? config.AllowNetworkWrites && WritePolicy.Permitted(true) ? UiLanguage.T("SignAndEncrypt · чтение и запись", "SignAndEncrypt · read and write") : UiLanguage.T("SignAndEncrypt · только чтение", "SignAndEncrypt · read only")
                : WritePolicy.Permitted(true) ? UiLanguage.T("локальный", "local") : UiLanguage.T("локальный · только чтение","local · read only");
            status.Text = UiLanguage.T($"OPC UA   {config.EndpointUrl()}   ·   {security}   ·   Устройств: {devices.Count}", $"OPC UA   {config.EndpointUrl()}   ·   {security}   ·   Devices: {devices.Count}");
            stop.Enabled = true;
            deviceList.Enabled = true;
            refresh.Start();
        }
        catch (Exception error)
        {
            status.Text = error.GetBaseException().Message;
            SetEditable();
        }
        finally { busy = false; RefreshWriteButton(); RefreshTableActions(); }
    }

    private void ShowResults()
    {
        var filterChanged = false;
        lock (resultsLock)
        {
            for (var index = 0; index < tags.Rows.Count; index++)
            {
                if ((tags.Rows[index].Visible || errorFilter.Checked) && results.TryGetValue((selected, index), out var result))
                {
                    var value = tags.Rows[index].Cells["Value"];
                    var quality = tags.Rows[index].Cells["Quality"];
                    if (!Equals(value.Value, result.value)) value.Value = result.value;
                    if (!Equals(quality.Value, result.quality))
                    {
                        var failed = HasTagError(tags.Rows[index]);
                        quality.Value = result.quality;
                        filterChanged |= failed != HasTagError(tags.Rows[index]);
                        quality.Style.ForeColor = result.quality == "Good" ? Color.DarkGreen : Color.Firebrick;
                        UpdateTagWarning(tags.Rows[index]);
                    }
                }
            }
        }
        if (errorFilter.Checked && filterChanged) ApplyTagVisibility();
        if (runtime != null && selected >= 0 && selected < diagnosticRows.Length)
        {
            var stats = diagnosticRows[selected].diagnostics.Snapshot();
            var summary = UiLanguage.T($"{stats.state} · ответов {stats.responses} · ошибок {stats.errors} · переподключений {stats.reconnects} · успех {stats.success:HH:mm:ss}",
                $"{stats.state} · {stats.responses} responses · {stats.errors} errors · {stats.reconnects} reconnects · last success {stats.success:HH:mm:ss}");
            if (deviceDetail.Text != summary)
            {
                deviceDetail.Text = summary;
                commandTips.SetToolTip(deviceDetail, summary);
            }
        }
    }

    private async Task StopServer()
    {
        if (runtime == null) return;
        busy = true;
        stop.Enabled = false;
        write.Enabled = false;
        refresh.Stop();
        try
        {
            await runtime.Stop();
            status.Text = UiLanguage.T("OPC UA остановлен.", "OPC UA stopped.");
        }
        catch (Exception error)
        {
            status.Text = error.GetBaseException().Message;
        }
        finally
        {
            runtime = null;
            lock (resultsLock) results.Clear();
            SetEditable();
            busy = false;
            UpdateDeviceHeading();
            RefreshTableActions();
        }
    }

    private bool CanEditValue(int row)
    {
        if (busy || runtime == null || selected < 0 || row < 0) return false;
        var device = devices[selected];
        return row < device.Tags.Length && device.Tags[row].Writable && Drivers.CanWrite(device, device.Tags[row]);
    }

    private void RefreshWriteButton() => write.Enabled = CanEditValue(tags.CurrentCell?.RowIndex ?? -1);

    private async Task EditValue(int row)
    {
        if (!CanEditValue(row)) return;
        if (!WritePolicy.Permitted(false))
        {
            MessageBox.Show(this,UiLanguage.T("У вашей учётной записи нет права записи. Проверьте «OPC UA → Права записи».",
                "Your account cannot write. Check OPC UA → Write permissions."),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return;
        }
        if (!Equals(tags.Rows[row].Cells["Quality"].Value,"Good"))
        {
            MessageBox.Show(this,UiLanguage.T("Для записи дождитесь качества Good.","Wait for Good quality before writing."),Text);
            return;
        }
        var deviceIndex = selected;
        var device = devices[deviceIndex];
        var tag = device.Tags[row];
        var type = TagProcessing.Output(device, tag);
        var current = Convert.ToString(tags.Rows[row].Cells["Value"].Value) ?? "";
        using var editor = new Form
        {
            Text = UiLanguage.T("Запись значения", "Write value"), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false,
            MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(330, 130),
        };
        var description = new Label
        {
            Text = $"{device.Name} · {tag.Name} ({type}) {tag.EngineeringUnit}",
            Location = new Point(12, 12), Size = new Size(306, 20), AutoEllipsis = true,
        };
        var input = new TextBox { Text = current, Location = new Point(12, 36), Width = 306 };
        var tip = new Label
        {
            Text = type switch
            {
                TagDataType.Boolean => UiLanguage.T("0 / 1 или False / True", "0 / 1 or False / True"),
                TagDataType.String => UiLanguage.T($"До {tag.StringLength} байт", $"Up to {tag.StringLength} bytes"),
                _ => UiLanguage.T($"Введите значение типа {type}", $"Enter a value of type {type}"),
            },
            Location = new Point(12, 62), Size = new Size(306, 20),
        };
        var confirm = new Button { Text = UiLanguage.T("Записать", "Write"), Location = new Point(148, 95), Width = 82 };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), DialogResult = DialogResult.Cancel, Location = new Point(236, 95), Width = 82 };
        Opc.Ua.Variant value = default;
        confirm.Click += (_, _) =>
        {
            if (!TagCodec.TryParse(type, input.Text, out var entered))
            {
                tip.ForeColor = Color.Firebrick;
                input.Focus();
                input.SelectAll();
                return;
            }
            value = TagCodec.ToVariant(entered);
            editor.DialogResult = DialogResult.OK;
        };
        editor.Controls.AddRange(new Control[] { description, input, tip, confirm, cancel });
        editor.AcceptButton = confirm;
        editor.CancelButton = cancel;
        editor.Shown += (_, _) => { input.Focus(); input.SelectAll(); };
        if (editor.ShowDialog(this) != DialogResult.OK || !CanEditValue(row)) return;
        string proposed = TagCodec.Display(TagCodec.FromVariant(type,value));
        string warning = UiLanguage.T("Подтвердите запись в устройство","Confirm device write") +
            $"\n\n{device.Name} · {device.Endpoint} · {device.Mode}\n{tag.Name} ({type})\n\n" +
            UiLanguage.T("Было — ","Current — ") + current + "\n" + UiLanguage.T("Записать — ","Write — ") + proposed + " " + tag.EngineeringUnit;
        if (MessageBox.Show(this,warning,editor.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes || !CanEditValue(row)) return;

        busy = true;
        stop.Enabled = false;
        write.Enabled = false;
        deviceList.Enabled = false;
        try
        {
            var result = await runtime.WriteFromMonitor(deviceIndex, row, value, current);
            if (Opc.Ua.ServiceResult.IsBad(result))
                MessageBox.Show(this, result.ToString(), UiLanguage.T("Ошибка записи", "Write failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            else
            {
                var display = TagCodec.Display(TagCodec.FromVariant(type, value));
                lock (resultsLock) results[(deviceIndex, row)] = (display, "Good");
                ShowResults();
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, UiLanguage.T("Ошибка записи", "Write failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            busy = false;
            stop.Enabled = true;
            deviceList.Enabled = true;
            RefreshWriteButton();
        }
    }

    private void SetEditable()
    {
        tags.ReadOnly = false;
        tags.AllowUserToAddRows = selected >= 0;
        tags.AllowUserToDeleteRows = true;
        start.Enabled = true;
        importTags.Enabled = true;
        openProject.Enabled = true;
        saveProject.Enabled = true;
        saveProjectAs.Enabled = true;
        connection.Enabled = true;
        uaSettings.Enabled = true;
        deviceList.Enabled = true;
        deviceName.Enabled = true;
        addDevice.Enabled = true;
        RefreshTableActions();
    }

    private async void HandleClosing(object sender, FormClosingEventArgs args)
    {
        if (closing) return;
        if (busy) { args.Cancel = true; return; }
        if (runtime == null) return;
        args.Cancel = true;
        await StopServer();
        closing = true;
        Close();
    }
}
