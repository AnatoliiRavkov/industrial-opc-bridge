using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed class UaSessionHistoryForm : Form
{
    private readonly Func<XElement,Task<XElement>> call;
    private readonly DataGridView grid = new() { Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,RowHeadersVisible=false,BackgroundColor=SystemColors.Window,SelectionMode=DataGridViewSelectionMode.FullRowSelect };
    private readonly TextBox filter = new() { Width=245 };
    private readonly Button refresh = new() { AutoSize=true,Text=T("Обновить","Refresh") };
    private readonly Label count = new() { AutoSize=true,Margin=new Padding(10,7,0,0) };
    private XElement log;

    internal UaSessionHistoryForm(Func<XElement,Task<XElement>> call)
    {
        this.call = call;
        Text=T("Журнал подключений OPC UA · последние 500 событий","OPC UA connection history · last 500 events");
        Font=SystemFonts.MessageBoxFont;
        Padding=new Padding(8);
        StartPosition=FormStartPosition.CenterParent;
        ClientSize=new Size(1120,480);
        MinimumSize=new Size(680,300);
        var bar = new FlowLayoutPanel { Dock=DockStyle.Top,Height=36 };
        bar.Controls.AddRange(new Control[] { refresh,new Label { Text=T("Поиск","Search"),AutoSize=true,Margin=new Padding(12,7,0,0) },filter,count });
        grid.Name = "SessionHistory";
        Controls.Add(grid);
        Controls.Add(bar);
        var headers = T("Время|Событие|IP клиента|Пользователь|Сеанс|Запросы|Ошибки|Read|Write|Publish|Оператор|ID сеанса",
            "Time|Event|Client IP|User|Session|Requests|Errors|Read|Write|Publish|Operator|Session ID").Split('|');
        int[] widths = { 155,175,120,120,135,80,80,75,75,75,165,200 };
        for (int i=0;i<headers.Length;i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=headers[i],Width=widths[i],SortMode=DataGridViewColumnSortMode.NotSortable });
        refresh.Click += async (_,_) => await Reload();
        Shown += async (_,_) => await Reload();
        filter.TextChanged += (_,_) => Fill();
    }

    internal async Task Reload()
    {
        refresh.Enabled = false;
        try
        {
            var result = await call(new XElement("sessionLog"));
            if (IsDisposed) return;
            if (result.Name != "sessionLog") throw new InvalidOperationException(result.Value);
            log = result;
            Fill();
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            log = null;
            grid.Rows.Clear();
            count.Text = T("Ошибка чтения","Read failed");
            MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally { if (!IsDisposed) refresh.Enabled = true; }
    }

    private void Fill()
    {
        if (log == null) return;
        grid.Rows.Clear();
        foreach (var item in log.Elements("event"))
        {
            string Field(string field) => (string)item.Attribute(field) ?? "";
            if (!DateTime.TryParse(Field("utc"),out var time)) continue;
            var reason = Field("reason");
            var label = reason switch
            {
                "denied" => T("Отказ активации","Activation rejected"),
                "limit" => T("Лимит сеансов","Session limit"),
                "connect" => T("Вход","Connected"),
                "reactivate" => T("Повторная активация","Reactivated"),
                "client" => T("Закрыто клиентом","Closed by client"),
                "operator" => T("Отключено оператором","Operator disconnect"),
                "timeout" => T("Тайм-аут","Timed out"),
                "stop" => T("Остановка сервера","Server stopped"),
                _ => T("Причина неизвестна","Unknown closure")
            };
            var values = new[] { time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),label,Field("ip"),Field("user"),Field("name"),
                Field("requests"),Field("errors"),Field("reads"),Field("writes"),Field("publish"),Field("operator"),Field("id") };
            if (!values.Any(s => s.IndexOf(filter.Text,StringComparison.OrdinalIgnoreCase)>=0)) continue;
            var row = grid.Rows[grid.Rows.Add(values)];
            row.DefaultCellStyle.BackColor = reason switch
            {
                "connect" or "reactivate" => Color.Honeydew, "timeout" or "limit" or "denied" => Color.MistyRose,
                "operator" or "closed" => Color.LemonChiffon, _ => SystemColors.Window
            };
        }
        count.Text = $"{grid.RowCount} / {log.Elements("event").Count()}";
    }
}
