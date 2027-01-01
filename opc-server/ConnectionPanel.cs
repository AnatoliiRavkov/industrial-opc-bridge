using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class ConnectionPanel : UserControl
{
    private static string T(string ru,string en)=>UiLanguage.T(ru,en);
    private readonly Label summary=new() { Dock=DockStyle.Top,Height=72,Padding=new Padding(6),ForeColor=Color.MidnightBlue };
    private readonly TextBox tips=new() { Dock=DockStyle.Bottom,Height=58,ReadOnly=true,Multiline=true,
        ScrollBars=ScrollBars.Vertical,BackColor=Color.AliceBlue,ForeColor=Color.MidnightBlue };
    private readonly LatencyPlot plot=new() { Dock=DockStyle.Fill };
    private readonly DataGridView log=new() { Dock=DockStyle.Fill,ReadOnly=true,MultiSelect=false,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor=Color.White,ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText };
    private readonly TabPage journal=new();
    private readonly TabControl tabs=new() { Dock=DockStyle.Fill };
    private ConnectionHistory selected;
    private ConnectionHistory.View view;
    private bool logDirty;

    internal ConnectionPanel()
    {
        var graph=new TabPage(T("Время ответа","Response time"));
        graph.Controls.Add(plot);
        journal.Controls.Add(log);
        tabs.TabPages.AddRange(new[]{graph,journal});
        tabs.SelectedIndexChanged+=(_,_)=>UpdateLog();
        Controls.AddRange(new Control[]{tabs,tips,summary});
        void Column(string title,int width)
        {
            var i=log.Columns.Add("c"+log.Columns.Count,title);
            log.Columns[i].Width=width;
            log.Columns[i].SortMode=DataGridViewColumnSortMode.NotSortable;
        }
        Column(T("Канал","Channel"),97);
        Column(T("Событие","Event"),128);
        Column(T("Начало","Start"),167);
        Column(T("Восстановление","Recovery"),167);
        Column(T("Длительность","Duration"),112);
        Column(T("Сбоев","Failures"),70);
        Column(T("Первая ошибка","First error"),370);
        ShowDevice("",null);
    }

    internal void ShowDevice(string name,ConnectionHistory history)
    {
        if (history==null)
        {
            selected=null;
            view=null;
            summary.Text=T("Запустите сервер и выберите устройство.","Start the server and select a device.");
            tips.Clear();
            plot.Set(Array.Empty<ConnectionHistory.Attempt>());
            journal.Text=T("Журнал связи","Connection log");
            log.Rows.Clear();
            return;
        }
        if (selected==history && view.Revision==history.Revision) { UpdateLog(); return; }
        var next=history.Snapshot();
        logDirty=logDirty || selected!=history || view.LogRevision!=next.LogRevision;
        selected=history;
        view=next;
        var replies=view.Completed-view.Unanswered-view.Other;
        string ratio=view.Completed==0 ? "—" : $"{100.0*replies/view.Completed:0.##}%";
        string Ms(double? n)=>n?.ToString("0.##") ?? "—";
        var stopped=view.Stopped.HasValue ? T(" · остановлен"," · stopped") : "";
        summary.Text=$"{name}{stopped}    ·    "+T(
            $"Ответы {replies}/{view.Completed} ({ratio})    Без ответа {view.Unanswered}    Ошибки устройства {view.Rejected}    Прочие {view.Other}",
            $"Replies {replies}/{view.Completed} ({ratio})    No reply {view.Unanswered}    Device errors {view.Rejected}    Other {view.Other}")+
            Environment.NewLine+T($"Последние операции ({view.Samples.Length}), ответы в мс",$"Recent operations ({view.Samples.Length}), replies in ms")+
            $"    Min {Ms(view.Min)}    {T("Среднее","Mean")} {Ms(view.Average)}    P95 {Ms(view.P95)}    Max {Ms(view.Max)}"+
            T($"    Просрочено циклов {view.SlowCycles}/{view.Cycles}",$"    Late cycles {view.SlowCycles}/{view.Cycles}");
        summary.Text+=Environment.NewLine+T("Цикл, мс (последний / средний / пик)","Cycle, ms (last / mean / peak)")+
            $"    {Ms(view.LastCycleMs)} / {Ms(view.MeanCycleMs)} / {Ms(view.MaxCycleMs)}    ·    "+
            T("Тегов/с с качеством Good","Good tags/s")+"  "+Ms(view.GoodPerSecond);
        tips.Text=T("Рекомендации. ","Recommendations. ")+view.Advice();
        plot.Set(view.Samples);
        journal.Text=T("Журнал связи","Connection log")+$" ({view.Interruptions.Length})";
        UpdateLog();
    }

    private void UpdateLog()
    {
        if (view==null || tabs.SelectedTab!=journal) return;
        var now=view.Stopped ?? DateTime.UtcNow;
        string Stamp(DateTime t)=>t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        if (logDirty && log.Rows.Count!=view.Interruptions.Length)
        {
            log.Rows.Clear();
            if (view.Interruptions.Length>0) log.Rows.Add(view.Interruptions.Length);
        }
        for (int i=0;i<view.Interruptions.Length;i++)
        {
            var outage=view.Interruptions[i];
            if (!logDirty && outage.Restored.HasValue) continue;
            var row=log.Rows[i];
            var span=(outage.Restored ?? now)-outage.From;
            string duration=(span<TimeSpan.Zero ? TimeSpan.Zero : span).ToString(span.TotalDays>=1 ? @"d\.hh\:mm\:ss\.fff" : @"hh\:mm\:ss\.fff");
            row.SetValues(outage.Subscription ? T("Подписка","Subscription") : T("Обмен","Exchange"),
                outage.Initial ? T("Нет связи со старта","Offline at startup") : T("Потеря связи","Link lost"),
                Stamp(outage.From),outage.Restored.HasValue ? Stamp(outage.Restored.Value) :
                view.Stopped.HasValue ? T("Сервер остановлен","Server stopped") : T("Нет связи","Offline"),
                duration,outage.Failures,outage.Reason);
            row.DefaultCellStyle.BackColor=outage.Restored.HasValue ? Color.Honeydew : Color.MistyRose;
            row.Cells[6].ToolTipText=outage.Reason;
        }
        logDirty=false;
    }

    internal sealed class LatencyPlot : Control
    {
        private ConnectionHistory.Attempt[] samples=Array.Empty<ConnectionHistory.Attempt>();
        private int hover=-1;
        internal LatencyPlot() { DoubleBuffered=true; ResizeRedraw=true; BackColor=Color.White; }
        internal void Set(ConnectionHistory.Attempt[] values) { samples=values; if (hover>=values.Length) hover=-1; Invalidate(); }
        private Rectangle Plot=>new(70,32,Math.Max(1,Width-92),Math.Max(1,Height-63));
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index=Plot.Contains(e.Location) && samples.Length>0 ?
                (int)Math.Round((e.X-Plot.Left)*(samples.Length-1d)/Plot.Width) : -1;
            if (index!=hover) { hover=index; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { hover=-1; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            if (samples.Length==0)
            {
                g.DrawString(T("Нет операций чтения или записи. Уведомления подписки учитываются отдельно.",
                    "No read or write attempts. Subscription notifications are tracked separately."),Font,Brushes.DimGray,10,10);
                return;
            }
            var p=Plot;
            string description=T("По порядку операций  ·  синий — чтение, зелёный — запись, оранжевый — ошибка ответа, красный — без ответа, серый — прочее",
                "By operation  ·  blue read, green write, orange device error, red no reply, gray other");
            if (hover>=0)
            {
                var s=samples[hover];
                string result=s.Result switch {
                    ConnectionHistory.Outcome.Success=>"OK",
                    ConnectionHistory.Outcome.NoResponse=>T("Нет ответа","No reply"),
                    ConnectionHistory.Outcome.ReplyError=>T("Ошибка устройства","Device error"),
                    _=>T("Прочая ошибка","Other error") };
                description=$"{s.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}    "+
                    (s.Write ? T("Запись","Write") : T("Чтение","Read"))+$"    {s.Ms:0.###} {T("мс","ms")}    {result}";
            }
            g.DrawString(description,Font,Brushes.MidnightBlue,6,5);
            double max=Math.Max(0.01,samples.Where(s=>s.Replied).Select(s=>s.Ms).DefaultIfEmpty().Max());
            for (int k=0;k<=4;k++)
            {
                int y=p.Bottom-p.Height*k/4;
                g.DrawLine(Pens.Gainsboro,p.Left,y,p.Right,y);
                g.DrawString((max*k/4).ToString("G4"),Font,Brushes.DimGray,4,y-Font.Height/2);
            }
            Point? prior=null;
            for (int i=0;i<samples.Length;i++)
            {
                var s=samples[i];
                int x=p.Left+i*p.Width/Math.Max(1,samples.Length-1);
                if (i==hover) g.DrawLine(Pens.DimGray,x,p.Top,x,p.Bottom);
                if (!s.Replied)
                {
                    var pen=s.Result==ConnectionHistory.Outcome.NoResponse ? Pens.Red : Pens.Gray;
                    g.DrawLine(pen,x,p.Top,x,p.Bottom);
                    prior=null;
                    continue;
                }
                var pt=new Point(x,p.Bottom-(int)Math.Round(p.Height*s.Ms/max));
                if (prior.HasValue) g.DrawLine(Pens.LightSteelBlue,prior.Value,pt);
                var brush=s.Result==ConnectionHistory.Outcome.ReplyError ? Brushes.DarkOrange :
                    s.Write ? Brushes.SeaGreen : Brushes.RoyalBlue;
                g.FillEllipse(brush,pt.X-2,pt.Y-2,5,5);
                prior=pt;
            }
            g.DrawString(samples[0].Time.ToLocalTime().ToString("HH:mm:ss.fff"),Font,Brushes.Black,p.Left,p.Bottom+7);
            var last=samples[samples.Length-1].Time.ToLocalTime().ToString("HH:mm:ss.fff");
            g.DrawString(last,Font,Brushes.Black,p.Right-g.MeasureString(last,Font).Width,p.Bottom+7);
        }
    }
}
