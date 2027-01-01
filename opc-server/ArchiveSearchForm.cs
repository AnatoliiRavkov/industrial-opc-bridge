using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class ArchiveViewer
{
    private readonly Button search=new() { Text=T("По датам…","Date range…"),AutoSize=true };
    private readonly Button exceedances=new() { Text=T("Выходы за пороги…","Limit violations…"),AutoSize=true,Enabled=false };
    private bool browsing;

    private void SearchDates()
    {
        ValueArchive.Session[] files;
        try { files=ValueArchive.List(Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this,ex.Message); return; }
        if (files.Length==0) { MessageBox.Show(this,T("В этой папке нет сеансов.","No sessions in this folder.")); return; }
        using var dialog=new Form { Text=T("Поиск в архиве","Archive search"),Icon=Icon,Font=Font,
            StartPosition=FormStartPosition.CenterParent,MinimumSize=new Size(600,400),ClientSize=new Size(660,490),ShowInTaskbar=false };
        var dates=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(6) };
        DateTimePicker Picker(string title,DateTime date)
        {
            var picker=new DateTimePicker { Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd HH:mm:ss",Width=195,Value=date };
            dates.Controls.Add(new Label { Text=title,AutoSize=true,Padding=new Padding(0,5,0,0) });
            dates.Controls.Add(picker);
            return picker;
        }
        var day=files[0].Last.ToLocalTime().Date;
        var from=Picker(T("С","From"),day);
        var to=Picker(T("По","Through"),day.AddDays(1).AddSeconds(-1));
        var allDates=new CheckBox { Text=T("Все даты","All dates"),AutoSize=true };
        dates.Controls.Add(allDates);
        dates.SetFlowBreak(allDates,true);
        allDates.CheckedChanged+=(_,_)=>from.Enabled=to.Enabled=!allDates.Checked;
        var selectAll=new CheckBox { Text=T("Все сеансы","All sessions"),Checked=true,AutoSize=true };
        dates.Controls.Add(selectAll);
        dates.Controls.Add(new Label { Text=T("Местное время. Одинаковые имена тегов объединяются.",
            "Local time. Tags with matching names are combined."),AutoSize=true,Padding=new Padding(0,4,0,0) });
        var list=new CheckedListBox { Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false };
        foreach (var file in files) list.Items.Add(file,true);
        bool syncing=false;
        selectAll.ThreeState=false;
        selectAll.CheckedChanged+=(_,_)=>{
            if (syncing) return;
            syncing=true;
            list.BeginUpdate();
            for (int i=0;i<files.Length;i++) list.SetItemChecked(i,selectAll.Checked);
            list.EndUpdate();
            syncing=false;
        };
        list.ItemCheck+=(_,e)=>{
            if (syncing) return;
            syncing=true;
            selectAll.Checked=e.NewValue==CheckState.Checked && list.CheckedItems.Count==files.Length-1;
            syncing=false;
        };
        var bottom=new FlowLayoutPanel { Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,AutoSize=true,Padding=new Padding(6) };
        var run=new Button { Text=T("Найти","Search"),AutoSize=true };
        var cancel=new Button { Text=T("Отмена","Cancel"),AutoSize=true };
        var state=new Label { AutoSize=true,Padding=new Padding(0,6,0,0) };
        bottom.Controls.AddRange(new Control[]{cancel,run,state});
        dialog.Controls.AddRange(new Control[]{list,dates,bottom});
        dialog.AcceptButton=run;
        CancellationTokenSource pending=null;
        ValueArchive.Session found=null;
        cancel.Click+=(_,_)=>dialog.Close();
        dialog.FormClosing+=(_,e)=>{ if (pending!=null) { pending.Cancel(); e.Cancel=true; } };
        run.Click+=async (_,_)=>{
            var chosen=list.CheckedItems.Cast<ValueArchive.Session>().ToArray();
            if (chosen.Length==0) { state.Text=T("Выберите сеансы.","Select sessions."); return; }
            DateTime Local(DateTimePicker p)=>DateTime.SpecifyKind(p.Value.AddTicks(-(p.Value.Ticks%TimeSpan.TicksPerSecond)),DateTimeKind.Unspecified);
            DateTime a=Local(from),b=Local(to);
            if (!allDates.Checked && (a>b || TimeZoneInfo.Local.IsInvalidTime(a) || TimeZoneInfo.Local.IsInvalidTime(b)))
            { state.Text=T("Проверьте даты и время.","Check the dates and times."); return; }
            var start=allDates.Checked ? DateTime.SpecifyKind(DateTime.MinValue,DateTimeKind.Utc) : a.ToUniversalTime();
            var until=allDates.Checked ? DateTime.SpecifyKind(DateTime.MaxValue,DateTimeKind.Utc) : b.ToUniversalTime().AddSeconds(1);
            using var token=new CancellationTokenSource();
            pending=token;
            run.Enabled=dates.Enabled=list.Enabled=false;
            state.Text=T("Чтение…","Reading…");
            var progress=new Progress<int>(i=>{ if (pending==token) state.Text=$"{i} / {chosen.Length}"; });
            try
            {
                var result=await Task.Run(()=>ArchiveSearch.Combine(chosen,start,until,token.Token,progress));
                token.Token.ThrowIfCancellationRequested();
                if (result.Data.Count==0) { state.Text=T("За этот период нет данных.","No samples in this interval."); return; }
                string interval=allDates.Checked ? allDates.Text : $"{a:yyyy-MM-dd HH:mm:ss} — {b:yyyy-MM-dd HH:mm:ss}";
                found=new ValueArchive.Session { Id=T($"Поиск ({result.MatchedSessions}) · ",$"Search ({result.MatchedSessions}) · ")+interval,Result=result };
            }
            catch (OperationCanceledException) { state.Text=T("Поиск отменён.","Search cancelled."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            { MessageBox.Show(dialog,ex.Message); }
            finally { pending=null; run.Enabled=dates.Enabled=list.Enabled=true; }
            if (found!=null) dialog.DialogResult=DialogResult.OK;
        };
        browsing=true;
        try
        {
            if (dialog.ShowDialog(this)!=DialogResult.OK || found==null) return;
            var previous=sessions.Items.Cast<ValueArchive.Session>().FirstOrDefault(s=>s.Result!=null);
            sessions.Items.Insert(0,found);
            sessions.SelectedItem=found;
            if (previous!=null) sessions.Items.Remove(previous);
            sessions.DropDownWidth=540;
        }
        finally { browsing=false; }
    }

    private void ShowHits()
    {
        if (snapshot==null || chart.Lines.Count==0) return;
        browsing=true;
        try
        {
            var hits=chart.Lines.SelectMany(l=>ArchiveSearch.Find(snapshot,l.Name,l.Range,l.Second ? "B" : "A"))
                .OrderByDescending(h=>h.First).ToArray();
            if (hits.Length==0)
            {
                MessageBox.Show(this,T("В видимых данных выходов за пороги не найдено. Отсчёты без значений или порогов не проверяются.",
                    "No violations in the visible data. Missing values and unavailable limits are skipped."));
                return;
            }
            using var dialog=new Form { Text=T("Выходы за пороги","Limit violations")+$" ({hits.Length})",Icon=Icon,Font=Font,
                StartPosition=FormStartPosition.CenterParent,MinimumSize=new Size(680,380),ClientSize=new Size(1050,480),ShowInTaskbar=false };
            var grid=new DataGridView { Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
                RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,VirtualMode=true,BackgroundColor=Color.White };
            void Column(string name,int width)
            {
                var i=grid.Columns.Add("c"+grid.Columns.Count,name);
                grid.Columns[i].Width=width;
                grid.Columns[i].SortMode=DataGridViewColumnSortMode.NotSortable;
            }
            Column(T("Тег","Tag"),135); Column("A/B",45); Column(T("Тип","Type"),60);
            Column(T("Первый отсчёт","First sample"),170); Column(T("Последний отсчёт","Last sample"),170);
            Column(T("Порог","Limit"),90); Column(T("Экстремум","Extreme"),96);
            Column(T("Отсчёты","Samples"),80); Column(T("Сеанс","Session"),360);
            grid.CellValueNeeded+=(_,e)=>{
                var h=hits[e.RowIndex];
                e.Value=e.ColumnIndex switch { 0=>h.Name,1=>h.Period,2=>h.Side,3=>Stamp(h.First.Ticks),4=>Stamp(h.Last.Ticks),
                    5=>Num(h.Threshold),6=>Num(h.Peak),7=>h.Count.ToString(),_=>h.Session };
            };
            grid.RowCount=hits.Length;
            var open=new Button { Text=T("Показать на графике","Show on chart"),AutoSize=true,DialogResult=DialogResult.OK };
            var bar=new FlowLayoutPanel { AutoSize=true,Dock=DockStyle.Bottom };
            bar.Controls.Add(open);
            bar.Controls.Add(new Label { AutoSize=true,Padding=new Padding(6),Text=T("Проверка отсчётов без гистерезиса. Данные без порогов пропущены.",
                "Sample comparison without hysteresis. Samples without limits are skipped.") });
            dialog.Controls.AddRange(new Control[]{grid,bar});
            dialog.AcceptButton=open;
            grid.CellDoubleClick+=(_,e)=>{ if (e.RowIndex>=0) dialog.DialogResult=DialogResult.OK; };
            if (dialog.ShowDialog(this)==DialogResult.OK && grid.CurrentRow!=null) chart.Locate(hits[grid.CurrentRow.Index]);
        }
        finally { browsing=false; }
    }
}
