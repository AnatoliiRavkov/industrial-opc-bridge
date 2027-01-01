using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void ShowCalculations(bool journal)
    {
        string T(string ru,string en) => UiLanguage.T(ru,en);
        var live=runtime!=null;
        var engine=lastCalculations;
        GatewayProject project;
        try
        {
            project=live || journal ? new GatewayProject { Devices=devices.ToArray(), Calculations=calculations } : CaptureProject();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return;
        }
        using var dialog=new Form {
            Text=T("Расчёты и аварии","Calculations and alarms"), Font=Font, Icon=Icon, ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent, MinimumSize=new Size(750,430), ClientSize=new Size(1030,535)
        };
        var tabs=new TabControl { Dock=DockStyle.Fill };
        var edit=new TabPage(T("Формулы","Formulas"));
        var current=new TabPage(T("Состояние","Status"));
        var history=new TabPage(T("Журнал событий","Event journal"));
        var archive=new TabPage(T("Архив","Archive"));
        tabs.TabPages.AddRange(new[]{edit,current,history,archive});
        var bottom=new FlowLayoutPanel { Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(5) };
        dialog.Controls.Add(tabs);
        dialog.Controls.Add(bottom);
        var close=new Button { Text=T("Закрыть","Close"), AutoSize=true, DialogResult=DialogResult.Cancel };
        var save=new Button { Text=T("Применить","Apply"), AutoSize=true, Visible=!live && !journal };
        var export=new Button { Text=T("Экспорт CSV…","Export CSV…"), AutoSize=true };
        var remove=new Button { Text=T("Удалить строки","Remove rows"), AutoSize=true };
        var formula=new Button { Text=T("Редактор формулы…","Formula editor…"), AutoSize=true };
        var ack=new Button { Text=T("Квитировать","Acknowledge"), AutoSize=true };
        var trends=new Button { Text=T("История и графики…","History and trends…"),AutoSize=true };
        bottom.Controls.AddRange(new Control[]{close,save,remove,formula,ack,export,trends});
        dialog.CancelButton=close;
        var editable=!live && !journal;
        DataGridView Table(TabPage page,string note,bool modify=false)
        {
            var grid=new DataGridView {
                Dock=DockStyle.Fill,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,AutoGenerateColumns=false,
                AllowUserToAddRows=modify, AllowUserToDeleteRows=modify, ReadOnly=!modify,
                AllowUserToResizeRows=false, RowHeadersVisible=modify, RowHeadersWidth=28,
                SelectionMode=modify ? DataGridViewSelectionMode.RowHeaderSelect : DataGridViewSelectionMode.FullRowSelect,
                ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
            };
            grid.RowTemplate.Height=24;
            page.Controls.Add(grid);
            page.Controls.Add(new Label { Dock=DockStyle.Top,AutoSize=false,Height=60,Padding=new Padding(6),
                Text=note,ForeColor=Navy,TextAlign=ContentAlignment.MiddleLeft });
            return grid;
        }
        var rules=Table(edit,(editable ? T("Новая строка внизу. ","Use the last row to add a rule. ") :
            T("Только просмотр. Для настройки остановите сервер и откройте «Расчёты и аварии». ",
              "Read only. Stop the server and open Calculations and alarms to edit. "))+
            T("A — значение без расчёта. Для других операций выберите B или задайте число. Пустой порог отключён. Для бита используйте верхний порог 1. Разделитель — точка или запятая.",
              "A passes the source through. Otherwise choose B or enter a constant. Leave unused limits blank. For a bit use a high limit of 1. Decimal point and comma are accepted."),editable);
        var values=Table(current,live ? T("Текущие значения OPC UA в Devices → _Calculated и _Alarms. При потере качества последнее состояние аварии сохраняется.",
            "Live OPC UA values under Devices → _Calculated and _Alarms. Loss of quality preserves the last alarm state.") :
            T("Последний сеанс этого проекта. Обновление остановлено.","Last session of this project. Updates are stopped."));
        var events=Table(history,T("Последние 2000 событий текущего или последнего сеанса. Полный журнал записывается в CSV в папке events.",
            "Last 2000 events from this or the previous session. The full journal is written to CSV in the events folder."));
        var file=new TextBox { Dock=DockStyle.Bottom,ReadOnly=true,Text=engine?.FilePath ?? Path.Combine(DataFolder,"events") };
        history.Controls.Add(file);
        var warning=new Label { Dock=DockStyle.Bottom,ForeColor=Color.DarkRed,Visible=false,Height=25,AutoEllipsis=true };
        history.Controls.Add(warning);
        var samplesGrid=Table(archive,T("Последние 2000 отсчётов. Период в секундах задаётся на вкладке «Формулы». 0 отключает запись. Два файла по 8 МиБ на сеанс.",
            "Latest 2000 samples. Set the period in seconds on Formulas. 0 disables recording. Two 8 MiB files per session."));
        var activeFolder=engine?.ArchivePath(0) is string path ? Path.GetDirectoryName(path) : Path.Combine(DataFolder,"archive");
        var archiveFile=new TextBox { Dock=DockStyle.Bottom,ReadOnly=true,Text=activeFolder };
        trends.Click+=(_,_)=>{
            using var viewer=new ArchiveViewer(DataFolder,activeFolder) { Icon=Icon,Font=Font };
            viewer.ShowDialog(dialog);
        };
        archive.Controls.Add(archiveFile);
        var archiveWarning=new Label { Dock=DockStyle.Bottom,ForeColor=Color.DarkRed,Visible=false,Height=25,AutoEllipsis=true };
        archive.Controls.Add(archiveWarning);
        void Col(DataGridView grid,string title,int width,string[] choices=null)
        {
            DataGridViewColumn col;
            if (choices==null) col=new DataGridViewTextBoxColumn();
            else
            {
                var combo=new DataGridViewComboBoxColumn { FlatStyle=FlatStyle.Flat,MaxDropDownItems=18,DropDownWidth=350 };
                combo.Items.AddRange(choices);
                col=combo;
            }
            col.HeaderText=title;
            col.Width=width;
            col.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(col);
        }
        var sources=new[]{""}.Concat(CalculationEngine.Sources(project).Keys.Concat(calculations.SelectMany(r=>new[]{r.Source,r.Other}))
            .Where(s=>!string.IsNullOrEmpty(s)).Distinct().OrderBy(s=>s)).ToArray();
        Col(rules,T("Имя","Name"),132);
        Col(rules,T("Тег A","Tag A"),192,sources);
        Col(rules,T("Опер.","Op"),65,CalculationEngine.Operations);
        Col(rules,T("Тег B","Tag B"),192,sources);
        Col(rules,T("Число B","Const B"),86);
        Col(rules,T("Низ ≤","Low ≤"),85);
        Col(rules,T("Верх ≥","High ≥"),85);
        Col(rules,T("Гистерезис","Hysteresis"),96);
        Col(rules,T("Формула","Expression"),235);
        Col(rules,T("Архив, с","Archive, s"),100);
        rules.DefaultValuesNeeded+=(_,e)=>{ e.Row.Cells[2].Value="A"; e.Row.Cells[4].Value="0"; e.Row.Cells[7].Value="0"; };
        string Num(double? v) => v?.ToString("R",CultureInfo.InvariantCulture) ?? "";
        foreach (var r in calculations)
            rules.Rows.Add(r.Name,r.Source,r.Operation,r.Other,Num(r.Constant),Num(r.Low),Num(r.High),Num(r.Hysteresis),r.Expression,r.ArchiveSeconds);
        Col(values,T("Имя","Name"),180);
        Col(values,T("Значение","Value"),160);
        Col(values,T("Авария","Alarm"),130);
        Col(values,T("Качество","Quality"),240);
        Col(values,T("Обновление","Updated"),190);
        Col(events,T("Местное время","Local time"),180);
        Col(events,T("Имя","Name"),160);
        Col(events,T("Событие","Event"),115);
        Col(events,T("Состояние","State"),120);
        Col(events,T("Значение","Value"),135);
        Col(events,T("Качество","Quality"),200);
        Col(values,T("Квитировал","Acknowledged by"),145);
        values.Columns[5].DisplayIndex=3;
        values.MultiSelect=false;
        Col(events,T("Оператор","Operator"),135);
        foreach (int c in new[]{0,1,4,5,3,6}) Col(samplesGrid,events.Columns[c].HeaderText,events.Columns[c].Width);
        CalculationEngine.Entry[] displayed=Array.Empty<CalculationEngine.Entry>();
        samplesGrid.VirtualMode=true;
        samplesGrid.CellValueNeeded+=(_,e)=>{
            if (e.RowIndex<0 || e.RowIndex>=displayed.Length) return;
            var item=displayed[e.RowIndex];
            e.Value=e.ColumnIndex switch { 0=>Stamp(item.Time),1=>item.Name,2=>Num(item.Value),
                3=>item.Quality,4=>StateName(item.State),_=>item.Operator };
        };
        if (engine!=null) foreach (var r in engine.Rules) values.Rows.Add(r.Name);
        string StateName(string s) => s switch {
            "Ack"=>T("Квитирование","Acknowledged"),
            "High"=>T("Верхний","High"), "Low"=>T("Нижний","Low"), "Normal"=>T("Норма","Normal"),
            "Alarm"=>T("Авария","Alarm"), "Clear"=>T("Снятие","Clear"), "Quality"=>T("Качество","Quality"),
            "Restored"=>T("Восстановлено","Restored"), _=>s };
        string Stamp(DateTime time) => time==default ? "—" : time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        long revision=-1,sampleRevision=-1;
        void RefreshView()
        {
            remove.Visible=editable && tabs.SelectedTab==edit;
            formula.Visible=editable && tabs.SelectedTab==edit;
            trends.Visible=tabs.SelectedTab==archive;
            ack.Visible=live && tabs.SelectedTab==current && engine!=null;
            export.Visible=(tabs.SelectedTab==history || tabs.SelectedTab==archive) && engine!=null;
            if (engine==null) return;
            if (tabs.SelectedTab==archive)
            {
                archiveWarning.Visible=engine.ArchiveError!=null || engine.RetentionError!=null || engine.MissedSamples!=0;
                archiveWarning.Text=$"{engine.ArchiveError} {engine.RetentionError}  {T("Пропущено","Missed")} {engine.MissedSamples}";
                if (sampleRevision==engine.SampleRevision) return;
                sampleRevision=engine.SampleRevision;
                displayed=engine.Samples();
                samplesGrid.RowCount=displayed.Length;
                samplesGrid.Invalidate();
                return;
            }
            if (tabs.SelectedTab==current)
            {
                var samples=engine.Values();
                for (int i=0;i<samples.Length;i++)
                {
                    var v=samples[i];
                    var row=values.Rows[i];
                    row.Tag=v.AcknowledgedBy==null && Opc.Ua.StatusCode.IsGood(v.Quality) ? v.AlarmId : 0L;
                    row.SetValues(engine.Rules[i].Name,Num(v.Value),StateName(v.Alarm),v.Quality.ToString(),Stamp(v.Time),
                        v.AcknowledgedBy ?? (v.AlarmId==0 ? "" : T("Ожидает","Pending")));
                    row.DefaultCellStyle.BackColor=!Opc.Ua.StatusCode.IsGood(v.Quality) ? Color.LemonChiffon :
                        v.Alarm=="Normal" ? Color.White : Color.MistyRose;
                }
            }
            ack.Enabled=values.CurrentRow?.Tag is long id && id!=0;
            if (tabs.SelectedTab!=history) return;
            warning.Visible=engine.DiskError!=null || engine.Dropped!=0;
            warning.Text=$"{engine.DiskError}  {T("Потеряно","Dropped")} {engine.Dropped}";
            if (revision==engine.Revision) return;
            revision=engine.Revision;
            events.Rows.Clear();
            foreach (var e in engine.Events())
            {
                var i=events.Rows.Add(Stamp(e.Time),e.Name,StateName(e.Kind),StateName(e.State),Num(e.Value),e.Quality,e.Operator);
                events.Rows[i].DefaultCellStyle.BackColor=e.Kind=="Alarm" ? Color.MistyRose :
                    e.Kind=="Quality" ? Color.LemonChiffon : Color.Honeydew;
            }
        }
        ack.Click+=(_,_)=>{
            var row=values.CurrentRow;
            if (row?.Tag is long id && !engine.Acknowledge(row.Index,id,Environment.UserName))
                MessageBox.Show(dialog,T("Состояние аварии изменилось.","Alarm state changed."));
            RefreshView();
        };
        values.SelectionChanged+=(_,_)=>ack.Enabled=values.CurrentRow?.Tag is long id && id!=0;
        tabs.SelectedIndexChanged+=(_,_)=>RefreshView();
        tabs.SelectedTab=journal ? history : live ? current : edit;
        RefreshView();
        using var timer=new Timer { Interval=500 };
        timer.Tick+=(_,_)=>RefreshView();
        if (live) timer.Start();
        remove.Click+=(_,_)=>{
            var rows=rules.SelectedRows.Cast<DataGridViewRow>().Where(r=>!r.IsNewRow).ToArray();
            if (rows.Length==0 && rules.CurrentRow?.IsNewRow==false) rows=new[]{rules.CurrentRow};
            foreach (var row in rows) rules.Rows.Remove(row);
        };
        export.Click+=(_,_)=>{
            bool isArchive=tabs.SelectedTab==archive;
            var snapshot=isArchive ? displayed : engine.Events();
            using var picker=new SaveFileDialog { Filter="CSV (*.csv)|*.csv",FileName=isArchive ? "values.csv" : "events.csv" };
            if (picker.ShowDialog(dialog)!=DialogResult.OK) return;
            try {
                if (new[]{engine.FilePath,engine.ArchivePath(0),engine.ArchivePath(1)}.Contains(picker.FileName,StringComparer.OrdinalIgnoreCase))
                    throw new IOException(T("Выберите другой файл.","Choose another file."));
                File.WriteAllLines(picker.FileName,new[]{isArchive ? CalculationEngine.Entry.SampleHeader : CalculationEngine.Entry.Header}.Concat(
                    snapshot.AsEnumerable().Reverse().Select(e=>isArchive ? e.SampleCsv() : e.Csv())),new UTF8Encoding(true));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(dialog,ex.Message); }
        };
        formula.Click+=(_,_)=>{
            if (!rules.EndEdit()) return;
            var row=rules.CurrentRow;
            if (row==null || row.IsNewRow)
            {
                MessageBox.Show(dialog,T("Сначала введите имя расчёта.","Enter a calculation name first."));
                return;
            }
            using var editor=new Form { Text=T("Формула","Formula")+" — "+row.Cells[0].Value,Icon=Icon,Font=Font,
                StartPosition=FormStartPosition.CenterParent,ShowInTaskbar=false,ClientSize=new Size(640,300),
                MinimumSize=new Size(580,330) };
            var input=new TextBox { Multiline=true,ScrollBars=ScrollBars.Vertical,MaxLength=1024,
                Dock=DockStyle.Fill,Text=Convert.ToString(row.Cells[8].Value),AcceptsReturn=true };
            var note=new Label { Dock=DockStyle.Top,Height=65,Padding=new Padding(7),ForeColor=Navy,
                Text=T("Формула заменяет операцию. Очистите поле для возврата к операции. B — тег или число. Пример: max(A-B, 0) * 1.5. Десятичный разделитель — точка.",
                    "An expression overrides Op. Clear it to use Op again. B is a tag or constant. Example: max(A-B, 0) * 1.5. Use a decimal point.") };
            var tools=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true };
            var tags=new ComboBox { Width=320,DropDownStyle=ComboBoxStyle.DropDownList };
            var available=CalculationEngine.Sources(project);
            tags.Items.AddRange(available.Keys.OrderBy(s=>s).ToArray());
            if (tags.Items.Count>0) tags.SelectedIndex=0;
            var insert=new Button { AutoSize=true,Text=T("Вставить тег","Insert tag"),Enabled=tags.Items.Count>0 };
            tools.Controls.AddRange(new Control[]{tags,insert});
            tools.SetFlowBreak(insert,true);
            void Insert(string token)
            {
                input.SelectedText=token;
                if (token.EndsWith(")")) input.SelectionStart-=token.Contains(",") ? 3 : 1;
                input.Focus();
            }
            insert.Click+=(_,_)=>Insert("["+tags.Text+"]");
            foreach (var token in new[]{"A","B","+","-","*","/","()","abs()","sqrt()","round()","min(, )","max(, )","pow(, )"})
            {
                var button=new Button { Text=token,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink };
                button.Click+=(_,_)=>Insert(token);
                tools.Controls.Add(button);
            }
            var actions=new FlowLayoutPanel { Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft };
            var cancel=new Button { Text=T("Отмена","Cancel"),AutoSize=true,DialogResult=DialogResult.Cancel };
            var ok=new Button { Text="OK",AutoSize=true };
            actions.Controls.AddRange(new Control[]{cancel,ok});
            editor.CancelButton=cancel;
            editor.Controls.AddRange(new Control[]{input,tools,note,actions});
            ok.Click+=(_,_)=>{
                var expression=input.Text.Trim();
                try
                {
                    if (expression!="")
                    {
                        var check=new Calculation { Name="Test",Source=Convert.ToString(row.Cells[1].Value),
                            Other=Convert.ToString(row.Cells[3].Value),Expression=expression };
                        CalculationEngine.Validate(new GatewayProject { Devices=project.Devices,Calculations=new[]{check} });
                    }
                    row.Cells[8].Value=expression;
                    rules.CurrentCell=row.Cells[8];
                    editor.DialogResult=DialogResult.OK;
                }
                catch (FormatException ex) { MessageBox.Show(editor,ex.Message); input.Focus(); }
            };
            editor.ShowDialog(dialog);
        };
        save.Click+=(_,_)=>{
            if (!rules.EndEdit()) return;
            try {
                var draft=rules.Rows.Cast<DataGridViewRow>().Where(r=>!r.IsNewRow).Select(row=>{
                    string Cell(int i)=>Convert.ToString(row.Cells[i].Value).Trim();
                    double? Number(int i) {
                        if (Cell(i)=="") return null;
                        if (double.TryParse(Cell(i).Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)
                            && TagProcessing.Finite(n)) return n;
                        throw new FormatException($"{row.Index+1} · {rules.Columns[i].HeaderText}");
                    }
                    var op=Cell(2)=="" ? "A" : Cell(2);
                    var simple=op=="A" && Cell(8)=="";
                    var other=simple ? "" : Cell(3);
                    if (!int.TryParse(Cell(9)=="" ? "0" : Cell(9),out int period))
                        throw new FormatException($"{row.Index+1} — {rules.Columns[9].HeaderText}");
                    return new Calculation { Name=Cell(0), Source=Cell(1), Operation=op, Other=other,
                        Expression=Cell(8), ArchiveSeconds=period,
                        Constant=simple || other!="" ? 0 : Number(4) ?? 0,
                        Low=Number(5), High=Number(6), Hysteresis=Number(7) ?? 0 };
                }).ToArray();
                project.Calculations=draft;
                CalculationEngine.Validate(project);
                calculations=draft;
                status.Text=T("Расчёты обновлены. Сохраните проект.","Calculations updated. Save the project.");
                dialog.DialogResult=DialogResult.OK;
            } catch (FormatException ex) { MessageBox.Show(dialog,ex.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        };
        dialog.ShowDialog(this);
    }
}
