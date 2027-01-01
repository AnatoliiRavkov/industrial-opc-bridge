using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class AvailabilityForm : Form
{
    private static string T(string ru,string en)=>UiLanguage.T(ru,en);
    private readonly ComboBox source=new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=135 };
    private readonly ComboBox period=new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=108 };
    private readonly DateTimePicker day=new() { Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd",Width=140 };
    private readonly Button read=new() { AutoSize=true,Text=T("Сформировать","Generate") };
    private readonly Button excel=new() { AutoSize=true,Text="Excel…",Enabled=false };
    private readonly FlowLayoutPanel toolbar=new() { Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(5) };
    private readonly Label status=new() { Dock=DockStyle.Bottom,Height=54,Padding=new Padding(6),AutoEllipsis=true };
    private readonly string[] folders={UiLanguage.Folder,Path.Combine(UiLanguage.Folder,"demo"),
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"service-data")};
    private readonly DataGridView ranking=Table(),log=Table();
    private readonly TabPage episodes=new(T("Журнал связи","Connection log"));
    private readonly TabPage routes=new(T("Переключения","Switches"));
    private readonly DataGridView switches=Table();
    private AvailabilityReport result;
    private static DataGridView Table()=>new() { Dock=DockStyle.Fill,ReadOnly=true,VirtualMode=true,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor=Color.White,ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText };

    internal AvailabilityForm(string current)
    {
        Text=T("Доступность устройств","Device availability");
        MinimumSize=new Size(780,420);
        ClientSize=new Size(1110,570);
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        source.Items.AddRange(new[]{T("Приложение","Application"),T("Демо","Demo"),T("Служба","Service")});
        source.SelectedIndex=current==null ? 0 : Math.Max(0,Array.FindIndex(folders,f=>
            string.Equals(Path.Combine(f,"connections"),Path.GetDirectoryName(current),StringComparison.OrdinalIgnoreCase)));
        period.Items.AddRange(new[]{T("Сутки","Day"),T("Месяц","Month")});
        period.SelectedIndex=0;
        toolbar.Controls.AddRange(new Control[]{source,period,day,read,excel});
        var tabs=new TabControl { Dock=DockStyle.Fill };
        var summary=new TabPage(T("Рейтинг · худшие сверху","Ranking · worst first"));
        summary.Controls.Add(ranking);
        episodes.Controls.Add(log);
        routes.Controls.Add(switches);
        tabs.TabPages.AddRange(new[]{summary,episodes,routes});
        Controls.AddRange(new Control[]{tabs,toolbar,status});
        void Col(DataGridView g,string text,int width)
        {
            int i=g.Columns.Add("c"+g.Columns.Count,text);
            g.Columns[i].Width=width;
            g.Columns[i].SortMode=DataGridViewColumnSortMode.NotSortable;
        }
        Col(ranking,"№",45);
        Col(ranking,T("Устройство","Device"),165);
        Col(ranking,T("Протокол","Protocol"),106);
        Col(ranking,T("Доступность","Availability"),120);
        Col(ranking,T("Наблюдение","Observed"),145);
        Col(ranking,T("Простой","Downtime"),134);
        Col(ranking,T("Эпизоды","Incidents"),85);
        Col(ranking,T("Адрес","Address"),300);
        Col(log,T("Устройство","Device"),145);
        Col(log,T("Канал","Channel"),100);
        Col(log,T("Начало","Start"),166);
        Col(log,T("Конец интервала","Interval end"),166);
        Col(log,T("Длительность","Duration"),136);
        Col(log,T("Восстановлено","Restored"),115);
        Col(log,T("Причина","Reason"),340);
        Col(log,T("Протокол","Protocol"),105);
        Col(log,T("Адрес","Address"),290);
        Col(switches,T("Местное время","Local time"),182);
        Col(switches,T("Устройство","Device"),155);
        Col(switches,T("Протокол","Protocol"),105);
        Col(switches,T("Переход","Channel change"),189);
        Col(switches,T("Причина","Reason"),205);
        Col(switches,T("Основной адрес","Primary address"),290);
        switches.CellValueNeeded+=(_,e)=>{
            if (result==null || e.RowIndex<0 || e.RowIndex>=result.Switches.Count) return;
            var item=result.Switches[e.RowIndex];
            e.Value=e.ColumnIndex switch {
                0=>item.time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"),1=>item.name,2=>item.mode,
                3=>item.target=="Backup" ? T("Основной → резерв","Primary → backup") : T("Резерв → основной","Backup → primary"),
                4=>item.reason switch {
                    "Manual"=>T("Выбор оператора","Operator preference"),
                    "Failback"=>T("Автовозврат","Automatic return"),
                    _=>T("Ошибка связи","Communication failure")
                },_=>item.address };
        };
        static string Duration(TimeSpan span)=>span.ToString(span.TotalDays>=1 ? @"d\.hh\:mm\:ss\.fff" : @"hh\:mm\:ss\.fff");
        ranking.CellValueNeeded+=(_,e)=>{
            if (result==null || e.RowIndex<0 || e.RowIndex>=result.Ranking.Length) return;
            var r=result.Ranking[e.RowIndex];
            e.Value=e.ColumnIndex switch { 0=>(e.RowIndex+1).ToString(),1=>r.Name,2=>r.Mode,
                3=>r.Percent.HasValue ? r.Percent.Value.ToString("0.####")+" %" : "—",
                4=>Duration(r.Observed),5=>Duration(r.Down),6=>r.Count.ToString(),_=>r.Address };
        };
        ranking.CellFormatting+=(_,e)=>{
            if (result!=null && e.RowIndex>=0 && e.RowIndex<result.Ranking.Length && e.ColumnIndex==3)
                e.CellStyle.ForeColor=result.Ranking[e.RowIndex].Down>TimeSpan.Zero ? Color.Firebrick : Color.DarkGreen;
        };
        log.CellValueNeeded+=(_,e)=>{
            if (result==null || e.RowIndex<0 || e.RowIndex>=result.Log.Count) return;
            var item=result.Log[e.RowIndex];
            e.Value=e.ColumnIndex switch { 0=>item.Name,1=>item.Channel=="IO" ? T("Обмен","Exchange") : T("Подписка","Subscription"),
                2=>item.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"),3=>item.End.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"),
                4=>Duration(item.End-item.Start),5=>item.Restored ? T("Да","Yes") : T("Нет","No"),
                6=>item.Reason,7=>item.Mode,_=>item.Address };
        };
        source.SelectedIndexChanged+=(_,_)=>ClearReport();
        day.ValueChanged+=(_,_)=>ClearReport();
        period.SelectedIndexChanged+=(_,_)=>{ day.CustomFormat=period.SelectedIndex==0 ? "yyyy-MM-dd" : "yyyy-MM"; ClearReport(); };
        read.Click+=async (_,_)=>await Generate();
        excel.Click+=async (_,_)=>await Export();
        Shown+=async (_,_)=>await Generate();
    }
    private void ClearReport()
    {
        ranking.RowCount=log.RowCount=switches.RowCount=0;
        routes.Text=T("Переключения","Switches");
        result=null;
        excel.Enabled=false;
        episodes.Text=T("Журнал связи","Connection log");
        status.Text=T("Нажмите «Сформировать».","Click Generate.");
    }
    private async Task Generate()
    {
        ClearReport();
        toolbar.Enabled=false;
        status.Text=T("Чтение журнала…","Reading connection log…");
        try
        {
            var start=day.Value.Date;
            if (period.SelectedIndex==1) start=start.AddDays(1-start.Day);
            var end=period.SelectedIndex==0 ? start.AddDays(1) : start.AddMonths(1);
            string folder=folders[source.SelectedIndex];
            var from=start.ToUniversalTime();
            var until=end.ToUniversalTime();
            var data=await Task.Run(()=>AvailabilityReport.Read(folder,from,until));
            if (IsDisposed) return;
            result=data;
            ranking.RowCount=data.Ranking.Length;
            log.RowCount=data.Log.Count;
            switches.RowCount=data.Switches.Count;
            routes.Text=T("Переключения","Switches")+$" ({data.Switches.Count})";
            episodes.Text=T("Журнал связи","Connection log")+$" ({data.Log.Count})";
            excel.Enabled=data.Ranking.Length>0;
            status.ForeColor=data.Skipped>0 ? Color.Firebrick : Color.MidnightBlue;
            status.Text=Path.Combine(folder,"connections")+Environment.NewLine+
                T($"Устройств {data.Ranking.Length}. Пропущено записей {data.Skipped}. Учтено только время наблюдения. Интервалы ограничены периодом.",
                $"Devices {data.Ranking.Length}. Skipped records {data.Skipped}. Only observed time counts. Intervals are clipped to the period.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { if (!IsDisposed) status.Text=ex.Message; }
        finally { if (!IsDisposed) toolbar.Enabled=true; }
    }
    private async Task Export()
    {
        if (result==null) return;
        using var picker=new SaveFileDialog { Filter="Excel (*.xlsx)|*.xlsx",DefaultExt="xlsx",
            FileName="availability-"+day.Value.ToString(day.CustomFormat)+".xlsx" };
        if (picker.ShowDialog(this)!=DialogResult.OK) return;
        string path=picker.FileName;
        var data=result;
        toolbar.Enabled=false;
        try
        {
            if (!string.Equals(Path.GetExtension(path),".xlsx",StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("Укажите расширение .xlsx.","Use an .xlsx extension."));
            await Task.Run(()=>ArchiveReports.ExportAvailability(path,data));
            if (!IsDisposed) MessageBox.Show(this,T("Книга сохранена","Workbook saved")+Environment.NewLine+path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Xml.XmlException)
        { if (!IsDisposed) MessageBox.Show(this,ex.Message); }
        finally { if (!IsDisposed) toolbar.Enabled=true; }
    }
}
