using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.ServiceProcess;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private static readonly Color Navy = Color.FromArgb(25, 40, 61);
    private static readonly Color Ink = Color.FromArgb(30, 47, 68);
    private static readonly Color Muted = Color.FromArgb(84, 102, 126);
    private static readonly Color Line = Color.FromArgb(219, 226, 235);
    private static readonly Color Sidebar = Color.FromArgb(240, 244, 249);
    private static readonly Color Accent = Color.FromArgb(34, 99, 182);
    private readonly List<string> tableNames = new();
    private readonly Button addBatch = new() { AutoSize = true, Text = UiLanguage.T("Добавить группу…", "Add batch…") };
    private readonly ListBox tables = new() { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None };
    private readonly Label deviceHeading = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.BottomLeft };
    private readonly Label deviceDetail = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button deviceSettings = new() { Text = UiLanguage.T("Подключение…", "Connection…"), AutoSize = true };
    private readonly Button addTable = new() { Text = UiLanguage.T("+ Таблица", "+ Table"), AutoSize = true };
    private readonly Button tableOptions = new() { Text = UiLanguage.T("Изменить…", "Manage…"), AutoSize = true };
    private readonly Button addTag = new() { Text = UiLanguage.T("+ Тег", "+ Tag"), AutoSize = true };
    private readonly Button moveTag = new() { Text = UiLanguage.T("В таблицу…", "Move…"), AutoSize = true };
    private readonly Button csvMenu = new() { Text = UiLanguage.T("Обмен ▾", "Exchange ▾"), AutoSize = true };
    private readonly Button findIec = new() { Text = UiLanguage.T("Найти сигналы…", "Find signals…"), AutoSize = true, Visible = false };
    private readonly TextBox tagSearch = new() { Dock = DockStyle.Fill, AccessibleName = UiLanguage.T("Поиск тегов", "Search tags") };
    private readonly CheckBox errorFilter = new() { AutoSize = true, Text = UiLanguage.T("Ошибки", "Errors"), Margin = new Padding(4, 5, 0, 0) };
    private readonly Button probeDevice = new() { AutoSize = true, Text = UiLanguage.T("Проверить связь", "Test connection") };
    private readonly Label serverState = new() { AutoSize = true, Margin = new Padding(10, 3, 0, 0), Padding = new Padding(9, 4, 9, 4) };
    private readonly Label serviceState = new() { AutoSize = true, Margin = new Padding(6, 3, 0, 0), Padding = new Padding(9, 4, 9, 4) };
    private readonly Timer serviceRefresh = new() { Interval = 2000 };
    private bool rebuildingTables;
    private string ActiveTable => tables.SelectedIndex <= 1 ? "" : tableNames[tables.SelectedIndex - 2];

    private void BuildWorkspace()
    {
        BackColor = Color.White;
        ForeColor = Ink;
        deviceHeading.Font = new Font(Font.FontFamily, 18, FontStyle.Bold);
        deviceDetail.ForeColor = Muted;
        status.Dock = DockStyle.Fill;
        status.BackColor = Sidebar;
        status.ForeColor = Ink;
        status.AutoEllipsis = true;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(14, 0, 14, 0);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 5 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var row in new[] { new RowStyle(SizeType.Absolute, 48), new RowStyle(SizeType.Absolute, 48),
            new RowStyle(SizeType.Percent, 100), new RowStyle(SizeType.Absolute, 1), new RowStyle(SizeType.Absolute, 30) })
            root.RowStyles.Add(row);
        Controls.Add(root);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Navy, ColumnCount = 2 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.Controls.Add(new Label
        {
            Text = Program.ProductName, Font = new Font(Font.FontFamily, 12, FontStyle.Bold), ForeColor = Color.White,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(15, 0, 0, 0), Margin = Padding.Empty,
        }, 0, 0);
        var menu = new MenuStrip { BackColor = Navy, ForeColor = Color.White, Dock = DockStyle.None, Anchor = AnchorStyles.Left, Padding = Padding.Empty };
        var project = new ToolStripMenuItem(UiLanguage.T("Проект", "Project"));
        project.DropDownItems.AddRange(new ToolStripItem[] { openProject, saveProject, saveProjectAs });
        project.DropDownItems.Add(UiLanguage.T("Проверить NodeId и права…","Review NodeIds and permissions…"),null,(_,_)=>ReviewProject());
        project.DropDownItems.Add(new ToolStripSeparator());
        var findBacnetDevices = new ToolStripMenuItem(UiLanguage.T("Найти устройства BACnet/IP…", "Find BACnet/IP devices…"));
        findBacnetDevices.Click += (_, _) => FindBacnetDevices();
        project.DropDownItems.Add(findBacnetDevices);
        project.DropDownOpening += (_, _) => findBacnetDevices.Enabled = runtime == null && !busy && !probingDevice;
        if (demo == null)
        {
            var openDemo = new ToolStripMenuItem(UiLanguage.T("Демо IEC-104 и DLMS…", "IEC-104 and DLMS demo…"));
            openDemo.Click += (_, _) => OpenDemo();
            project.DropDownItems.Add(openDemo);
        }
        else
        {
            var offline = new ToolStripMenuItem(UiLanguage.T("Имитировать обрыв связи", "Simulate connection loss")) { CheckOnClick = true };
            offline.CheckedChanged += (_, _) => demo.Offline = offline.Checked;
            var denied = new ToolStripMenuItem(UiLanguage.T("Запретить чтение DLMS", "Deny DLMS reads")) { CheckOnClick = true };
            denied.CheckedChanged += (_, _) => demo.DenyReading = denied.Checked;
            project.DropDownItems.AddRange(new ToolStripItem[] { offline, denied });
        }
        openProject.ShortcutKeys = Keys.Control | Keys.O;
        saveProject.ShortcutKeys = Keys.Control | Keys.S;
        var ua = new ToolStripMenuItem("OPC UA");
        var windowsService = new ToolStripMenuItem(UiLanguage.T("Служба Windows…", "Windows service…"));
        windowsService.Click += (_, _) =>
        {
            if (busy) return;
            using var dialog = new BridgeServiceForm(CaptureProject);
            dialog.ShowDialog(this);
            RefreshServiceBadge();
        };
        ua.DropDownItems.AddRange(new ToolStripItem[] { uaSettings, uaCertificates, windowsService });
        var accounts = ua.DropDownItems.Add(UiLanguage.T("Пользователи и доступ…","Users and access…"));
        var clients = ua.DropDownItems.Add(UiLanguage.T("Клиенты OPC UA…","OPC UA clients…"));
        ua.DropDownOpening += (_,_) =>
        {
            accounts.Enabled = !busy && runtime == null;
            clients.Enabled = !busy && runtime?.Clients != null;
        };
        clients.Click += (_,_) =>
        {
            var monitor = runtime?.Clients;
            if (monitor == null) return;
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var user = identity.Name;
            using var dialog = new UaClientsForm(request => System.Threading.Tasks.Task.Run(() => monitor.Process(request,user)));
            dialog.ShowDialog(this);
        };
        accounts.Click += (_,_) =>
        {
            try
            {
                using var dialog = new UaAccountsForm(CaptureProject());
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                uaUsers = dialog.Accounts;
                requireUaLogin = dialog.Required;
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,Text); }
        };
        ua.DropDownItems.Add(UiLanguage.T("Права записи…","Write permissions…"),null,(_,_) =>
        {
            try { using var settings = new WritePermissionsForm(); settings.ShowDialog(this); }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,Text); }
        });
        ua.DropDownItems.Add(UiLanguage.T("Журнал тегов…","Tag log…"),null,(_,_) =>
        {
            var journal = runtime?.Writes ?? new WriteJournal(demo == null ? DataFolder : System.IO.Path.Combine(DataFolder,"demo"));
            WriteLogForm.Open(this,() => System.Threading.Tasks.Task.Run(journal.Recent));
        });
        var view = new ToolStripMenuItem(UiLanguage.T("Вид", "View"));
        var options = new ToolStripMenuItem(UiLanguage.T("Параметры типов в таблице", "Show data type options")) { CheckOnClick = true };
        options.CheckedChanged += (_, _) => ShowTypeOptions(options.Checked);
        view.DropDownItems.Add(options);
        var plan = view.DropDownItems.Add(UiLanguage.T("Группы и план опроса…", "Scan groups and read plan…"));
        plan.Click += (_, _) => ShowPollPlan();
        view.DropDownOpening += (_, _) => plan.Enabled = CanShowPollPlan;
        var calc = view.DropDownItems.Add(UiLanguage.T("Расчёты и аварии…", "Calculations and alarms…"));
        calc.Click += (_,_) => ShowCalculations(false);
        var events = view.DropDownItems.Add(UiLanguage.T("Журнал событий…", "Event journal…"));
        events.Click += (_,_) => ShowCalculations(true);
        view.DropDownOpening += (_,_) => calc.Enabled = events.Enabled = !busy && !probingDevice;
        var language = new ToolStripMenuItem(UiLanguage.T("Язык", "Language"));
        foreach (var entry in new[] { (code: "ru", name: "Русский"), (code: "en", name: "English") })
        {
            var item = new ToolStripMenuItem(entry.name) { Checked = UiLanguage.Code == entry.code };
            item.Click += (_, _) =>
            {
                try
                {
                    UiLanguage.SavePreference(entry.code);
                    foreach (ToolStripMenuItem option in language.DropDownItems) option.Checked = option == item;
                    if (UiLanguage.Code != entry.code) MessageBox.Show(this,
                        entry.code == "en" ? $"English will be used the next time {Program.ProductName} opens."
                            : $"Русский язык будет применён при следующем запуске {Program.ProductName}.",
                        Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception error) { MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            language.DropDownItems.Add(item);
        }
        var about = new ToolStripMenuItem(UiLanguage.T("О программе", "About"));
        about.DropDownItems.Add(new ToolStripMenuItem(Program.WindowTitle) { Enabled = false });
        var report = new ToolStripMenuItem(UiLanguage.T("Отчёт для поддержки…", "Support report…"));
        report.Click += (_, _) =>
        {
            var info = Program.WindowTitle + $"\r\nWindows {Environment.OSVersion.Version} / process {IntPtr.Size*8} bit / CLR {Environment.Version}\r\nDevices={devices.Count} / local runtime={runtime != null} / active grid rows={tags.Rows.Count - (tags.NewRowIndex >= 0 ? 1 : 0)}";
            if (MessageBox.Show(this, info + "\r\n\r\n" + UiLanguage.T("Скопировать отчёт?", "Copy report?"), Program.WindowTitle,
                MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                try { Clipboard.SetText(info); }
                catch (System.Runtime.InteropServices.ExternalException ex) { MessageBox.Show(this, ex.Message); }
            }
        };
        about.DropDownItems.Add(report);
        void Link(string label, string url)
        {
            var item = new ToolStripMenuItem(label) { ToolTipText = url };
            item.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception error) { MessageBox.Show(this, error.Message + Environment.NewLine + url, Program.ProductName); }
            };
            about.DropDownItems.Add(item);
        }
        Link(UiLanguage.T("Сайт Scadora", "Scadora website"),
            UiLanguage.T("https://scadora.app/ru/tools/opc-bridge/", "https://scadora.app/tools/opc-bridge/"));
        Link("GitHub", "https://github.com/AnatoliiRavkov/industrial-opc-bridge");
        menu.Items.AddRange(new ToolStripItem[] { project, ua, view, language, about });
        header.Controls.Add(menu, 1, 0);
        MainMenuStrip = menu;
        root.Controls.Add(header, 0, 0);

        var serverTools = ToolRow(new Padding(12, 6, 8, 0), start, stop, diagnosticButton);
        serverTools.BackColor = Color.White;
        serverTools.Controls.Add(serverState);
        serverTools.Controls.Add(serviceState);
        serviceRefresh.Tick += (_, _) => RefreshServiceBadge();
        Shown += (_, _) => { RefreshServiceBadge(); serviceRefresh.Start(); };
        Disposed += (_, _) => serviceRefresh.Dispose();
        StyleButton(start, true);
        root.Controls.Add(serverTools, 0, 1);

        var work = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
        work.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 226));
        work.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        work.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(work, 0, 2);
        work.Controls.Add(new Panel { BackColor = Line, Dock = DockStyle.Fill, Margin = Padding.Empty }, 1, 0);
        var nav = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty,
            Padding = new Padding(12, 10, 12, 10), BackColor = Sidebar,
        };
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var row in new[] { new RowStyle(SizeType.Absolute, 29), new RowStyle(SizeType.Percent, 52),
            new RowStyle(SizeType.Absolute, 37), new RowStyle(SizeType.Absolute, 29),
            new RowStyle(SizeType.Percent, 48), new RowStyle(SizeType.Absolute, 37) })
            nav.RowStyles.Add(row);
        nav.Controls.Add(Section(UiLanguage.T("Устройства", "Devices")), 0, 0);
        nav.Controls.Add(deviceList, 0, 1);
        nav.Controls.Add(ToolRow(new Padding(0, 3, 0, 0), addDevice, removeDevice), 0, 2);
        nav.Controls.Add(Section(UiLanguage.T("Таблицы тегов", "Tag tables")), 0, 3);
        nav.Controls.Add(tables, 0, 4);
        nav.Controls.Add(ToolRow(new Padding(0, 3, 0, 0), addTable, tableOptions), 0, 5);
        work.Controls.Add(nav, 0, 0);
        StyleList(deviceList, true);
        StyleList(tables, false);

        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            Padding = new Padding(12, 2, 12, 8), Margin = Padding.Empty };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var row in new[] { new RowStyle(SizeType.Absolute, 34), new RowStyle(SizeType.Absolute, 27),
            new RowStyle(SizeType.Absolute, 36), new RowStyle(SizeType.Percent, 100) })
            main.RowStyles.Add(row);
        main.Controls.Add(deviceHeading, 0, 0);
        var tagTools = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        tagTools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tagTools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 325));
        tagTools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        deviceDetail.Margin = new Padding(4, 0, 4, 0);
        tagTools.Controls.Add(deviceDetail, 0, 0);
        var searchTools = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 4 };
        searchTools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 49));
        searchTools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchTools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchTools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchTools.Controls.Add(new Label { Text = UiLanguage.T("Поиск", "Search"), AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Left,
            ForeColor = Muted, Margin = new Padding(0, 5, 0, 0) }, 0, 0);
        searchTools.Controls.Add(tagSearch, 1, 0);
        searchTools.Controls.Add(errorFilter, 2, 0);
        probeDevice.Margin = new Padding(6, 0, 0, 0);
        searchTools.Controls.Add(probeDevice, 3, 0);
        tagTools.Controls.Add(searchTools, 1, 0);
        main.Controls.Add(tagTools, 0, 1);
        main.Controls.Add(ToolRow(new Padding(0, 3, 0, 0), deviceSettings, addTag, addBatch, write, findIec, moveTag, csvMenu), 0, 2);
        main.Controls.Add(tags, 0, 3);
        work.Controls.Add(main, 2, 0);
        root.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = Line, Margin = Padding.Empty }, 0, 3);
        root.Controls.Add(status, 0, 4);

        StyleGrid();
        SetCommandIcons();
        ShowTypeOptions(false);
        deviceSettings.Click += (_, _) => EditConnection();
        tables.SelectedIndexChanged += (_, _) => { if (!rebuildingTables) FilterTags(); };
        addTable.Click += (_, _) => EditTable(false);
        tableOptions.Click += (_, _) => ShowTableOptions();
        moveTag.Click += (_, _) => MoveCurrentTag();
        addTag.Click += (_, _) => InsertTag();
        addBatch.Click += (_, _) => AddDeviceTags();
        findIec.Click += (_, _) =>
        {
            if (SelectedProtocol == DlmsDriver.Protocol) FindDlmsObjects();
            else if (SelectedProtocol == SiemensUaDriver.Protocol) AddDeviceTags();
            else if (Drivers.UsesSymbol(SelectedProtocol)) FindNetworkObjects();
            else FindIecSignals();
        };
        tagSearch.TextChanged += (_, _) => FilterTags();
        errorFilter.CheckedChanged += (_, _) => FilterTags();
        probeDevice.Click += async (_, _) => await TestDevice();
        tagSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            tagSearch.Clear();
            e.SuppressKeyPress = true;
        };
        var csv = new ContextMenuStrip();
        var importTia = new ToolStripMenuItem(UiLanguage.T("Импорт из TIA Portal (.xlsx)…", "Import from TIA Portal (.xlsx)…"));
        var exportTia = new ToolStripMenuItem(UiLanguage.T("Экспорт в TIA Portal (.xlsx)…", "Export to TIA Portal (.xlsx)…"));
        var compareTia = new ToolStripMenuItem(UiLanguage.T("Сравнить DB с TIA XML…", "Compare DB with TIA XML…"));
        compareTia.Click += (_, _) => CompareTiaDb();
        importTia.Click += (_, _) => ImportTiaTags();
        exportTia.Click += (_, _) => ExportTiaTags();
        csv.Opening += (_, _) =>
        {
            compareTia.Enabled = importTia.Enabled = SelectedProtocol == "S7" && runtime == null && !busy && !probingDevice;
            exportTia.Enabled = SelectedProtocol == "S7" && !busy;
        };
        csv.Items.AddRange(new ToolStripItem[] { importTags, exportTags, new ToolStripSeparator(), importTia, exportTia, compareTia });
        var dlmsArchive = new ToolStripMenuItem(UiLanguage.T("Архив DLMS…", "DLMS archive…"));
        dlmsArchive.Click += (_, _) =>
        {
            try
            {
                using var archive = new DlmsArchiveForm(ReadConnection(Array.Empty<TagConfiguration>()));
                archive.ShowDialog(this);
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, dlmsArchive.Text); }
        };
        csv.Items.Add(dlmsArchive);
        var scl = new ToolStripMenuItem(UiLanguage.T("Импорт модели IEC 61850 (SCL)…", "Import IEC 61850 model (SCL)…"));
        var reports = new ToolStripMenuItem(UiLanguage.T("Отчёты IEC 61850…", "IEC 61850 reports…"));
        scl.Click += (_, _) => ImportScl();
        reports.Click += (_, _) => ShowMmsReports();
        var selectRcb = new ToolStripMenuItem(UiLanguage.T("Выбрать RCB…", "Select RCB…"));
        selectRcb.Click += (_, _) =>
        {
            try { ChooseMmsReportBlock(); }
            catch (Exception error) { MessageBox.Show(this, error.GetBaseException().Message, "IEC 61850"); }
        };
        csv.Items.AddRange(new ToolStripItem[] { scl, reports, selectRcb });
        csv.Opening += (_, _) =>
        {
            dlmsArchive.Visible = SelectedProtocol == DlmsDriver.Protocol;
            dlmsArchive.Enabled = runtime == null && !busy && !probingDevice;
            scl.Visible = reports.Visible = selectRcb.Visible = SelectedProtocol == Iec61850Driver.Protocol;
            scl.Enabled = reports.Enabled = selectRcb.Enabled = dlmsArchive.Enabled;
        };
        csvMenu.ContextMenuStrip = csv;
        csvMenu.Click += (_, _) => csv.Show(csvMenu, new Point(0, csvMenu.Height));
        tags.DefaultValuesNeeded += (_, e) => e.Row.Cells["TableKey"].Value = ActiveTable;
        tags.SelectionChanged += (_, _) => RefreshTableActions();
        tags.RowsRemoved += (_, _) => RefreshTableActions();
        WireTagFill();
        WireTagWarnings();
    }

    private void RefreshServiceBadge()
    {
        ServiceControllerStatus? state = null;
        string label;
        try
        {
            state = GatewayService.GetStatus();
            label = state switch
            {
                null => UiLanguage.T("Служба: не установлена", "Service: not installed"),
                ServiceControllerStatus.Running => UiLanguage.T("Служба: работает", "Service: running"),
                ServiceControllerStatus.Stopped => UiLanguage.T("Служба: остановлена", "Service: stopped"),
                ServiceControllerStatus.StartPending => UiLanguage.T("Служба: запуск", "Service: starting"),
                ServiceControllerStatus.StopPending => UiLanguage.T("Служба: остановка", "Service: stopping"),
                ServiceControllerStatus.Paused => UiLanguage.T("Служба: на паузе", "Service: paused"),
                _ => UiLanguage.T("Служба: ожидание", "Service: pending"),
            };
        }
        catch
        {
            label = UiLanguage.T("Служба: статус недоступен", "Service: status unavailable");
        }
        serviceState.Text = label;
        var running = state == ServiceControllerStatus.Running;
        serviceState.BackColor = running ? Color.FromArgb(223, 243, 232) : Sidebar;
        serviceState.ForeColor = running ? Color.FromArgb(20, 105, 63) : Muted;
    }

    private Label Section(string text) => new()
    {
        Text = text, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill,
        Font = new Font(Font, FontStyle.Bold), ForeColor = Ink,
    };

    private FlowLayoutPanel ToolRow(Padding padding, params Button[] buttons)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = padding, WrapContents = false };
        foreach (var button in buttons)
        {
            StyleButton(button, false);
            row.Controls.Add(button);
        }
        return row;
    }

    private static void StyleButton(Button button, bool primary)
    {
        button.Height = 27;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.Padding = new Padding(7, 0, 7, 0);
        button.Margin = new Padding(0, 0, 6, 0);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Accent : Line;
        button.BackColor = primary ? Accent : Color.White;
        button.ForeColor = primary ? Color.White : Ink;
    }

    private void StyleList(ListBox list, bool showProtocol)
    {
        list.BackColor = Sidebar;
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = showProtocol ? 41 : 28;
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var chosen = (e.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(chosen ? Color.FromArgb(216, 232, 251) : Sidebar))
                e.Graphics.FillRectangle(background, e.Bounds);
            if (chosen)
            {
                using var marker = new SolidBrush(Accent);
                e.Graphics.FillRectangle(marker, e.Bounds.Left, e.Bounds.Top, 3, e.Bounds.Height);
            }
            var text = Convert.ToString(list.Items[e.Index]);
            var bounds = new Rectangle(e.Bounds.Left + 9, e.Bounds.Top, e.Bounds.Width - 16, showProtocol ? 23 : e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, text, list.Font, bounds, Ink, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
            if (showProtocol && e.Index < devices.Count)
            {
                bounds.Y += 20;
                bounds.Height = 17;
                TextRenderer.DrawText(e.Graphics, ProtocolName(devices[e.Index].Mode), list.Font, bounds, Muted,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
            }
            if ((e.State & DrawItemState.Focus) != 0 && list.Focused) e.DrawFocusRectangle();
        };
    }

    private void StyleGrid()
    {
        tags.Margin = Padding.Empty;
        tags.BackgroundColor = Color.White;
        tags.BorderStyle = BorderStyle.None;
        tags.GridColor = Line;
        tags.EnableHeadersVisualStyles = false;
        tags.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        tags.ColumnHeadersHeight = 29;
        tags.ColumnHeadersDefaultCellStyle.BackColor = Sidebar;
        tags.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        tags.ColumnHeadersDefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
        tags.RowHeadersVisible = true;
        tags.RowHeadersWidth = 29;
        tags.SelectionMode = DataGridViewSelectionMode.RowHeaderSelect;
        tags.MultiSelect = true;
        tags.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
        tags.RowTemplate.Height = 21;
        tags.DefaultCellStyle.ForeColor = Ink;
        tags.DefaultCellStyle.SelectionBackColor = Color.FromArgb(216, 232, 251);
        tags.DefaultCellStyle.SelectionForeColor = Ink;
        tags.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(249, 251, 254);
        tags.Columns["Value"].DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
        tags.Columns["Name"].FillWeight = 140;
        tags.Columns["Quality"].FillWeight = 150;
        tags.Columns["Writable"].HeaderText = UiLanguage.T("Запись", "Write");
        ((DataGridViewComboBoxColumn)tags.Columns["Type"]).DisplayStyleForCurrentCellOnly = true;
        ((DataGridViewComboBoxColumn)tags.Columns["Type"]).FlatStyle = FlatStyle.Flat;
        foreach (DataGridViewColumn column in tags.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void ShowTypeOptions(bool visible)
    {
        foreach (var name in new[] { "StringLength", "SwapBytes", "ReverseWords", "Comment" })
            tags.Columns[name].Visible = visible;
    }

    private static string ProtocolName(string protocol) => protocol switch
    {
        "TCP" or "RTU" or "ASCII" => "Modbus " + protocol,
        "S7" => "Siemens S7",
        "FINS/UDP" => "Omron FINS/UDP",
        McDriver.Protocol => "Mitsubishi MC/SLMP",
        MbusDriver.Protocol => "M-Bus TCP",
        Iec104Driver.Protocol => "IEC 60870-5-104",
        DlmsDriver.Protocol => "DLMS/COSEM TCP",
        _ => protocol,
    };

    private void UpdateDeviceHeading()
    {
        if (selected < 0)
        {
            deviceHeading.Text = UiLanguage.T("Нет устройств", "No devices");
            deviceDetail.Text = UiLanguage.T("Добавь устройство, чтобы настроить его подключение и теги.", "Add a device to configure its connection and tags.");
            RefreshTableActions();
            return;
        }
        var table = tables.SelectedIndex == 0 ? UiLanguage.T("Все теги", "All tags") : tables.SelectedIndex == 1 ? UiLanguage.T("Основная", "Default") : ActiveTable;
        deviceHeading.Text = deviceName.Text;
        var serialDlms = SelectedProtocol == DlmsDriver.Protocol && dlmsSerial.Checked;
        deviceDetail.Text = $"{(serialDlms ? "DLMS/COSEM HDLC" : ProtocolName(SelectedProtocol))}   ·   {(serialDlms ? dlmsCom.Text : endpoint.Text)}   /   {table}";
        RefreshTableActions();
    }

    private DeviceConfiguration EditConnection(DeviceConfiguration newDevice = null)
    {
        if (runtime != null || busy) return null;
        var adding = newDevice != null;
        var previous = selected >= 0 ? devices[selected] : null;
        DeviceConfiguration edited = null;
        if (adding)
        {
            SetValue(s7Port, 102);
            SetValue(finsPort, 9600);
            SetValue(mcPort, 5000);
            SetValue(mbusPort, 2001);
            SetValue(iecPort, 2404);
            SetValue(dlmsPort, 4059);
            SetValue(bacnetPort, 47808);
            SetValue(adsTcp, 48898);
            SetValue(mmsPort, 102);
            SetValue(logixPort, 44818);
            LoadConnection(newDevice);
            mbusScale.Checked = true;
            mode.SelectedIndex = -1;
        }
        using var dialog = new Form
        {
            Text = adding ? UiLanguage.T("Новое устройство", "New device") : UiLanguage.T("Подключение устройства", "Device connection"), StartPosition = FormStartPosition.CenterParent, Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(680, 330), BackColor = Color.White,
        };
        var ok = new Button { Text = adding ? UiLanguage.T("Добавить", "Add") : UiLanguage.T("Применить", "Apply"), Width = 92 };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), Width = 84, DialogResult = DialogResult.Cancel };
        StyleButton(ok, true);
        StyleButton(cancel, false);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(12, 8, 12, 0),
            FlowDirection = FlowDirection.RightToLeft, BackColor = Sidebar };
        footer.Controls.AddRange(new Control[] { cancel, ok });
        var reserve=new Button { Width=165 };
        StyleButton(reserve,false);
        footer.Controls.Add(reserve);
        var heading = new TableLayoutPanel { Dock = DockStyle.Top, Height = 65, Padding = new Padding(15, 5, 15, 5),
            ColumnCount = 1, RowCount = 2, BackColor = Navy };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        heading.Controls.Add(new Label { Text = dialog.Text, Font = deviceHeading.Font, ForeColor = Color.White, Dock = DockStyle.Fill }, 0, 0);
        var headingHint = new Label
        {
            ForeColor = Color.FromArgb(201, 215, 233), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
        };
        void SetHint() => headingHint.Text = SelectedProtocol == Iec104Driver.Protocol
            ? UiLanguage.T("Введи IP и общий адрес станции. После добавления нажми «Найти сигналы».",
                "Enter the IP and common station address. Then use Find signals.")
            : SelectedProtocol == DlmsDriver.Protocol
                ? UiLanguage.T("Введи IP или выбери HDLC для COM-порта. Пароль LLS включается отдельно.",
                    "Enter an IP address or select HDLC for a COM port. Enable Password if the meter requires LLS.")
            : UiLanguage.T("Укажи драйвер, параметры связи и интервал опроса.", "Choose a driver, enter the connection details and set the polling interval.");
        bool HasSetupWizard() => adding && (Drivers.IsModbus(SelectedProtocol) || SelectedProtocol is "S7" or SiemensUaDriver.Protocol);
        void RefreshStep()
        {
            SetHint();
            reserve.Visible=BackupChannel.Supported(SelectedProtocol);
            reserve.Text=backupProtocol==SelectedProtocol && backupChannel!=null
                ? UiLanguage.T("Резерв включён…","Backup enabled…") : UiLanguage.T("Резервирование…","Redundancy…");
            ok.Text = HasSetupWizard() ? UiLanguage.T("Далее", "Next")
                : adding ? UiLanguage.T("Добавить", "Add") : UiLanguage.T("Применить", "Apply");
        }
        EventHandler driverChanged = (_, _) => RefreshStep();
        reserve.Click+=(_,_)=>{ ConfigureBackup(dialog); RefreshStep(); };
        mode.SelectedIndexChanged += driverChanged;
        RefreshStep();
        heading.Controls.Add(headingHint, 0, 1);
        dialog.Controls.AddRange(new Control[] { connection, footer, heading });
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        if (adding) dialog.Shown += (_, _) => mode.Focus();
        ok.Click += (_, _) =>
        {
            try
            {
                var candidate = ReadConnection(adding ? newDevice.Tags : previous.Tags, adding);
                if (adding && (SelectedProtocol is Iec104Driver.Protocol or DlmsDriver.Protocol || Drivers.UsesSymbol(SelectedProtocol)))
                    candidate.Tags = Array.Empty<TagConfiguration>();
                if (HasSetupWizard())
                {
                    TagConfiguration[] configured;
                    if (candidate.Mode == "S7")
                    {
                        using var next = new S7BatchForm(candidate, null) { Font = Font };
                        if (next.ShowDialog(dialog) != DialogResult.OK) return;
                        configured = next.SelectedTags;
                    }
                    else
                    {
                        using var next = new DeviceSetupForm(candidate) { Font = Font };
                        if (next.ShowDialog(dialog) != DialogResult.OK) return;
                        configured = next.SelectedTags;
                    }
                    if (configured != null)
                    {
                        candidate.Tags = configured;
                        candidate.TagTables = candidate.Tags.Select(tag => tag.Table).Where(table => table.Length > 0).Distinct().ToArray();
                    }
                }
                edited = candidate;
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception error) { MessageBox.Show(dialog, error.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        DialogResult result;
        try { result = dialog.ShowDialog(this); }
        finally
        {
            mode.SelectedIndexChanged -= driverChanged;
            dialog.Controls.Remove(connection);
        }
        if (result != DialogResult.OK || adding)
        {
            if (previous != null) LoadConnection(previous);
        }
        else
        {
            devices[selected] = edited;
            changingDevice = true;
            deviceList.Items[selected] = deviceName.Text;
            deviceList.SelectedIndex = selected;
            changingDevice = false;
        }
        UpdateDeviceHeading();
        return edited;
    }

    private void BuildConnectionFields()
    {
        FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        var identity = Row();
        Add(identity, UiLanguage.T("Имя", "Name"), deviceName);
        Add(identity, UiLanguage.T("Драйвер", "Driver"), mode);
        Add(identity, UiLanguage.T("Хост / COM", "Host / COM"), endpoint);
        var route = Row();
        route.Controls.Add(transport);
        unitLabel = Add(route, "Unit ID", unit);
        dlmsOptions.Controls.AddRange(new Control[] { dlmsScale, dlmsLogin, dlmsPassword });
        var polling = Row();
        Add(polling, UiLanguage.T("Опрос, мс", "Poll, ms"), interval);
        Add(polling, UiLanguage.T("Таймаут, мс", "Timeout, ms"), timeout);
        Add(polling, UiLanguage.T("Повторы чтения", "Read retries"), retries);
        Add(polling, UiLanguage.T("Пауза после сбоя, мс", "Reconnect delay, ms"), reconnect);
        connection.Controls.AddRange(new Control[] { ConnectionSection(UiLanguage.T("Устройство", "Device")), identity, route, dlmsOptions,
            ConnectionSection(UiLanguage.T("Опрос и восстановление связи", "Polling and recovery")), polling });
    }

    private Label ConnectionSection(string title) => new()
    {
        Text = title, AutoSize = true, Font = new Font(Font, FontStyle.Bold),
        ForeColor = Ink, Margin = new Padding(4, 5, 0, 4),
    };

    private void RefreshTables(int index)
    {
        rebuildingTables = true;
        tables.BeginUpdate();
        tables.Items.Clear();
        if (selected >= 0)
        {
            tables.Items.AddRange(new object[] { UiLanguage.T("Все теги", "All tags"), UiLanguage.T("Основная", "Default") });
            tables.Items.AddRange(tableNames.ToArray());
        }
        tables.SelectedIndex = index;
        tables.EndUpdate();
        rebuildingTables = false;
        FilterTags();
    }

    private void FilterTags()
    {
        tags.EndEdit();
        ApplyTagVisibility();
        UpdateDeviceHeading();
        RefreshWriteButton();
        ShowResults();
    }

    private void ApplyTagVisibility()
    {
        var filter = tables.SelectedIndex > 0;
        var table = ActiveTable;
        var query = tagSearch.Text.Trim();
        bool Contains(DataGridViewRow row, string column) =>
            Convert.ToString(row.Cells[column].Value).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        bool Visible(DataGridViewRow row) => row.IsNewRow ||
            (!filter || string.Equals(Convert.ToString(row.Cells["TableKey"].Value), table, StringComparison.OrdinalIgnoreCase))
            && (query.Length == 0 || Contains(row, "Name") || Contains(row, "Address"))
            && (!errorFilter.Checked || HasTagError(row));
        if (tags.CurrentRow != null && !Visible(tags.CurrentRow)) tags.CurrentCell = null;
        foreach (DataGridViewRow row in tags.Rows)
        {
            var visible = Visible(row);
            if (row.Visible != visible) row.Visible = visible;
        }
    }

    private static bool HasTagError(DataGridViewRow row) =>
        Convert.ToString(row.Cells["Quality"].Value) is { Length: > 0 } quality && quality != "Good";

    private void RefreshTableActions()
    {
        var editable = runtime == null && !busy && !probingDevice;
        serverState.Text = runtime != null ? UiLanguage.T("Сервер работает", "Server running") : busy ? UiLanguage.T("Запуск сервера", "Starting server") : UiLanguage.T("Сервер остановлен", "Server stopped");
        serverState.BackColor = runtime != null ? Color.FromArgb(223, 243, 232) : Sidebar;
        serverState.ForeColor = runtime != null ? Color.FromArgb(20, 105, 63) : Muted;
        var hasDevice = selected >= 0;
        var iec = hasDevice && SelectedProtocol == Iec104Driver.Protocol;
        var dlms = hasDevice && SelectedProtocol == DlmsDriver.Protocol;
        var networkObjects = hasDevice && Drivers.UsesSymbol(SelectedProtocol);
        findIec.Text = networkObjects ? UiLanguage.T("Найти объекты…", "Find objects…") :
            dlms ? UiLanguage.T("Найти показания…", "Find readings…") : UiLanguage.T("Найти сигналы…", "Find signals…");
        findIec.Visible = iec || dlms || networkObjects;
        findIec.Enabled = editable && (iec || dlms || networkObjects);
        probeDevice.Enabled = editable && hasDevice;
        addBatch.Visible = hasDevice && (Drivers.IsModbus(SelectedProtocol) || SelectedProtocol == "S7");
        addBatch.Enabled = editable && addBatch.Visible;
        errorFilter.Enabled = hasDevice;
        write.Visible = !iec && SelectedProtocol != DlmsDriver.Protocol && !Drivers.UsesSymbol(SelectedProtocol);
        deviceSettings.Enabled = addTable.Enabled = addTag.Enabled = removeDevice.Enabled = editable && hasDevice;
        start.Enabled = editable && hasDevice;
        csvMenu.Enabled = hasDevice;
        tagSearch.Enabled = hasDevice;
        tableOptions.Enabled = editable && tables.SelectedIndex >= 2;
        moveTag.Enabled = editable && tableNames.Count > 0 && tags.CurrentRow?.IsNewRow == false;
    }

    private void EditTable(bool rename)
    {
        var old = rename ? ActiveTable : "";
        using var dialog = new Form { Text = rename ? UiLanguage.T("Переименовать таблицу", "Rename table") : UiLanguage.T("Новая таблица тегов", "New tag table"),
            StartPosition = FormStartPosition.CenterParent, Font = Font, ClientSize = new Size(345, 108),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var input = new TextBox { Left = 12, Top = 14, Width = 321, MaxLength = 60, Text = old, AccessibleName = UiLanguage.T("Имя таблицы", "Table name") };
        var ok = new Button { Text = UiLanguage.T("Сохранить", "Save"), Left = 152, Top = 60, Width = 87 };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), Left = 245, Top = 60, Width = 88, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange(new Control[] { input, ok, cancel });
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            var name = input.Text.Trim();
            if (name.Length == 0 || new[] { "Все теги", "All tags", "Основная", "Default" }.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                tableNames.Any(x => x != old && string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(dialog, UiLanguage.T("Укажи уникальное имя таблицы.", "Enter a unique table name."), dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (rename) ReplaceTable(old, name);
            else tableNames.Add(name);
            RefreshTables(tableNames.IndexOf(name) + 2);
            dialog.DialogResult = DialogResult.OK;
        };
        dialog.ShowDialog(this);
    }

    private void ReplaceTable(string old, string replacement)
    {
        tags.EndEdit();
        foreach (DataGridViewRow row in tags.Rows)
            if (!row.IsNewRow && string.Equals(Convert.ToString(row.Cells["TableKey"].Value), old, StringComparison.OrdinalIgnoreCase))
                row.Cells["TableKey"].Value = replacement;
        if (replacement == "") tableNames.Remove(old);
        else tableNames[tableNames.IndexOf(old)] = replacement;
    }

    private void ShowTableOptions()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(UiLanguage.T("Переименовать…", "Rename…"), null, (_, _) => EditTable(true));
        menu.Items.Add(UiLanguage.T("Удалить таблицу…", "Delete table…"), null, (_, _) =>
        {
            var name = ActiveTable;
            if (MessageBox.Show(this, UiLanguage.T($"Удалить таблицу «{name}»? Теги будут перенесены в основную таблицу.", $"Delete table “{name}”? Its tags will move to the default table."),
                UiLanguage.T("Удаление таблицы", "Delete table"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                ReplaceTable(name, "");
                RefreshTables(1);
            }
        });
        menu.Closed += (_, _) => menu.Dispose();
        menu.Show(tableOptions, new Point(0, tableOptions.Height));
    }

    private void MoveCurrentTag()
    {
        if (tags.CurrentRow == null || tags.CurrentRow.IsNewRow) return;
        tags.EndEdit();
        var row = tags.CurrentRow;
        var menu = new ContextMenuStrip();
        foreach (var target in new[] { "" }.Concat(tableNames))
        {
            var item = menu.Items.Add(target == "" ? UiLanguage.T("Основная", "Default") : target);
            item.Enabled = !string.Equals(target, Convert.ToString(row.Cells["TableKey"].Value), StringComparison.OrdinalIgnoreCase);
            item.Click += (_, _) => { row.Cells["TableKey"].Value = target; FilterTags(); };
        }
        menu.Closed += (_, _) => menu.Dispose();
        menu.Show(moveTag, new Point(0, moveTag.Height));
    }

    private void InsertTag()
    {
        tags.EndEdit();
        var match = new HashSet<string>(tags.Rows.Cast<DataGridViewRow>()
            .Select(row => Convert.ToString(row.Cells["Name"].Value)), StringComparer.OrdinalIgnoreCase);
        var index = 1;
        while (match.Contains($"Tag{index}")) index++;
        TagConfiguration tag;
        if (Drivers.UsesSymbol(SelectedProtocol))
        {
            tag = new TagConfiguration { Name = $"Tag{index}", Table = ActiveTable,
                DataType = SelectedProtocol == AdsDriver.Protocol ? TagDataType.Int32 : TagDataType.Float64 };
        }
        else if (SelectedProtocol == DlmsDriver.Protocol)
        {
            try
            {
                using var dialog = new DlmsTagForm(ReadConnection(Array.Empty<TagConfiguration>()), $"Tag{index}", ActiveTable, match);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                tag = dialog.TagResult;
            }
            catch (InvalidOperationException error) { status.Text = error.Message; return; }
        }
        else
        {
            using var dialog = new TagBuilderForm(SelectedProtocol, $"Tag{index}", ActiveTable, match);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            tag = dialog.TagResult;
        }
        tagSearch.Clear();
        var rowIndex = AppendTagRow(tag);
        tags.CurrentCell = tags.Rows[rowIndex].Cells["Name"];
    }
}
