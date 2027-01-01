using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using SamplePoint=ModbusOpcServer.ValueArchive.Point;

namespace ModbusOpcServer;

internal sealed partial class ArchiveViewer : Form
{
    private readonly ComboBox source=new(), sessions=new();
    private readonly CheckedListBox tags=new() { Dock=DockStyle.Left,Width=175,CheckOnClick=true,
        HorizontalScrollbar=true,IntegralHeight=false };
    private readonly Button compare=new() { AutoSize=true };
    private readonly Button excel=new() { AutoSize=true,Text="Excel…" };
    private readonly Button png=new() { AutoSize=true,Text="PNG…" };
    private readonly Button color=new() { AutoSize=true,Text=T("Цвет линии…","Line color…") };
    private readonly CheckBox independent=new() { Text=T("Раздельные шкалы","Separate scales"),AutoSize=true };
    private readonly CheckBox limits=new() { Text=T("Пороги","Limits"),AutoSize=true,Checked=true };
    private readonly string colorsPath;
    private readonly CheckBox auto=new() { AutoSize=true,Margin=new Padding(6,8,3,3) };
    private readonly ComboBox sets=new() { Width=210,MaxLength=80 };
    private readonly Timer timer=new() { Interval=2000 };
    private readonly string setsPath;
    private ValueArchive.Snapshot snapshot;
    private bool updating,exporting;
    private readonly DataGridView stats=new() { Dock=DockStyle.Bottom,Height=145,ReadOnly=true,
        AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
        RowHeadersVisible=false,BackgroundColor=Color.White,SelectionMode=DataGridViewSelectionMode.FullRowSelect };
    private string[] preferred=Array.Empty<string>();
    private bool filling;
    private readonly NumericUpDown days=new() { Maximum=3650,Width=68 };
    private readonly Label status=new() { Dock=DockStyle.Bottom,Height=42,AutoEllipsis=true };
    private readonly Button save=new(), refresh=new();
    private readonly Panel viewport=new() { Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White };
    private readonly Trend chart=new() { Dock=DockStyle.Top };
    private readonly Label readout=new() { Dock=DockStyle.Bottom,AutoEllipsis=true,Height=24,
        ForeColor=Color.MidnightBlue,TextAlign=ContentAlignment.MiddleLeft };
    private readonly Button clearMarks=new() { AutoSize=true,Text=T("Снять курсоры","Clear cursors"),Enabled=false };
    private readonly string[] folders;
    private Dictionary<string,List<SamplePoint>> data=new();
    private int skipped;
    private string Folder=>folders[source.SelectedIndex];
    private static string T(string ru,string en)=>UiLanguage.T(ru,en);

    internal ArchiveViewer(string root,string active)
    {
        Text=T("История значений","Value history");
        MinimumSize=new Size(840,590);
        ClientSize=new Size(1080,725);
        setsPath=Path.Combine(root,"trend-sets.xml");
        colorsPath=Path.Combine(root,"trend-colors.xml");
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        folders=new[]{Path.Combine(root,"archive"),Path.Combine(root,"demo","archive"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"service-data","archive")};
        var top=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(5) };
        foreach (var box in new[]{source,sessions}) box.DropDownStyle=ComboBoxStyle.DropDownList;
        source.Width=135;
        sessions.Width=255;
        source.Items.AddRange(new[]{T("Приложение","Application"),T("Демо","Demo"),T("Служба","Service")});
        source.SelectedIndex=Math.Max(0,Array.FindIndex(folders,f=>string.Equals(f,active,StringComparison.OrdinalIgnoreCase)));
        refresh.Text=T("Обновить","Refresh");
        refresh.AutoSize=true;
        save.Text=T("Сохранить срок","Save retention");
        save.AutoSize=true;
        auto.Text=T("Авто · 2 с","Auto · 2 s");
        top.Controls.AddRange(new Control[]{source,sessions,refresh,compare,excel,png,auto});
        top.SetFlowBreak(auto,true);
        var store=new Button { Text=T("Сохранить набор","Save set"),AutoSize=true };
        var remove=new Button { Text=T("Удалить набор","Delete set"),AutoSize=true };
        var apply=new Button { Text=T("Применить","Apply"),AutoSize=true };
        top.Controls.AddRange(new Control[]{new Label { Text=T("Набор тегов","Tag set"),AutoSize=true,
            Padding=new Padding(0,6,0,0) },sets,apply,store,remove});
        top.Controls.AddRange(new Control[]{color,independent,limits});
        top.SetFlowBreak(limits,true);
        independent.CheckedChanged+=(_,_)=>chart.Configure(independent.Checked,limits.Checked);
        limits.CheckedChanged+=(_,_)=>chart.Configure(independent.Checked,limits.Checked);
        color.Click+=(_,_)=>ChooseColor(stats.CurrentCell?.RowIndex ?? 0);
        stats.CellDoubleClick+=(_,e)=>{ if (e.RowIndex>=0) ChooseColor(e.RowIndex); };
        png.Click+=(_,_)=>ExportImage();
        store.Click+=(_,_)=>ManageSet("save");
        apply.Click+=(_,_)=>ManageSet("apply");
        remove.Click+=(_,_)=>ManageSet("remove");
        sets.SelectionChangeCommitted+=(_,_)=>BeginInvoke(new Action(()=>ManageSet("apply")));
        excel.Click+=async (_,_)=>await Export();
        auto.CheckedChanged+=(_,_)=>{ timer.Enabled=auto.Checked; AutoLabel(); };
        timer.Tick+=async (_,_)=>await UpdateLive();
        Disposed+=(_,_)=>timer.Dispose();
        compare.Text=T("Сравнить…","Compare…");
        compare.Click+=(_,_)=>chart.Compare();
        chart.Updated=ShowStats;
        chart.Hover=ShowCursor;
        chart.Measured=ShowMeasurements;
        compare.Enabled=false;
        void Col(string text,int width) {
            var index=stats.Columns.Add("c"+stats.Columns.Count,text);
            stats.Columns[index].Width=width;
            stats.Columns[index].SortMode=DataGridViewColumnSortMode.NotSortable;
        }
        Col(T("Тег","Tag"),168);
        Col(T("Годных / всего","Valid / total"),110);
        Col("Min",94);
        Col(T("Среднее","Mean"),94);
        Col("Max",94);
        Col(T("Ближайшее время","Nearest time"),168);
        Col(T("Значение","Value"),98);
        Col(T("Качество","Quality"),160);
        Col("Low",86);
        Col("High",86);
        Col("Y1",102);
        Col("Y2",102);
        Col("ΔY",102);
        Col(T("Δt отсчётов, с","Sample Δt, s"),126);
        for (int i=10;i<14;i++)
        {
            stats.Columns[i].DisplayIndex=i-9;
            stats.Columns[i].Visible=false;
        }
        stats.Columns[10].DefaultCellStyle.ForeColor=Color.DarkCyan;
        stats.Columns[11].DefaultCellStyle.ForeColor=Color.DarkMagenta;
        top.Controls.Add(new Label { Text=T("Хранить, дней (0 — бессрочно)","Keep for days (0 — forever)"),AutoSize=true,Padding=new Padding(0,6,0,0) });
        top.Controls.Add(days);
        top.Controls.Add(save);
        var reset=new Button { Text=T("Весь период","Full range"),AutoSize=true };
        reset.Click+=(_,_)=>chart.ResetRange();
        top.Controls.Add(reset);
        top.Controls.Add(clearMarks);
        top.Controls.AddRange(new Control[]{search,exceedances});
        search.Click+=(_,_)=>SearchDates();
        exceedances.Click+=(_,_)=>ShowHits();
        clearMarks.Click+=(_,_)=>chart.ClearMeasurements();
        viewport.Controls.Add(chart);
        viewport.ClientSizeChanged+=(_,_)=>SizeChart();
        Controls.AddRange(new Control[]{viewport,tags,readout,stats,status,top});
        source.SelectedIndexChanged+=(_,_)=>Reload();
        refresh.Click+=(_,_)=>Reload();
        sessions.SelectedIndexChanged+=async (_,_)=>await LoadSession();
        tags.ItemCheck+=(_,e)=>{
            if (filling) return;
            if (e.NewValue==CheckState.Checked && tags.CheckedItems.Count>=6)
            {
                e.NewValue=CheckState.Unchecked;
                MessageBox.Show(this,T("Можно выбрать до шести тегов.","Select up to six tags."));
                return;
            }
            BeginInvoke(new Action(()=>{ if (!IsDisposed && sessions.Enabled) ShowTags(); }));
        };
        save.Click+=(_,_)=>{
            int n=(int)days.Value;
            if (n>0 && MessageBox.Show(this,T($"Во всей папке будут автоматически удаляться сеансы без записей более {n} дн. Включить?",
                $"Automatically delete sessions across this folder after {n} days without writes?")+"\r\n"+Folder,
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            try { ValueArchive.SaveDays(Folder,n); MessageBox.Show(this,T("Срок хранения сохранён.","Retention saved.")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this,ex.Message); }
        };
        Shown+=(_,_)=>{
            try { chart.Colors=ArchiveReports.LoadColors(colorsPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
            { MessageBox.Show(this,ex.Message); }
            Reload(); ManageSet("list");
        };
    }
    private void ChooseColor(int index)
    {
        if (index<0 || index>=chart.Lines.Count) return;
        var line=chart.Lines[index];
        using var picker=new ColorDialog { FullOpen=true,Color=line.Color };
        if (picker.ShowDialog(this)!=DialogResult.OK) return;
        try
        {
            var colors=ArchiveReports.LoadColors(colorsPath);
            colors[line.Name]=picker.Color;
            ArchiveReports.SaveColors(colorsPath,colors);
            chart.Colors=colors;
            chart.Configure(independent.Checked,limits.Checked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or ArgumentException)
        { MessageBox.Show(this,ex.Message); }
    }
    private void ExportImage()
    {
        if (chart.Lines.Count==0 || chart.Picking) return;
        using var picker=new SaveFileDialog { Filter="PNG (*.png)|*.png",DefaultExt="png",
            FileName=$"trends-{DateTime.Now:yyyyMMdd-HHmmss}.png" };
        try
        {
            using var image=chart.Picture();
            if (picker.ShowDialog(this)!=DialogResult.OK) return;
            if (!string.Equals(Path.GetExtension(picker.FileName),".png",StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("Нужно расширение .png.","Use the .png extension."));
            ArchiveReports.SavePng(picker.FileName,image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        { MessageBox.Show(this,ex.Message); }
    }
    private void ManageSet(string action)
    {
        try
        {
            var all=ArchiveReports.LoadSets(setsPath);
            var name=sets.Text.Trim();
            if (action!="list")
            {
                if (name.Length==0) { MessageBox.Show(this,T("Введите имя набора.","Enter a set name.")); return; }
                bool exists=all.TryGetValue(name,out var selected);
                if (!exists && action!="save") { MessageBox.Show(this,T("Набор не найден.","Set not found.")); return; }
                if (action=="apply")
                {
                    var missing=selected.Where(k=>!data.ContainsKey(k)).ToArray();
                    if (missing.Length>0)
                        MessageBox.Show(this,T("Нет в сеансе — ","Missing from session — ")+string.Join(", ",missing));
                    if (missing.Length==selected.Length) return;
                    filling=true;
                    try {
                        for (int i=0;i<tags.Items.Count;i++) tags.SetItemChecked(i,selected.Contains((string)tags.Items[i]));
                    } finally { filling=false; }
                    ShowTags();
                    return;
                }
                var chosen=tags.CheckedItems.Cast<string>().ToArray();
                if (action=="save" && chosen.Length==0) { MessageBox.Show(this,T("Выберите теги.","Select tags.")); return; }
                if (exists && MessageBox.Show(this,action=="remove" ? T($"Удалить набор «{name}»?",$"Delete set “{name}”?") :
                    T($"Заменить набор «{name}»?",$"Replace set “{name}”?"),Text,MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
                if (action=="remove") { all.Remove(name); name=""; }
                else all[name]=chosen;
                ArchiveReports.SaveSets(setsPath,all);
            }
            sets.Items.Clear();
            sets.Items.AddRange(all.Keys.OrderBy(k=>k).ToArray());
            sets.Text=name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or ArgumentException)
        { MessageBox.Show(this,ex.Message); }
    }
    private async Task Export()
    {
        if (!(sessions.SelectedItem is ValueArchive.Session session) || chart.Lines.Count==0 || exporting) return;
        using var picker=new SaveFileDialog { Filter="Excel (*.xlsx)|*.xlsx",DefaultExt="xlsx",
            FileName=$"trends-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx" };
        var lines=chart.Lines.ToArray();
        exporting=true;
        excel.Enabled=false;
        try
        {
            if (picker.ShowDialog(this)!=DialogResult.OK) return;
            string path=picker.FileName;
            if (!string.Equals(Path.GetExtension(path),".xlsx",StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("Нужно расширение .xlsx.","Use the .xlsx extension."));
            await Task.Run(()=>ArchiveReports.Export(path,session.Id,lines));
            if (!IsDisposed) MessageBox.Show(this,T("Книга сохранена","Workbook saved")+"\r\n"+path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Xml.XmlException)
        { if (!IsDisposed) MessageBox.Show(this,ex.Message); }
        finally { exporting=false; if (!IsDisposed) excel.Enabled=chart.Lines.Count>0 && !chart.Picking; }
    }
    private void AutoLabel()
    {
        auto.Text=auto.Checked && !chart.Follow ? T("Авто · пауза","Auto · paused") : T("Авто · 2 с","Auto · 2 s");
    }
    private async Task UpdateLive()
    {
        if (browsing || updating || exporting || !sessions.Enabled || !chart.Follow || WindowState==FormWindowState.Minimized) return;
        if (!(sessions.SelectedItem is ValueArchive.Session session))
        {
            var folder=Folder;
            updating=true;
            try
            {
                var list=await Task.Run(()=>ValueArchive.List(folder));
                if (IsDisposed || !auto.Checked || Folder!=folder || sessions.Items.Count!=0 || list.Length==0) return;
                sessions.Items.AddRange(list);
                sessions.SelectedIndex=0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { if (!IsDisposed && Folder==folder) status.Text=ex.Message; }
            finally { updating=false; }
            return;
        }
        if (session.Result!=null) return;
        var before=snapshot;
        updating=true;
        try
        {
            var next=await Task.Run(()=>ValueArchive.Refresh(session,before));
            if (IsDisposed || browsing || !auto.Checked || !chart.Follow || sessions.SelectedItem!=session ||
                snapshot!=before || next==before) return;
            Display(next,before!=null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { if (!IsDisposed && sessions.SelectedItem==session) status.Text=ex.Message; }
        finally { updating=false; }
    }
    private void Reload()
    {
        auto.Enabled=true;
        string id=(sessions.SelectedItem as ValueArchive.Session)?.Id;
        sessions.Items.Clear();
        tags.Items.Clear();
        chart.SetData(new(),false);
        snapshot=null;
        data=new();
        days.Value=0;
        status.Text=Folder+"\r\n"+T("Нет записей","No samples");
        try
        {
            var list=ValueArchive.List(Folder);
            sessions.Items.AddRange(list);
            if (list.Length>0) sessions.SelectedIndex=Math.Max(0,Array.FindIndex(list,s=>s.Id==id));
            days.Value=ValueArchive.Days(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { MessageBox.Show(this,ex.Message); }
    }
    private async Task LoadSession()
    {
        if (!(sessions.SelectedItem is ValueArchive.Session session)) return;
        auto.Enabled=session.Result==null;
        if (!auto.Enabled) auto.Checked=false;
        snapshot=null;
        data=new();
        chart.SetData(new(),false);
        tags.Items.Clear();
        source.Enabled=sessions.Enabled=refresh.Enabled=search.Enabled=false;
        status.Text=T("Чтение архива…","Reading archive…");
        try
        {
            var next=session.Result ?? await Task.Run(()=>ValueArchive.Refresh(session,null));
            if (IsDisposed) return;
            Display(next,false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { if (!IsDisposed) status.Text=ex.Message; }
        finally { if (!IsDisposed) source.Enabled=sessions.Enabled=refresh.Enabled=search.Enabled=true; }
    }
    private void Display(ValueArchive.Snapshot next,bool live)
    {
        bool firstData=data.Count==0;
        bool rebuild=!live || next.Data.Count!=data.Count || next.Data.Keys.Any(k=>!data.ContainsKey(k));
        snapshot=next;
        chart.Limits=next.Limits;
        data=next.Data;
        skipped=next.Skipped;
        if (rebuild)
        {
            filling=true;
            tags.BeginUpdate();
            try
            {
                tags.Items.Clear();
                foreach (var key in data.Keys.OrderBy(k=>k)) tags.Items.Add(key,preferred.Contains(key));
                if (tags.Items.Count>0 && tags.CheckedItems.Count==0 && (!live || firstData || preferred.Length>0)) tags.SetItemChecked(0,true);
            }
            finally { tags.EndUpdate(); filling=false; }
        }
        ShowTags();
        if (tags.Items.Count==0) status.Text=Folder+"\r\n"+T("Нет данных. Пропущено ","No data. Skipped ")+skipped;
    }
    private void ShowTags()
    {
        preferred=tags.CheckedItems.Cast<string>().ToArray();
        chart.SetData(preferred.ToDictionary(k=>k,k=>data[k]),true);
    }

    private static string Num(double? n)=>n?.ToString("G8") ?? "—";
    private void SizeChart()
    {
        int bands=independent.Checked ? chart.Lines.Count(line=>!line.Second) : 1;
        int height=Math.Max(viewport.ClientSize.Height,90+bands*(chart.Font.Height+85));
        if (chart.Height!=height) chart.Height=height;
    }
    private static string Stamp(long ticks)=>new DateTime(ticks,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
    private void ShowStats()
    {
        SizeChart();
        var selected=stats.CurrentRow?.Tag as string;
        stats.Rows.Clear();
        excel.Enabled=chart.Lines.Count>0 && !chart.Picking && !exporting;
        png.Enabled=chart.Lines.Count>0 && !chart.Picking;
        exceedances.Enabled=chart.Lines.Count>0 && !chart.Picking;
        color.Enabled=chart.Lines.Count>0;
        limits.Enabled=chart.Lines.Any(line=>chart.HasLimits(line.Name));
        AutoLabel();
        foreach (var line in chart.Lines)
        {
            var r=line.Range;
            chart.Limits.TryGetValue(line.Name,out var alarm);
            var row=stats.Rows[stats.Rows.Add((line.Second ? "B  ┄  " : "A  ━  ")+line.Name,
                $"{r.Valid} / {r.Limit-r.First}",Num(r.Min),Num(r.Mean),Num(r.Max),"","","",Num(alarm.Low),Num(alarm.High))];
            row.Tag=line.Name;
            row.Cells[0].ToolTipText=$"{line.Name}    Low {Num(alarm.Low)}    High {Num(alarm.High)}";
            if (selected==line.Name && !line.Second) stats.CurrentCell=row.Cells[0];
            row.Cells[0].Style.ForeColor=line.Color;
            row.Cells[0].Style.SelectionForeColor=line.Color;
            row.Cells[0].Style.SelectionBackColor=Color.AliceBlue;
        }
        if (selected==null) stats.ClearSelection();
        compare.Enabled=chart.CanCompare || chart.Picking || chart.Comparing;
        compare.Text=chart.Picking ? T("Отмена","Cancel") : chart.Comparing ? T("Убрать B","Remove B") : T("Сравнить…","Compare…");
        var hint=chart.Picking ? T("Щёлкните начало B на графике. Длительность равна A.","Click the start of B. Duration matches A.") :
            chart.Comparing ? T("A сплошная, B пунктирная. Время от начала периода.","A solid, B dashed. Time from period start.") :
            chart.Lines.Count==0 ? T("Выберите до шести тегов.","Select up to six tags.") :
            T("Выделите период A мышью и нажмите «Сравнить».","Drag to select A, then click Compare.");
        var mixed=snapshot!=null && chart.Lines.Any(l=>snapshot.DifferentLimits.Contains(l.Name));
        status.Text=Folder+"\r\n"+(mixed ? T("Пороги различаются между сеансами. См. «Выходы за пороги».",
            "Limits vary by session. See Limit violations.") : hint)+(skipped>0 ? T($" Пропущено строк {skipped}",$" Skipped rows {skipped}") : "");
        ShowMeasurements();
    }
    private void ShowMeasurements()
    {
        bool show=chart.Mark1.HasValue;
        clearMarks.Enabled=show;
        AutoLabel();
        for (int i=10;i<14;i++) stats.Columns[i].Visible=show;
        if (!show)
        {
            readout.Text=T("Щелчки — курсоры 1 и 2. Колесо — масштаб. Ctrl + протягивание или средняя кнопка — сдвиг.",
                "Click to place cursors 1 and 2. Wheel to zoom. Ctrl-drag or middle-drag to pan.");
            return;
        }
        string Seconds(long ticks)=>TimeSpan.FromTicks(ticks).TotalSeconds.ToString("0.###");
        string suffix=T(" с"," s");
        string Mark(long t)=>chart.Comparing ? "+"+Seconds(t-chart.Lines[0].Range.From)+suffix : Stamp(t);
        var first=chart.Mark1.Value;
        readout.Text="  1   "+Mark(first)+(chart.Mark2 is long last ?
            "      2   "+Mark(last)+"      Δt   "+Seconds(last-first)+suffix :
            T("      Укажите второй курсор.","      Place the second cursor."));
        for (int i=0;i<chart.Lines.Count;i++)
        {
            var (a,b,difference)=chart.Measure(chart.Lines[i].Range);
            var cells=stats.Rows[i].Cells;
            cells[10].Value=Num(a?.Value);
            cells[11].Value=Num(b?.Value);
            cells[12].Value=Num(difference);
            cells[13].Value=a.HasValue && b.HasValue ? Seconds((b.Value.Time-a.Value.Time).Ticks) : "—";
            string Detail(SamplePoint? sample)=>sample.HasValue ? Stamp(sample.Value.Time.Ticks)+"  "+sample.Value.Quality : "";
            cells[10].ToolTipText=Detail(a);
            cells[11].ToolTipText=Detail(b);
        }
    }
    private void ShowCursor(long elapsed)
    {
        for (int i=0;i<chart.Lines.Count;i++)
        {
            var item=chart.Lines[i].Range.Nearest(elapsed);
            var cells=stats.Rows[i].Cells;
            cells[5].Value=item.HasValue ? Stamp(item.Value.Time.Ticks) : "";
            cells[6].Value=item.HasValue ? Num(item.Value.Value) : "";
            cells[7].Value=item?.Quality ?? "";
        }
    }

    internal class Trend : Control
    {
        private static readonly Color[] Palette={Color.RoyalBlue,Color.Firebrick,Color.SeaGreen,Color.DarkViolet,Color.DarkOrange,Color.Teal};
        internal readonly List<(string Name,Color Color,bool Second,ArchiveRange Range)> Lines=new();
        internal Action Updated;
        internal Action<long> Hover;
        internal Action Measured;
        internal long? Mark1 { get; private set; }
        internal long? Mark2 { get; private set; }
        private int moving,pan=-1;
        internal (SamplePoint? First,SamplePoint? Second,double? Delta) Measure(ArchiveRange range)
        {
            SamplePoint? Get(long? t)=>t.HasValue ? range.Nearest(t.Value-start) : null;
            var a=Get(Mark1);
            var b=Get(Mark2);
            double? diff=b?.Value-a?.Value;
            return (a,b,diff.HasValue && TagProcessing.Finite(diff.Value) ? diff : null);
        }
        internal void ClearMeasurements()
        {
            Mark1=Mark2=null;
            moving=0;
            Measured?.Invoke();
            Invalidate();
        }
        private void Place(int which,int x)
        {
            long t=start+Offset(x);
            if (which==1) Mark1=t;
            else Mark2=t;
            Measured?.Invoke();
            Invalidate();
        }
        internal Dictionary<string,Color> Colors=new();
        internal Dictionary<string,(double? Low,double? High)> Limits=new();
        internal bool HasLimits(string tag)=>Limits.TryGetValue(tag,out var l) && (l.Low.HasValue || l.High.HasValue);
        private bool separate,showLimits=true;
        internal void Configure(bool split,bool thresholds)
        {
            separate=split;
            showLimits=thresholds;
            UpdateLines();
        }
        private Dictionary<string,List<SamplePoint>> data=new();
        private long first,last,start,end,second=-1;
        internal bool Picking { get; private set; }
        internal bool Comparing=>second>=0;
        internal bool Follow=>!Picking && !Comparing && !CanCompare && anchor<0 && pan<0 && !Mark1.HasValue;
        internal bool CanCompare=>data.Count>0 && end>start && end-start<last-first;
        private int anchor=-1,cursor=-1;
        private Rectangle Plot=>new(108,52,Math.Max(1,Width-136),Math.Max(1,Height-90));
        internal Trend() { DoubleBuffered=true; BackColor=Color.White; ResizeRedraw=true; Cursor=Cursors.Cross; }
        internal void SetData(Dictionary<string,List<SamplePoint>> list,bool keep)
        {
            bool zoomed=CanCompare;
            data=list;
            first=list.Count==0 ? 0 : list.Values.Min(p=>p[0].Time.Ticks);
            last=list.Count==0 ? 0 : list.Values.Max(p=>p[p.Count-1].Time.Ticks);
            if (!keep || !zoomed || start<first || end>last || (Comparing && (second<first || second+end-start>last))) ResetRange();
            else { Picking=false; UpdateLines(); }
        }
        internal void ResetRange()
        {
            Mark1=Mark2=null;
            start=first; end=last; second=-1; Picking=false;
            UpdateLines();
        }
        internal void Locate(ArchiveSearch.Hit hit)
        {
            long offset=hit.Period=="B" && Comparing ? second-start : 0;
            long a=hit.First.Ticks-offset,b=hit.Last.Ticks-offset;
            long pad=Math.Max(TimeSpan.TicksPerSecond,(b-a)/5);
            long left=Math.Max(start,a-pad),right=Math.Min(end,b+pad);
            Mark1=a;
            Mark2=b;
            if (Comparing) second+=left-start;
            start=left;
            end=right;
            UpdateLines();
        }
        internal void Compare()
        {
            Mark1=Mark2=null;
            if (Comparing) second=-1;
            else Picking=!Picking;
            UpdateLines();
        }
        private long TimeLeft=>Picking ? first : start;
        private long TimeRight=>Picking ? last : end;
        private void UpdateLines()
        {
            anchor=cursor=pan=-1;
            moving=0;
            Cursor=Cursors.Cross;
            if (Mark1<start || Mark1>end || Mark2<start || Mark2>end) Mark1=Mark2=null;
            Lines.Clear();
            int k=0;
            foreach (var pair in data)
            {
                var color=Colors.TryGetValue(pair.Key,out var saved) ? saved : Palette[k];
                k++;
                Lines.Add((pair.Key,color,false,new ArchiveRange(pair.Value,TimeLeft,TimeRight)));
                if (Comparing) Lines.Add((pair.Key,color,true,new ArchiveRange(pair.Value,second,second+(end-start))));
            }
            DropChart();
            Updated?.Invoke();
            Invalidate();
        }
        private long Offset(int x)
        {
            var p=Plot;
            if (x<=p.Left) return 0;
            if (x>=p.Right) return TimeRight-TimeLeft;
            return (long)((TimeRight-TimeLeft)*((x-p.Left)/(double)p.Width));
        }
        private int X(long ticks)=>TimeRight==TimeLeft ? Plot.Left+Plot.Width/2 :
            Plot.Left+(int)(Plot.Width*(ticks/(double)(TimeRight-TimeLeft)));
        // Both periods move by the same amount and retain their relative offset.
        private long Earliest=>Comparing ? Math.Max(first,first+(start-second)) : first;
        private long Latest=>Comparing ? Math.Min(last,last+(start-second)) : last;
        private long ClampStart(long proposed,long length)=>Math.Max(Earliest,Math.Min(Latest-length,proposed));
        private void Navigate(long next,long duration)
        {
            next=ClampStart(next,duration);
            if (next==start && duration==end-start) return;
            if (Comparing) second+=next-start;
            start=next;
            end=start+duration;
            UpdateLines();
        }
        private long PanStart(int x)=>ClampStart(start+Offset(pan)-Offset(x),end-start);
        private bool InPlot(Point p)=>p.X>=Plot.Left && p.X<=Plot.Right && p.Y>=Plot.Top && p.Y<=Plot.Bottom;
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!InPlot(e.Location) || Lines.Count==0 || (ModifierKeys & Keys.Shift)!=0)
            {
                base.OnMouseWheel(e);
                return;
            }
            if (e is HandledMouseEventArgs handled) handled.Handled=true;
            if (Picking || moving!=0 || anchor>=0 || pan>=0 || end==start || e.Delta==0) return;
            long old=end-start;
            var zoom=Math.Pow(2,Math.Max(-8,Math.Min(8,-e.Delta/120d)));
            long duration=(long)Math.Min(Latest-Earliest,Math.Max(TimeSpan.TicksPerMillisecond,old*zoom));
            long offset=Offset(e.X);
            Navigate(start+offset-(long)(duration*(offset/(double)old)),duration);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button==MouseButtons.Right) { ResetRange(); return; }
            if (!InPlot(e.Location) || Lines.Count==0) return;
            if (CanFocus) Focus();
            if (!Picking && (e.Button==MouseButtons.Middle ||
                (e.Button==MouseButtons.Left && (ModifierKeys & Keys.Control)!=0)))
            {
                pan=cursor=e.X;
                Cursor=Cursors.Hand;
                return;
            }
            if (e.Button!=MouseButtons.Left) return;
            if (Picking)
            {
                second=Math.Min(first+Offset(e.X),last-(end-start));
                Picking=false;
                UpdateLines();
            }
            else if (Mark1.HasValue && Math.Abs(X(Mark1.Value-start)-e.X)<=5 && Mark2.HasValue &&
                Math.Abs(X(Mark1.Value-start)-e.X)<Math.Abs(X(Mark2.Value-start)-e.X)) moving=1;
            else if (Mark2.HasValue && Math.Abs(X(Mark2.Value-start)-e.X)<=5) moving=2;
            else anchor=e.X;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int x=Math.Max(Plot.Left,Math.Min(Plot.Right,e.X));
            if (x==cursor) return;
            cursor=x;
            if (pan>=0) { Invalidate(); return; }
            if (moving!=0) { Place(moving,x); return; }
            Hover?.Invoke(Offset(x));
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            if (anchor>=0 || pan>=0 || moving!=0) return;
            cursor=-1;
            Hover?.Invoke(-1);
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (pan>=0)
            {
                var next=PanStart(e.X);
                pan=cursor=-1;
                Cursor=Cursors.Cross;
                Navigate(next,end-start);
                Invalidate();
                return;
            }
            if (moving!=0)
            {
                Place(moving,e.X);
                moving=0;
                return;
            }
            if (anchor>=0 && Math.Abs(e.X-anchor)>5)
            {
                long a=Offset(Math.Min(e.X,anchor)),b=Offset(Math.Max(e.X,anchor));
                if (a<b) Navigate(start+a,b-a);
            }
            else if (anchor>=0)
            {
                int which=!Mark1.HasValue ? 1 : !Mark2.HasValue ? 2 :
                    Math.Abs(X(Mark1.Value-start)-e.X)<Math.Abs(X(Mark2.Value-start)-e.X) ? 1 : 2;
                anchor=-1;
                Place(which,e.X);
            }
            anchor=-1;
            Invalidate();
        }
        private Bitmap background;
        private void DropChart() { background?.Dispose(); background=null; }
        protected override void Dispose(bool disposing) { if (disposing) DropChart(); base.Dispose(disposing); }
        protected override void OnResize(EventArgs e) { DropChart(); base.OnResize(e); }
        protected override void OnFontChanged(EventArgs e) { DropChart(); base.OnFontChanged(e); }
        private string Caption(string name)
        {
            string text=name;
            if (showLimits && Limits.TryGetValue(name,out var pair))
            {
                if (pair.Low.HasValue) text+="    Low "+Num(pair.Low);
                if (pair.High.HasValue) text+="    High "+Num(pair.High);
            }
            return text;
        }

        internal Bitmap Picture()
        {
            var items=Lines.Where(l=>!l.Second).ToArray();
            int rowHeight=Font.Height+9;
            var image=new Bitmap(Width,Height+(items.Length+1)*rowHeight+8);
            try
            {
                using var g=Graphics.FromImage(image);
                g.Clear(Color.White);
                DrawSeries(g);
                var key=Comparing ? T("A — сплошная, B — пунктирная","A solid, B dashed") : "A";
                if (showLimits && items.Any(l=>HasLimits(l.Name)))
                    key+=T("     Low / High — точечные линии","     Low / High dotted");
                g.DrawString(key,Font,Brushes.DimGray,12,Height);
                int y=Height+rowHeight;
                foreach (var item in items)
                {
                    using var pen=new Pen(item.Color,3);
                    g.DrawLine(pen,14,y+Font.Height/2,46,y+Font.Height/2);
                    g.DrawString(Caption(item.Name),Font,Brushes.Black,52,y);
                    y+=rowHeight;
                }
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        internal (double Min,double Max) ScaleFor(string name)
        {
            double min=double.PositiveInfinity,max=double.NegativeInfinity;
            void Include(double? n)
            {
                if (!n.HasValue) return;
                min=Math.Min(min,n.Value);
                max=Math.Max(max,n.Value);
            }
            foreach (var line in Lines)
            {
                if (separate && line.Name!=name) continue;
                Include(line.Range.Min);
                Include(line.Range.Max);
                if (showLimits && Limits.TryGetValue(line.Name,out var limits))
                {
                    Include(limits.Low);
                    Include(limits.High);
                }
            }
            return (min,max);
        }

        private void DrawSeries(Graphics g)
        {
            var p=Plot;
            g.DrawString($"A    {Stamp(start)}   —   {Stamp(end)}",Font,Brushes.MidnightBlue,p.Left,4);
            if (Comparing) g.DrawString($"B    {Stamp(second)}   —   {Stamp(second+(end-start))}",Font,Brushes.DimGray,p.Left,24);
            if (Picking)
            {
                using var tint=new SolidBrush(Color.FromArgb(32,Color.RoyalBlue));
                g.FillRectangle(tint,X(start-first),p.Top,X(end-first)-X(start-first),p.Height);
            }
            var left=Comparing ? "00:00:00" : Stamp(TimeLeft);
            var right=Comparing ? TimeSpan.FromTicks(end-start).ToString() : Stamp(TimeRight);
            g.DrawString(left,Font,Brushes.Black,p.Left,p.Bottom+6);
            g.DrawString(right,Font,Brushes.Black,p.Right-g.MeasureString(right,Font).Width,p.Bottom+6);
            var tags=Lines.Where(l=>!l.Second).ToArray();
            int count=separate ? tags.Length : 1;
            using var ellipsis=new StringFormat { Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap };
            for (int band=0;band<count;band++)
            {
                var tag=tags[band];
                var (min,max)=ScaleFor(tag.Name);
                int top=p.Top+p.Height*band/count,bottom=p.Top+p.Height*(band+1)/count;
                if (separate)
                {
                    using var label=new SolidBrush(tag.Color);
                    g.DrawString(Caption(tag.Name),Font,label,new RectangleF(p.Left,top,p.Width,Font.Height+2),ellipsis);
                    top+=Font.Height+4;
                    bottom-=7;
                }
                if (bottom<=top) continue;
                if (min>max)
                {
                    g.DrawString(T("Нет достоверных значений","No valid values"),Font,Brushes.Firebrick,p.Left,top);
                    continue;
                }
                int ticks=bottom-top<Font.Height*5 ? 1 : 4;
                for (int i=0;i<=ticks;i++)
                {
                    var y=top+(bottom-top)*i/ticks;
                    g.DrawLine(Pens.Gainsboro,p.Left,y,p.Right,y);
                    if (min==max) continue;
                    double f=(double)i/ticks;
                    g.DrawString((max*(1-f)+min*f).ToString("G6"),Font,Brushes.Black,4,y-Font.Height/2);
                }
                if (min==max) g.DrawString(min.ToString("G6"),Font,Brushes.Black,4,(top+bottom-Font.Height)/2);
                double scale=Math.Max(Math.Abs(max),Math.Abs(min));
                int Y(double n)=>min==max ? (top+bottom)/2 : top+(int)((bottom-top)*((max/scale-n/scale)/(max/scale-min/scale)));
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                foreach (var line in Lines)
                {
                    if (separate && line.Name!=tag.Name) continue;
                    if (!line.Second && showLimits && Limits.TryGetValue(line.Name,out var limits))
                    {
                        using var guide=new Pen(line.Color,1.5f) { DashStyle=System.Drawing.Drawing2D.DashStyle.Dot };
                        foreach (var value in new[]{limits.Low,limits.High})
                        {
                            if (!value.HasValue) continue;
                            var y=Y(value.Value);
                            g.DrawLine(guide,p.Left,y,p.Right,y);
                        }
                    }
                    var r=line.Range;
                    var points=r.Points;
                    using var pen=new Pen(line.Color,1.6f);
                    using var brush=new SolidBrush(line.Color);
                    int px=-1,py=0;
                    float distance=0;
                    for (int i=r.First;i<r.Limit;)
                    {
                        if (i>r.First && points[i].SessionId!=points[i-1].SessionId) px=-1;
                        var x=X(points[i].Time.Ticks-r.From);
                        if (!(points[i].Value is double n)) { px=-1; i++; continue; }
                        int y=Y(n),low=y,high=y;
                        if (px<0) g.FillEllipse(brush,x-2,y-2,4,4);
                        else
                        {
                            if (line.Second)
                            {
                                pen.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;
                                pen.DashOffset=distance;
                                distance=(distance+(float)Math.Sqrt((x-px)*(x-px)+(y-py)*(y-py))/pen.Width)%4;
                            }
                            g.DrawLine(pen,px,py,x,y);
                        }
                        i++;
                        while (i<r.Limit && points[i].SessionId==points[i-1].SessionId &&
                            X(points[i].Time.Ticks-r.From)==x && points[i].Value is double next)
                        { y=Y(next); low=Math.Min(low,y); high=Math.Max(high,y); i++; }
                        if (low!=high) g.DrawLine(pen,x,low,x,high);
                        px=x; py=y;
                    }
                }
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.Default;
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Lines.Count==0 || Width<1 || Height<1) return;
            if (background==null)
            {
                background=new Bitmap(Width,Height);
                using var layer=Graphics.FromImage(background);
                layer.Clear(BackColor);
                DrawSeries(layer);
            }
            var g=e.Graphics;
            g.DrawImageUnscaled(background,0,0);
            var p=Plot;
            if (pan>=0 && cursor>=0 && end>start)
            {
                // Translate the cached plot while dragging. Recalculate statistics on release.
                long next=PanStart(cursor);
                int shift=(int)Math.Round(p.Width*((start-next)/(double)(end-start)));
                if (shift!=0)
                {
                    var state=g.Save();
                    g.SetClip(p);
                    g.FillRectangle(Brushes.WhiteSmoke,p);
                    g.DrawImage(background,new Rectangle(p.Left+shift,p.Top,p.Width,p.Height),p,GraphicsUnit.Pixel);
                    g.Restore(state);
                    g.FillRectangle(Brushes.White,p.Left,0,p.Width,Font.Height+6);
                    g.DrawString($"A    {Stamp(next)}   —   {Stamp(next+(end-start))}",Font,Brushes.MidnightBlue,p.Left,4);
                    if (Comparing)
                    {
                        var b=second+(next-start);
                        g.FillRectangle(Brushes.White,p.Left,23,p.Width,Font.Height+5);
                        g.DrawString($"B    {Stamp(b)}   —   {Stamp(b+(end-start))}",Font,Brushes.DimGray,p.Left,24);
                    }
                }
                return;
            }
            void Marker(long? ticks,Color color,string name,int y)
            {
                if (!ticks.HasValue) return;
                int x=X(ticks.Value-start);
                using var pen=new Pen(color,2);
                using var brush=new SolidBrush(color);
                g.DrawLine(pen,x,p.Top,x,p.Bottom);
                g.FillRectangle(brush,x-9,y,18,Font.Height+3);
                g.DrawString(name,Font,Brushes.White,x-5,y+1);
            }
            Marker(Mark1,Color.DarkCyan,"1",p.Top);
            Marker(Mark2,Color.DarkMagenta,"2",p.Bottom-Font.Height-3);
            if (cursor<0) return;
            g.DrawLine(Pens.Gray,cursor,p.Top,cursor,p.Bottom);
            if (anchor>=0)
            {
                using var shade=new SolidBrush(Color.FromArgb(40,Color.RoyalBlue));
                g.FillRectangle(shade,Math.Min(cursor,anchor),p.Top,Math.Abs(cursor-anchor),p.Height);
            }
        }
    }
}
