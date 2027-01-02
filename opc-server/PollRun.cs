using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed class PollRun
{
    internal readonly string Group,Range,Reason;
    internal readonly int Period,Gap,Bytes,TagCount;
    internal volatile int Requested;
    internal readonly bool Editable;
    internal long Batches,Singles,Starts,Interval=-1;
    private long previous=-1;
    internal volatile bool Fallback;

    internal PollRun(DeviceConfiguration device,PollBlock block,int period)
    {
        var tag=block.Tags.Length==0 ? null : device.Tags[block.Tags[0]];
        Group=tag?.ScanGroup??"";
        Editable=tag!=null && TagProcessing.Timed(device,tag);
        Requested=period;
        TagCount=block.Tags.Length;
        Period=period;
        Gap=block.ExtraAddresses;
        var used=block.Quantity-Gap;
        var s7=device.Mode=="S7";
        var mb=Drivers.IsModbus(device.Mode);
        Bytes=s7 ? used : !mb ? -1 : block.Function<=2 ? (used+7)/8 : used*2;
        var area=s7 && tag!=null ? (tag.S7Area==S7Area.DB ? "DB"+tag.DataBlock : tag.S7Area.ToString()) :
            mb ? "FC"+block.Function : device.Mode;
        Range=s7 || mb ? $"{area} [{block.Start}…{block.Start+block.Quantity-1}]" : tag?.Name ?? area;
        Reason=block.SplitReason+(block.ReadSeparately ? T(" · одиночное"," · single") : "");
    }

    internal void Start(long time)
    {
        if(previous>=0) Interlocked.Exchange(ref Interval,time-previous);
        previous=time;
        Interlocked.Increment(ref Starts);
    }

    internal static void Show(Form owner,string device,DeviceDiagnostics diagnostics)
    {
        using var form=new Form {Text=device+" · "+T("План и чтения","Plan and reads"),Width=1010,Height=480,
            StartPosition=FormStartPosition.CenterParent,Font=owner.Font,Icon=owner.Icon};
        var table=new DataGridView {Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells};
        foreach(var title in T("Группа|Диапазон|План, мс|Задано, мс|Факт, мс|Полезно, Б|Пропуски|Циклы|Блоком|По одному|Причина",
            "Group|Range|Plan ms|Target ms|Actual ms|Useful B|Gaps|Cycles|Block calls|Single calls|Reason").Split('|'))
            table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=title,SortMode=DataGridViewColumnSortMode.NotSortable});
        var refresh=new Button {Dock=DockStyle.Top,Height=32,Text=T("Обновить снимок · вызовы включают повторы","Refresh snapshot · calls include retries")};
        var bar=new FlowLayoutPanel {Dock=DockStyle.Top,AutoSize=true};
        var period=new NumericUpDown {Minimum=10,Maximum=3600000,Width=92};
        var apply=new Button {AutoSize=true,Text=T("Применить","Apply")};
        var reset=new Button {AutoSize=true,Text=T("По проекту","Reset")};
        bar.Controls.AddRange(new Control[]{new Label {AutoSize=true,Text=T("Вся группа с этим плановым периодом до остановки сервера, мс","Whole group with this planned period until server stops, ms")},period,apply,reset});
        table.MultiSelect=false;
        table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        PollRun Selected()=>table.CurrentRow?.Tag as PollRun;
        void SelectGroup()
        {
            var item=Selected();
            apply.Enabled=reset.Enabled=period.Enabled=item?.Editable==true;
            if(item!=null)period.Value=Math.Min(period.Maximum,Math.Max(period.Minimum,item.Requested));
        }
        table.SelectionChanged+=(_,_)=>SelectGroup();
        var connection=new FlowLayoutPanel {Dock=DockStyle.Top,AutoSize=true};
        var current=diagnostics.CurrentRecovery;
        var retries=new NumericUpDown {Maximum=5,Width=52,Value=current.Retries,Enabled=!diagnostics.SubscriptionOnly};
        var delay=new NumericUpDown {Maximum=60000,Width=80,Value=current.Delay,Increment=100};
        var save=new Button {AutoSize=true,Text=T("Применить к устройству","Apply to device")};
        var restore=new Button {AutoSize=true,Text=T("По проекту","Reset")};
        var feedback=new Label {AutoSize=true};
        connection.Controls.AddRange(new Control[]{
            new Label {AutoSize=true,Text=T("Повторы чтения","Read retries")},retries,
            new Label {AutoSize=true,Text=T("Пауза переподключения, мс","Reconnect delay, ms")},delay,save,restore,feedback});
        void SetRecovery(int count,int pause)
        {
            if(!diagnostics.ChangeRecovery(count,pause)){
                MessageBox.Show(form,T("Устройство недоступно","Device unavailable"));return;
            }
            retries.Value=count;
            delay.Value=pause;
            feedback.Text=T("До остановки сервера","Until server stops");
        }
        retries.ValueChanged+=(_,_)=>feedback.Text="";
        delay.ValueChanged+=(_,_)=>feedback.Text="";
        save.Click+=(_,_)=>SetRecovery((int)retries.Value,(int)delay.Value);
        restore.Click+=(_,_)=>SetRecovery(diagnostics.PlannedRecovery.Retries,diagnostics.PlannedRecovery.Delay);
        var s7Info=new Label {Dock=DockStyle.Bottom,Height=44,Visible=false};
        void Fill()
        {
            var payload=diagnostics.S7Payload();
            if(payload.capacity>0)
            {
                var plan=diagnostics.Plan;
                var count=plan.Sum(x=>x.TagCount);
                var calls=plan.Sum(x=>x.Fallback?x.TagCount:1);
                var fill=(double)payload.requested/payload.capacity;
                s7Info.Visible=true;
                s7Info.Text=T(
                    $"Последний PDU {payload.pdu} Б · данные до {payload.pdu-18} Б · с запуска запрошено {payload.requested}/{payload.capacity} Б ({fill:P1}) · дополнительных частей {payload.extra}\nПолный проход плана без повторов и дробления: {count} тегов за {calls} вызовов чтения.",
                    $"Last PDU {payload.pdu} B · data up to {payload.pdu-18} B · requested since start {payload.requested}/{payload.capacity} B ({fill:P1}) · extra chunks {payload.extra}\nFull plan without retries or splitting: {count} tags in {calls} read calls.");
            }
            var selected=Selected();
            table.Rows.Clear();
            var groups=diagnostics.Plan.GroupBy(x=>(Key:x.Group.ToUpperInvariant(),x.Period,x.Editable),x=>x);
            foreach(var g in groups)
            {
                int row=table.Rows.Add(g.First().Group==""?"—":g.First().Group,T("Блоков ","Blocks ")+g.Count(),g.Key.Period,g.First().Requested,null,
                    g.Any(x=>x.Bytes<0)?null:(object)g.Sum(x=>x.Bytes),g.Sum(x=>x.Gap));
                table.Rows[row].Tag=g.First();
                table.Rows[row].DefaultCellStyle.BackColor=System.Drawing.Color.AliceBlue;
                foreach(var r in g)
                {
                    var interval=Interlocked.Read(ref r.Interval);
                    int child=table.Rows.Add("",r.Range,r.Period,r.Requested,interval<0?null:(object)interval,r.Bytes<0?null:(object)r.Bytes,r.Gap,
                        Interlocked.Read(ref r.Starts),Interlocked.Read(ref r.Batches),Interlocked.Read(ref r.Singles),
                        r.Reason+(r.Fallback?T(" · ошибка блока → по одному"," · block rejected → single"):""));
                    table.Rows[child].Tag=r;
                    if(r.Fallback || (payload.pdu>18 && r.Bytes>payload.pdu-18) || interval>r.Requested*1.5){
                        table.Rows[child].DefaultCellStyle.BackColor=System.Drawing.Color.LemonChiffon;
                        table.Rows[child].Cells[1].ToolTipText=r.Fallback?T("Переход к отдельным чтениям","Single reads"):
                            payload.pdu>18 && r.Bytes>payload.pdu-18 ? T("Данные превышают один PDU","Data exceeds one PDU"):
                            T("Последний интервал более 150% задания","Last interval exceeds 150% of target");
                    }
                }
            }
            if(selected!=null)
                foreach(DataGridViewRow line in table.Rows)
                    if(line.Tag==selected){table.CurrentCell=line.Cells[0];break;}
            if(table.Rows.Count==0)table.Rows.Add("—",T("Нет циклических чтений","No polling blocks"));
            SelectGroup();
        }
        void Change(int? ms)
        {
            var item=Selected();
            if(item==null)return;
            if(!diagnostics.SetPeriod(item,ms))MessageBox.Show(form,T("Группа недоступна","Group unavailable"));
            Fill();
        }
        var slow=new Button{AutoSize=true,Text=T("Период ×2","Period ×2")};
        slow.Click+=(_,_)=>{
            var run=Selected();
            if(run?.Editable==true) Change(Math.Min(3600000,run.Requested*2));
        };
        bar.Controls.Add(slow);
        apply.Click+=(_,_)=>Change((int)period.Value);
        reset.Click+=(_,_)=>Change(null);
        form.Controls.Add(table);form.Controls.Add(s7Info);form.Controls.Add(connection);form.Controls.Add(bar);
        refresh.Click+=(_,_)=>Fill();
        form.Controls.Add(refresh);
        Fill();form.ShowDialog(owner);
    }
}
