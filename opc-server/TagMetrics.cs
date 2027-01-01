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

    internal TagMetrics(TagConfiguration tag) { Name=tag.Name; Table=tag.Table??""; }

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
        using var form=new Form { Text=device+" · "+T("Чтение тегов","Tag reads"),Width=940,Height=500,
            StartPosition=FormStartPosition.CenterParent,Font=owner.Font,Icon=owner.Icon };
        var grid=new DataGridView {Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,RowHeadersVisible=false,VirtualMode=true};
        foreach(var title in T("Таблица|Тег|Последний успех|Чтение, мс|Успешно|Ошибки|Результат",
            "Table|Tag|Last good (local)|Read ms|Good|Errors|Result").Split('|'))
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
                3=>r.data.ms?.ToString("0.###"),4=>r.data.good,5=>r.data.errors,_=>r.data.status
            };
        };
        search.TextChanged+=(_,_)=>Filter();
        failed.CheckedChanged+=(_,_)=>Filter();
        refresh.Click+=(_,_)=>{rows=tags.Select(t=>(tag:t,data:t.Snapshot())).ToArray();Filter();};
        form.Controls.Add(grid); form.Controls.Add(bar); form.Controls.Add(hint);
        Filter(); form.ShowDialog(owner);
    }
}
