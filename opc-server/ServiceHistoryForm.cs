using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed partial class ServiceMonitorForm
{
    private readonly FlowLayoutPanel projectActions;
    private readonly Button historyButton, compareButton, writesButton;
    private readonly Button clientsButton = new() { Text=T("Клиенты OPC UA…","OPC UA clients…"),AutoSize=true };

    private async Task Inspect(Func<Task> show)
    {
        timer.Stop();
        projectActions.Enabled = routes.Enabled = prev.Enabled = next.Enabled = false;
        changing = true;
        try { await show(); }
        catch (Exception error) { MessageBox.Show(this,error.Message,Text); }
        finally
        {
            changing = false;
            await UpdateView();
        }
    }

    private static Form Dialog(string title) => new()
    {
        Text = title, Font = SystemFonts.MessageBoxFont, StartPosition = FormStartPosition.CenterParent,
        ClientSize = new Size(940,490), MinimumSize = new Size(680,320), Padding = new Padding(8), ShowInTaskbar = false
    };

    private async Task CompareProject(Form owner, GatewayProject candidate, string id)
    {
        if (candidate != null && (candidate.RequireUaLogin || candidate.UaUsers?.Length > 0) && !supportsAccounts)
            throw new InvalidOperationException(T("Для сравнения обновите службу Windows.","Update the Windows service before comparing."));
        var command = new XElement("compare",new XAttribute("revision",revision));
        if (id == null) command.Value = ProjectFiles.Snapshot(candidate);
        else command.SetAttributeValue("id",id);
        var diff = await Task.Run(() => ServicePipe.Call(command));
        if (diff.Name != "diff") throw new InvalidOperationException(diff.Value);
        int total = (int)diff.Attribute("total");
        if (total == 0)
        {
            MessageBox.Show(owner,T("Проекты совпадают.","Projects match."),Text);
            return;
        }
        using var form = Dialog(T("Сравнение проектов","Compare projects") + $"  ·  {Math.Min(total,1000)} / {total}");
        var grid = Grid();
        Columns(grid,"kind path old new",T("±|Параметр|Служба|","±|Setting|Service|") +
            (id == null ? T("Редактор","Editor") : T("Копия","Backup")));
        grid.Columns["path"].FillWeight = 260;
        grid.Columns["kind"].FillWeight = 15;
        Fill(grid,diff.Elements("change").ToArray());
        foreach (DataGridViewRow row in grid.Rows)
            row.DefaultCellStyle.BackColor = (string)row.Cells[0].Value switch
            {
                "+" => Color.Honeydew, "−" => Color.MistyRose, _ => Color.LemonChiffon
            };
        form.Controls.Add(grid);
        form.ShowDialog(owner);
    }

    private static string LocalTime(XElement item) => ((DateTime)item.Attribute("utc")).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private async Task BrowseHistory()
    {
        var list = await Task.Run(() => ServicePipe.Call(new XElement("history")));
        if (list.Name != "history") throw new InvalidOperationException(list.Value);
        using var form = Dialog(historyButton.Text);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        form.Controls.Add(tabs);
        tabs.TabPages.Add(T("Резервные копии","Backups"));
        tabs.TabPages.Add(T("Журнал действий","Activity log"));
        var backups = Grid();
        var events = Grid();
        Columns(backups,"time bytes id",T("Создана|Байт|Идентификатор","Created|Bytes|ID"));
        backups.Columns["id"].FillWeight = 200;
        Columns(events,"time user action target result copy",T("Время|Оператор|Действие|Объект|Результат|Копия","Time|Operator|Action|Target|Result|Backup"));
        events.Columns["time"].FillWeight = 125;
        foreach (var item in list.Elements("backup"))
            backups.Rows.Add(LocalTime(item),(long)item.Attribute("bytes"),(string)item.Attribute("id"));
        foreach (var item in list.Element("events").Elements("event"))
            events.Rows.Add(LocalTime(item),(string)item.Attribute("user"),Translate((string)item.Attribute("action")),
                (string)item.Attribute("target"),Translate((string)item.Attribute("result")),(string)item.Attribute("copy"));
        tabs.TabPages[1].Controls.Add(events);
        tabs.TabPages[0].Controls.Add(backups);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Enabled = backups.Rows.Count > 0 };
        var compare = new Button { Text = T("Сравнить со службой…","Compare with service…"), AutoSize = true };
        var restore = new Button { Text = T("Восстановить…","Restore…"), AutoSize = true };
        bar.Controls.AddRange(new Control[] { compare, restore });
        tabs.TabPages[0].Controls.Add(bar);
        string Selected() => (string)backups.CurrentRow.Cells["id"].Value;
        form.FormClosing += (_,e) => e.Cancel = !compare.Enabled && backups.Rows.Count > 0 && e.CloseReason == CloseReason.UserClosing;
        compare.Click += async (_,_) =>
        {
            bar.Enabled = false;
            try { await CompareProject(form,null,Selected()); }
            catch (Exception ex) { MessageBox.Show(form,ex.Message,Text); }
            finally { bar.Enabled = true; }
        };
        string selected = null;
        restore.Click += (_,_) =>
        {
            var warning = T("Восстановить проект службы из копии? Текущий проект службы будет сохранён. OPC UA перезапустится и отключит клиентов.",
                "Restore this backup? The current service project will be backed up. OPC UA will restart and disconnect clients.");
            if (MessageBox.Show(form,warning + "\n\n" + backups.CurrentRow.Cells[0].Value + "\n" + Selected(),Text,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            selected = Selected();
            form.Close();
        };
        form.ShowDialog(this);
        if (selected != null) await UpdateView(new XElement("restore",new XAttribute("revision",revision),new XAttribute("id",selected)));
    }

    private static string Translate(string value) => value switch
    {
        "apply" => T("Применение","Apply"), "restore" => T("Восстановление","Restore"), "route" => T("Приоритет","Preference"),
        "Requested" => T("Запрошено",value), "Rejected" => T("Отклонено",value), "Accepted" => T("Принято",value),
        "disconnect" => T("Отключение","Disconnect"), "Disconnected" => T("Отключено",value), "Failed" => T("Ошибка",value),
        "Applied" => T("Применено",value), "Offline" => T("Сервер остановлен",value), "Rolled back" => T("Откат",value), _ => value
    };
}
