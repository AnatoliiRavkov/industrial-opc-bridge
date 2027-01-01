using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class DiagnosticsForm : Form
{
    private readonly Func<(string name, string mode, DeviceDiagnostics diagnostics)[]> devices;
    private readonly Timer refresh = new() { Interval = 500 };
    private readonly ConnectionPanel details=new() { Dock=DockStyle.Fill };
    private readonly Label diskError=new() { ForeColor=Color.Firebrick,AutoSize=true,Padding=new Padding(5) };
    private bool updating;
    private readonly FlowLayoutPanel channels=new() { Dock=DockStyle.Top,AutoSize=true,
        BackColor=Color.AliceBlue,Padding=new Padding(4),Visible=false };
    private readonly Label channelState=new() { AutoSize=false,Width=450,Height=27,
        TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true };
    private readonly Button automatic=new() { AutoSize=true,Text=UiLanguage.T("Авто","Auto") };
    private readonly Button primary=new() { AutoSize=true,Text=UiLanguage.T("На основной","Use primary") };
    private readonly Button backup=new() { AutoSize=true,Text=UiLanguage.T("На резерв","Use backup") };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
        MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BackgroundColor=Color.White,
    };

    internal DiagnosticsForm(Func<(string name, string mode, DeviceDiagnostics diagnostics)[]> devices)
    {
        this.devices = devices;
        Text = UiLanguage.T("Диагностика устройств", "Device diagnostics");
        ClientSize = new Size(1120, 640);
        MinimumSize = new Size(780, 530);
        StartPosition = FormStartPosition.CenterParent;
        foreach (var column in new[]
        {
            ("Device", UiLanguage.T("Устройство", "Device"), 105f), ("Protocol", UiLanguage.T("Протокол", "Protocol"), 74f), ("State", UiLanguage.T("Последний результат", "Last result"), 130f),
            ("Reads", UiLanguage.T("Чтение", "Reads"), 55f), ("Writes", UiLanguage.T("Запись", "Write"), 55f), ("Errors", UiLanguage.T("Ошибки", "Errors"), 55f),
            ("Datagrams", "UDP FINS", 72f),
            ("Responses", UiLanguage.T("Ответы", "Responses"), 72f),
            ("Reconnects", UiLanguage.T("Переподкл.", "Reconnects"), 86f),
            ("S7", UiLanguage.T("S7, последний цикл", "S7, last cycle"), 142f),
            ("Report", UiLanguage.T("Подписка", "Subscription"), 116f),
            ("LastReport", UiLanguage.T("Уведомления", "Notifications"), 125f),
            ("Duration", UiLanguage.T("Операция, мс", "Operation, ms"), 85f), ("Success", UiLanguage.T("Последний успех", "Last success"), 132f), ("Error", UiLanguage.T("Последняя ошибка", "Last error"), 220f),
        })
        {
            var index = grid.Columns.Add(column.Item1, column.Item2);
            grid.Columns[index].Width = Math.Max(78,(int)column.Item3);
            grid.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
        }
        grid.Columns.Add("Channel",UiLanguage.T("Канал","Channel"));
        grid.Columns["Channel"].SortMode=DataGridViewColumnSortMode.NotSortable;
        grid.Columns["Channel"].Width=125;
        foreach (var column in new[] { ("CycleMs",UiLanguage.T("Цикл, мс","Cycle, ms")),
            ("Rate",UiLanguage.T("Тегов/с","Tags/s")), ("Late",UiLanguage.T("Просрочено","Late cycles")) })
        {
            var field=grid.Columns[grid.Columns.Add(column.Item1,column.Item2)];
            field.SortMode=DataGridViewColumnSortMode.NotSortable;
            field.Width=95;
        }
        var note = new Label
        {
            Text = UiLanguage.T("Чтение и запись — попытки обмена. UDP FINS — фактически отправленные запросы с момента запуска.", "Reads and writes count attempts. UDP FINS counts requests sent since startup."),
            Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(7),
        };
        grid.Columns[0].Frozen=true;
        grid.Columns["Duration"].DisplayIndex=3;
        grid.Columns["Responses"].DisplayIndex=4;
        grid.Columns["Channel"].DisplayIndex=2;
        grid.Columns["CycleMs"].DisplayIndex=3;
        grid.Columns["Rate"].DisplayIndex=4;
        grid.Columns["Late"].DisplayIndex=5;
        var split=new SplitContainer { Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,
            Size=ClientSize,SplitterDistance=205,Panel1MinSize=80,Panel2MinSize=300 };
        split.Panel1.Controls.Add(grid);
        split.Panel2.Controls.Add(details);
        Controls.Add(split);
        channels.Controls.AddRange(new Control[]{automatic,primary,backup,channelState});
        automatic.Click+=(_,_)=>SelectChannel(DeviceDiagnostics.Preference.Auto);
        primary.Click+=(_,_)=>SelectChannel(DeviceDiagnostics.Preference.Primary);
        backup.Click+=(_,_)=>SelectChannel(DeviceDiagnostics.Preference.Backup);
        Controls.Add(channels);
        var tools=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true };
        var reports=new Button { Text=UiLanguage.T("Доступность и журнал…","Availability and log…"),AutoSize=true };
        reports.Click+=(_,_)=>{
            var current=devices();
            string file=current.Length==0 ? null : current[0].diagnostics.History.Journal?.PathName;
            using var form=new AvailabilityForm(file) { Font=Font,Icon=Icon };
            form.ShowDialog(this);
        };
        var export=new Button { Text=UiLanguage.T("Диагностика в Excel…","Diagnostics to Excel…"),AutoSize=true };
        export.Click+=async (_,_)=>{
            var rows=devices();
            if (rows.Length==0)
            {
                MessageBox.Show(this,UiLanguage.T("Нет данных текущего сеанса. Для прошлых запусков откройте «Доступность и журнал».",
                    "No current session. Use Availability and log for previous runs."));
                return;
            }
            using var picker=new SaveFileDialog { Filter="Excel (*.xlsx)|*.xlsx",DefaultExt="xlsx",
                FileName=$"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx" };
            if (picker.ShowDialog(this)!=DialogResult.OK) return;
            var path=picker.FileName;
            export.Enabled=false;
            try
            {
                if (!string.Equals(System.IO.Path.GetExtension(path),".xlsx",StringComparison.OrdinalIgnoreCase))
                    throw new System.IO.IOException(UiLanguage.T("Укажите расширение .xlsx.","Use an .xlsx extension."));
                await System.Threading.Tasks.Task.Run(()=>ArchiveReports.ExportDiagnostics(path,rows));
                if (!IsDisposed) MessageBox.Show(this,UiLanguage.T("Книга сохранена","Workbook saved")+Environment.NewLine+path);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or ArgumentException or System.Xml.XmlException)
            { if (!IsDisposed) MessageBox.Show(this,ex.Message); }
            finally { if (!IsDisposed) export.Enabled=true; }
        };
        var plan=new Button { AutoSize=true, Text=UiLanguage.T("Группы опроса…","Polling groups…") };
        plan.Click+=(_,_)=>{
            var rows=devices();
            int i=grid.CurrentCell?.RowIndex ?? 0;
            if(i>=0 && i<rows.Length) PollRun.Show(this,rows[i].name,rows[i].diagnostics);
        };
        var tags=new Button { AutoSize=true, Text=UiLanguage.T("Чтение тегов…","Tag reads…") };
        tags.Click+=(_,_)=>{
            var rows=devices();
            int i=grid.CurrentCell?.RowIndex ?? 0;
            if(i>=0 && i<rows.Length) TagMetrics.Show(this,rows[i].name,rows[i].diagnostics.Metrics);
        };
        tools.Controls.AddRange(new Control[]{reports,export,plan,tags,diskError});
        Controls.Add(tools);
        Controls.Add(note);
        grid.SelectionChanged+=(_,_)=>{ if (!updating) UpdateDetails(); };
        refresh.Tick += (_, _) => { if (WindowState!=FormWindowState.Minimized) UpdateRows(); };
        Shown += (_, _) => { UpdateRows(); refresh.Start(); };
    }

    private void SelectChannel(DeviceDiagnostics.Preference desired)
    {
        int index=grid.CurrentCell?.RowIndex ?? -1;
        var rows=devices();
        if (index<0 || index>=rows.Length) return;
        var item=rows[index];
        if (!item.diagnostics.ControlState().enabled) return;
        string label=desired==DeviceDiagnostics.Preference.Backup ? backup.Text :
            desired==DeviceDiagnostics.Preference.Primary ? primary.Text : automatic.Text;
        string prompt=UiLanguage.T(
            $"Изменить приоритет для «{item.name}»? Выбрано «{label}».\r\n\r\nПосле успешного чтения изменится источник данных и адресат разрешённых записей. При потере связи сохранится автоматическое переключение.",
            $"Change the preference for “{item.name}” to “{label}”?\r\n\r\nAfter a successful read, the data source and destination of permitted writes will change. Automatic failover remains enabled.");
        if (MessageBox.Show(this,prompt,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        item.diagnostics.Request(desired);
        UpdateDetails();
    }
    private void UpdateDetails()
    {
        var rows=devices();
        int index=grid.CurrentCell?.RowIndex ?? 0;
        if (index<0 || index>=rows.Length)
        {
            channels.Visible=false;
            details.ShowDevice("",null);
            return;
        }
        var item=rows[index];
        var state=item.diagnostics.ControlState();
        channels.Visible=state.enabled;
        if (state.enabled)
        {
            var preferred=state.mode switch {
                DeviceDiagnostics.Preference.Backup=>UiLanguage.T("резерв","backup"),
                DeviceDiagnostics.Preference.Primary=>UiLanguage.T("основной","primary"),
                _=>UiLanguage.T("авто","auto")
            };
            var text=state.pending ? UiLanguage.T("проверка…","checking…") : state.error;
            channelState.ForeColor=text!="" && !state.pending ? Color.Firebrick : Color.MidnightBlue;
            channelState.Text=item.name+"   ·   "+UiLanguage.T("Приоритет — ","Preference — ")+preferred+
                (text=="" ? "" : "   ·   "+text);
        }
        details.ShowDevice(item.name,item.diagnostics.History);
    }

    private void UpdateRows()
    {
        updating=true;
        var snapshot = devices();
        var message=snapshot.Length==0 ? null : snapshot[0].diagnostics.History.Journal?.Error;
        diskError.Text=message==null ? "" : UiLanguage.T("Журнал связи — ","Connection log — ")+message;
        if (grid.Rows.Count != snapshot.Length)
        {
            grid.Rows.Clear();
            if (snapshot.Length > 0) grid.Rows.Add(snapshot.Length);
        }
        for (var index = 0; index < snapshot.Length; index++)
        {
            var (name, mode, diagnostics) = snapshot[index];
            var stats = diagnostics.Snapshot();
            var report = diagnostics.ReportSnapshot();
            var s7 = mode == "S7" ? diagnostics.S7Snapshot() : default;
            var row = grid.Rows[index];
            var route=diagnostics.Route();
            var channel=route.route switch {
                "Primary"=>UiLanguage.T("Основной","Primary"),"Backup"=>UiLanguage.T("Резерв","Backup"),
                "Offline"=>UiLanguage.T("Нет связи","Offline"),"Waiting"=>UiLanguage.T("Ожидание","Waiting"),_=>"—"
            };
            var perf=diagnostics.History.Performance();
            row.SetValues(name, mode, stats.state, stats.reads, stats.writes, stats.errors,
                mode == "FINS/UDP" ? diagnostics.FinsSent.ToString() : "—",
                stats.responses, stats.reconnects,
                mode == "S7" ? UiLanguage.T($"{s7.cycleRequests} запр. · {s7.cycleMs:0.0} мс", $"{s7.cycleRequests} req. · {s7.cycleMs:0.0} ms") : "—",
                report.state ?? "—", report.timestamp.HasValue ? $"{report.count} / {report.bad} · {report.timestamp:HH:mm:ss}" : "-",
                stats.reads + stats.writes == 0 ? "—" : stats.duration.ToString(),
                stats.success?.ToString("HH:mm:ss") ?? "—", stats.lastError ?? "",channel,
                perf.ms?.ToString("0.##") ?? "—",perf.rate?.ToString("0.##") ?? "—",perf.count==0 ? "—" : $"{perf.late}/{perf.count}");
            row.Cells["Late"].Style.BackColor=perf.late==0 ? Color.White : perf.late*10>=perf.count ? Color.MistyRose : Color.LemonChiffon;
            row.Cells["Channel"].Style.BackColor=route.route=="Backup" ? Color.Khaki :
                route.route=="Offline" ? Color.MistyRose : route.route=="Primary" ? Color.Honeydew : Color.White;
            row.Cells["Channel"].ToolTipText=route.route=="Single" ? "" :
                UiLanguage.T($"Переключений {route.switches}. Сбоев основного {route.failures}. ",
                    $"Switches {route.switches}. Primary failures {route.failures}. ")+route.error;
            row.Cells["State"].Style.ForeColor = stats.state == UiLanguage.T("На связи", "Connected") ? Color.DarkGreen
                : stats.state == UiLanguage.T("Ожидание", "Waiting") ? SystemColors.ControlText : Color.Firebrick;
            row.Cells["Error"].ToolTipText = stats.lastError ?? "";
            row.Cells["Report"].ToolTipText = report.state ?? "";
            row.Cells["LastReport"].ToolTipText = UiLanguage.T("Всего / с плохим качеством · время последнего",
                "Total / bad quality · time of last notification");
            var payload=diagnostics.S7Payload();
            row.Cells["S7"].ToolTipText = mode != "S7" ? "" :
                UiLanguage.T($"Тегов на цикл: {s7.tags}. Запросов с запуска: {s7.requests}.",
                    $"Tags per cycle: {s7.tags}. Requests since start: {s7.requests}.") +
                (payload.capacity==0 ? "" : Environment.NewLine + UiLanguage.T(
                    $"Последний PDU {payload.pdu} Б. Запрошено {payload.requested} из {payload.capacity} Б ({(double)payload.requested/payload.capacity:P1}). Доп. частей {payload.extra}.",
                    $"Last PDU {payload.pdu} B. Requested {payload.requested} of {payload.capacity} B ({(double)payload.requested/payload.capacity:P1}). Extra chunks {payload.extra}.")) +
                (s7.fallbacks.Length == 0 ? "" : Environment.NewLine +
                    UiLanguage.T("Читаются по одному: ", "Individual reads: ") + string.Join(", ", s7.fallbacks));
        }
        updating=false;
        UpdateDetails();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) refresh.Dispose();
        base.Dispose(disposing);
    }
}
