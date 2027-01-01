using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed class UaClientsForm : Form
{
    private readonly Func<XElement,Task<XElement>> call;
    private readonly DataGridView sessions = Grid(), subscriptions = Grid();
    private readonly Label status = new() { Dock=DockStyle.Bottom,Height=28,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true };
    private readonly Button refresh = new() { AutoSize=true,Text=T("Обновить","Refresh") };
    private readonly Button close = new() { AutoSize=true,Text=T("Отключить сеанс…","Disconnect session…"),Enabled=false };
    private readonly Button history = new() { AutoSize=true,Text=T("Журнал подключений…","Connection history…"),Enabled=false };
    private readonly Label stats = new() { Name="Statistics",Dock=DockStyle.Top,Height=28,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true };
    private readonly Timer timer = new() { Interval=3000 };
    private readonly CheckBox auto = new() { AutoSize=true,Checked=true,Text=T("Каждые 3 с","Every 3 s"),Margin=new Padding(10,7,10,0) };
    private bool busy, disconnecting;
    private XElement Selected => sessions.CurrentRow?.Tag as XElement;

    internal UaClientsForm(Func<XElement,Task<XElement>> call)
    {
        this.call = call;
        Text = T("Клиенты OPC UA","OPC UA clients");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1120,560);
        MinimumSize = new Size(730,400);
        Padding = new Padding(8);
        sessions.Name = "Sessions";
        subscriptions.Name = "Subscriptions";
        var split = new SplitContainer { Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Height=480,SplitterDistance=265 };
        split.Panel1.Controls.Add(sessions);
        split.Panel2.Controls.Add(subscriptions);
        split.Panel2.Controls.Add(new Label { Dock=DockStyle.Top,Height=28,TextAlign=ContentAlignment.MiddleLeft,
            Text=T("Подписки выбранного сеанса","Subscriptions of the selected session") });
        split.Panel2.Controls.Add(stats);
        var bar = new FlowLayoutPanel { Dock=DockStyle.Top,Height=38,WrapContents=false };
        bar.Controls.AddRange(new Control[] { refresh,auto,history,close });
        history.Click += async (_,_) =>
        {
            if (busy) return;
            timer.Stop();
            using (var dialog = new UaSessionHistoryForm(call)) dialog.ShowDialog(this);
            await Reload();
        };
        Controls.Add(split);
        Controls.Add(status);
        Controls.Add(bar);
        Columns(sessions,T("IP клиента|Пользователь|Приложение|Сеанс|Подписки|Элементы|Защита|Последний контакт|Подключён|ID сеанса",
            "Client IP|User|Application|Session|Subscriptions|Items|Security|Last contact|Connected|Session ID"),
            120,110,156,140,90,84,126,153,153,220);
        Columns(subscriptions,T("ID подписки|Публикация|Интервал, мс|Элементы|Приоритет",
            "Subscription ID|Publishing|Interval, ms|Items|Priority"),140,145,145,120,110);
        subscriptions.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        sessions.CurrentCellChanged += (_,_) => { if (!busy) Details(); };
        refresh.Click += async (_,_) => await Reload();
        timer.Tick += async (_,_) => await Reload();
        auto.CheckedChanged += (_,_) => timer.Enabled = auto.Checked && !busy;
        close.Click += async (_,_) => await Disconnect();
        Shown += async (_,_) => await RefreshClients();
        FormClosing += (_,e) => e.Cancel = disconnecting && e.CloseReason == CloseReason.UserClosing;
    }

    internal Task RefreshClients() => Reload();

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer?.Dispose();
        base.Dispose(disposing);
    }

    private static DataGridView Grid() => new()
    {
        Dock=DockStyle.Fill,BackgroundColor=SystemColors.Window,ReadOnly=true,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect
    };

    private static void Columns(DataGridView table,string labels,params int[] widths)
    {
        int index = 0;
        foreach (var label in labels.Split('|'))
            table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=label,Width=widths[index++],
                MinimumWidth=65,SortMode=DataGridViewColumnSortMode.NotSortable });
    }

    private static string Time(XElement session,string key) =>
        ((DateTime)session.Attribute(key)).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private void Details()
    {
        subscriptions.Rows.Clear();
        close.Enabled = Selected != null && !busy;
        stats.Text = "";
        if (Selected == null) return;
        string Value(string name) => (string)Selected.Attribute(name) ?? "—";
        if (Selected.Attribute("requests") != null)
        {
            stats.ForeColor = Value("errors") == "0" ? SystemColors.ControlText : Color.Firebrick;
            stats.Text = T("Запросы сеанса","Session requests") + $"  {Value("requests")}    ·    Read  {Value("reads")}    ·    Write  {Value("writes")}    ·    Publish  {Value("publish")}    ·    " +
                T("Ошибки","Errors") + "  " + Value("errors");
        }
        foreach (var sub in Selected.Elements("subscription"))
            subscriptions.Rows.Add((string)sub.Attribute("id"),(bool)sub.Attribute("enabled") ? T("Вкл.","On") : T("Выкл.","Off"),
                (double)sub.Attribute("ms"),(string)sub.Attribute("items"),(string)sub.Attribute("priority"));
    }

    private async Task Disconnect()
    {
        var item = Selected;
        if (busy || item == null) return;
        timer.Stop();
        var prompt = T("Закрыть сеанс и удалить его подписки? Клиент может подключиться снова.",
            "Close this session and delete its subscriptions? The client may reconnect.") +
            $"\n\n{item.Attribute("ip").Value}   ·   {item.Attribute("user").Value}\n{item.Attribute("app").Value}   ·   {item.Attribute("name").Value}\nID {item.Attribute("id").Value}";
        if (MessageBox.Show(this,prompt,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            await Reload(item);
        else if (!IsDisposed) timer.Enabled = auto.Checked;
    }

    private async Task Reload(XElement target = null)
    {
        if (busy || IsDisposed) return;
        busy = true;
        disconnecting = target != null;
        timer.Stop();
        refresh.Enabled = close.Enabled = history.Enabled = false;
        bool closed = false;
        try
        {
            if (target != null)
            {
                status.Text = T("Отключение…","Disconnecting…");
                var reply = await call(new XElement("disconnect",new XAttribute(target.Attribute("key"))));
                if (reply.Name != "ok") throw new InvalidOperationException(reply.Value);
                closed = true;
            }
            var view = await call(new XElement("clients"));
            if (IsDisposed) return;
            if (view.Name != "clients") throw new InvalidOperationException(view.Value);
            var key = (string)Selected?.Attribute("key");
            int oldScroll = sessions.FirstDisplayedScrollingRowIndex;
            var rows = view.Elements("client").ToArray();
            if (sessions.RowCount != rows.Length) sessions.RowCount = rows.Length;
            int selection = -1;
            for (int i=0;i<rows.Length;i++)
            {
                var item = rows[i];
                if (key == (string)item.Attribute("key")) selection = i;
                var subs = item.Elements("subscription").ToArray();
                string Field(string field) => (string)item.Attribute(field) is string s && s.Length > 0 ? s : "—";
                var row = sessions.Rows[i];
                row.Tag = item;
                row.SetValues(Field("ip"),Field("user"),Field("app"),Field("name"),subs.Length,subs.Sum(s => (long)s.Attribute("items")),
                    Field("security"),Time(item,"last"),Time(item,"connected"),Field("id"));
            }
            if (rows.Length > 0)
            {
                if (selection < 0 && key != null) sessions.CurrentCell = null;
                else if (selection >= 0 && sessions.CurrentRow?.Index != selection) sessions.CurrentCell = sessions[0,selection];
                else if (key == null && sessions.CurrentCell == null && !closed) sessions.CurrentCell = sessions[0,0];
                if (oldScroll >= 0 && oldScroll < rows.Length) sessions.FirstDisplayedScrollingRowIndex = oldScroll;
            }
            history.Enabled = (bool?)view.Attribute("journal") == true;
            int limit = (int?)view.Attribute("limit") ?? 0;
            string usage = limit > 0 ? $"{rows.Length} / {limit}" : rows.Length.ToString();
            status.ForeColor = limit > 0 && rows.Length >= limit ? Color.DarkOrange : Color.DarkGreen;
            var count = view.Descendants("subscription").Count();
            status.Text = (closed ? T("Сеанс закрыт. ","Session closed. ") : "") +
                T($"Сеансов — {usage}   ·   Подписок — {count}   ·   {DateTime.Now:T}",
                  $"Sessions — {usage}   ·   Subscriptions — {count}   ·   {DateTime.Now:T}");
            if (view.Attribute("logError") is XAttribute error)
            {
                status.ForeColor = Color.Firebrick;
                status.Text += T("   ·   Ошибка журнала — ","   ·   Log error — ") + error.Value;
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            sessions.Rows.Clear();
            status.ForeColor = Color.Firebrick;
            status.Text = (closed ? T("Сеанс закрыт. ","Session closed. ") : "") + ex.Message;
            if (target != null) MessageBox.Show(this,status.Text,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally
        {
            busy = disconnecting = false;
            if (!IsDisposed)
            {
                refresh.Enabled = true;
                Details();
                timer.Enabled = auto.Checked;
            }
        }
    }
}
