using System;
using System.Linq;
using System.Windows.Forms;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed class TagMetrics
{
    internal readonly string Name,Table;
    private DateTime? success;
    private long errors,good;
    private double? latency;
    private string status="—";

    internal readonly bool Numeric;
    internal readonly double Planned;
    double threshold;
    internal double Deadband=>System.Threading.Volatile.Read(ref threshold);
    internal bool SetBand(double value){
        if(!Numeric||!TagProcessing.Finite(value)||value<0)return false;
        System.Threading.Volatile.Write(ref threshold,value);return true;
    }
    internal TagMetrics(TagConfiguration tag,bool numeric=true) {
        Name=tag.Name; Table=tag.Table??""; Numeric=numeric;Planned=threshold=tag.Deadband;
    }

    internal void Record(bool ok,string message,double? ms)
    {
        lock(this)
        {
            if(ok) { success=DateTime.UtcNow; good++; }
            else errors++;
            status=message;
            latency=ms;
        }
    }

    internal (DateTime? last,long good,long errors,double? ms,string status) Snapshot()
    {
        lock(this) return (success,good,errors,latency,status);
    }

    internal static void Show(Form owner,string device,TagMetrics[] tags)
    {
        using var form=new Form { Text=device+" · "+T("Чтение тегов","Tag reads"),Width=1100,Height=500,
            StartPosition=FormStartPosition.CenterParent,Font=owner.Font,Icon=owner.Icon };
        var grid=new DataGridView {Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,RowHeadersVisible=false,VirtualMode=true};
        foreach(var title in T("Таблица|Тег|Последний успех|Чтение, мс|Успешно|Ошибки|Результат|Успех, %|Deadband",
            "Table|Tag|Last good (local)|Read ms|Good|Errors|Result|Good, %|Deadband").Split('|'))
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=title,SortMode=DataGridViewColumnSortMode.NotSortable });
        grid.Columns[2].Width=165;
        grid.Columns[6].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[6].MinimumWidth=160;
        var bar=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true };
        var search=new TextBox {Width=180};
        var failed=new CheckBox {Text=T("Были ошибки","Had errors"),AutoSize=true};
        var refresh=new Button {Text=T("Обновить","Refresh"),AutoSize=true};
        bar.Controls.AddRange(new Control[]{new Label {Text=T("Тег / таблица","Tag / table"),AutoSize=true},search,failed,refresh});
        var hint=new Label {Dock=DockStyle.Bottom,Height=34,Text=T(
            "Время приёма на сервере. Для блока указана общая длительность запроса с повторами. Для подписок длительность не измеряется.",
            "Local receipt time. Block members share the request duration including retries. Subscriptions have no read duration.")};
        var rows=tags.Select(t=>(tag:t,data:t.Snapshot())).ToArray();
        var visible=rows;
        void Filter()
        {
            var key=search.Text.Trim();
            visible=rows.Where(r=>(!failed.Checked || r.data.errors>0) &&
                (r.tag.Name.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0 ||
                 r.tag.Table.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0)).ToArray();
            grid.RowCount=visible.Length;
            grid.Invalidate();
        }
        grid.CellValueNeeded+=(_,e)=>{
            if(e.RowIndex<0 || e.RowIndex>=visible.Length)return;
            var r=visible[e.RowIndex];
            e.Value=e.ColumnIndex switch {
                0=>r.tag.Table,1=>r.tag.Name,2=>r.data.last?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"),
                3=>r.data.ms?.ToString("0.###"),4=>r.data.good,5=>r.data.errors,6=>r.data.status,
                7=>r.data.errors+r.data.good==0?"—":(100d*r.data.good/(r.data.good+r.data.errors)).ToString("0.##"),
                _=>r.tag.Numeric?r.tag.Deadband.ToString("G"):"—"
            };
        };
        var modify=new Button{Text=T("Изменить Deadband…","Change deadband…"),AutoSize=true};
        bar.Controls.Add(modify);
        modify.Click+=(_,_)=>{
            var selected=grid.SelectedRows.Cast<DataGridViewRow>().Select(r=>visible[r.Index].tag).ToArray();
            if(selected.Length==0||selected.Any(t=>!t.Numeric)){
                MessageBox.Show(form,T("Выберите числовые теги","Select numeric tags"));return;
            }
            using var edit=new Form{Text="Deadband · "+selected.Length,Font=owner.Font,ClientSize=new System.Drawing.Size(480,150),StartPosition=FormStartPosition.CenterParent};
            var field=new TextBox{Text=selected[0].Deadband.ToString("R"),Dock=DockStyle.Top};
            var reset=new CheckBox{Text=T("Вернуть значения проекта","Restore project values"),Dock=DockStyle.Top};
            var label=new Label{Dock=DockStyle.Top,Height=48,Text=T("Абсолютный порог публикации OPC UA. Действует до остановки. На запись и расчёты не влияет.","Absolute OPC UA publication threshold until shutdown. Writes and calculations are unchanged.")};
            var apply=new Button{Text=T("Применить","Apply"),Dock=DockStyle.Bottom,Height=32,DialogResult=DialogResult.OK};
            edit.Controls.AddRange(new Control[]{field,reset,label,apply});
            if(edit.ShowDialog(form)!=DialogResult.OK)return;
            double value=0;
            if(!reset.Checked&&(!double.TryParse(field.Text.Replace(',','.'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)||value<0||!TagProcessing.Finite(value))){
                MessageBox.Show(form,T("Нужно число от нуля","Enter a non-negative number"));return;
            }
            foreach(var tag in selected)tag.SetBand(reset.Checked?tag.Planned:value);
            grid.Invalidate();
        };
        grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        search.TextChanged+=(_,_)=>Filter();
        failed.CheckedChanged+=(_,_)=>Filter();
        refresh.Click+=(_,_)=>{rows=tags.Select(t=>(tag:t,data:t.Snapshot())).ToArray();Filter();};
        form.Controls.Add(grid); form.Controls.Add(bar); form.Controls.Add(hint);
        using var auto=new Timer{Interval=2000};
        auto.Tick+=(_,_)=>{if(!form.ContainsFocus||grid.SelectedRows.Count>1)return;
            rows=tags.Select(t=>(tag:t,data:t.Snapshot())).ToArray();Filter();};
        auto.Start();
        Filter(); form.ShowDialog(owner);
    }
}
