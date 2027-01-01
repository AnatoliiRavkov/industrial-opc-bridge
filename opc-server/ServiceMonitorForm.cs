using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed partial class ServiceMonitorForm : Form
{
    private readonly Timer timer = new() { Interval = 2000 };
    private readonly DataGridView devices = Grid(), tags = Grid();
    private readonly Label status = new() { Dock = DockStyle.Top, Height = 32, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label position = new() { Width = 80, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Button prev = new() { Text = "◀", Width = 36 }, next = new() { Text = "▶", Width = 36 };
    private readonly Button apply = new() { Text = T("Применить открытый проект…","Apply open project…"), AutoSize = true };
    private readonly FlowLayoutPanel routes = new() { AutoSize = true, WrapContents = false };
    private string revision;
    private bool supportsAccounts;
    private bool supportsLimit;
    private int index, page;
    private bool busy, changing;

    internal ServiceMonitorForm(Func<GatewayProject> capture)
    {
        Text = T("Монитор службы Windows", "Windows service monitor");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1080,620);
        MinimumSize = new Size(840,440);
        Padding = new Padding(8);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = 550, SplitterDistance = 210 };
        split.Panel1.Controls.Add(devices);
        split.Panel2.Controls.Add(tags);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false };
        bar.Controls.AddRange(new Control[] { routes, prev, position, next });
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Enabled = false };
        var compare = new Button { AutoSize = true, Text = T("Сравнить с редактором…","Compare with editor…") };
        var history = new Button { AutoSize = true, Text = T("Копии и журнал действий…","Backups and activity…") };
        var writes = new Button { AutoSize = true, Text = T("Журнал тегов…","Tag log…") };
        writes.Click += async (_,_) => await Inspect(() =>
        {
            WriteLogForm.Open(this,() => ServicePipe.Call(new XElement("writes")));
            return Task.CompletedTask;
        });
        clientsButton.Click += async (_,_) => await Inspect(() =>
        {
            using var dialog = new UaClientsForm(request => Task.Run(() => ServicePipe.Call(request)));
            dialog.ShowDialog(this);
            return Task.CompletedTask;
        });
        actions.Controls.AddRange(new Control[] { clientsButton,compare, history, writes, apply });
        writesButton = writes;
        compare.Click += async (_,_) => await Inspect(() => CompareProject(this, capture(), null));
        history.Click += async (_,_) => await Inspect(BrowseHistory);
        split.Panel2.Controls.Add(bar);
        Controls.Add(split);
        Controls.Add(actions);
        projectActions = actions;
        historyButton = history;
        compareButton = compare;
        Controls.Add(status);
        Columns(devices, "name driver state reads writes errors ms cycleMs goodRate late route mode switches detail",
            T("Устройство|Драйвер|Связь|Чтения|Записи|Ошибки|мс|Цикл, мс|Good/с|Поздно/всего|Канал|Приоритет|Смены|Диагностика",
              "Device|Driver|State|Reads|Writes|Errors|ms|Cycle ms|Good/s|Late/total|Channel|Preference|Switches|Diagnostics"));
        devices.Columns["late"].MinimumWidth = 100;
        Columns(tags, "name type value quality time", T("Тег|Тип|Значение|Качество|Обновлено", "Tag|Type|Value|Quality|Updated"));
        tags.Columns["time"].Width = 172;
        tags.Columns["time"].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        foreach (var mode in new[] { "Auto", "Primary", "Backup" })
        {
            var button = new Button { AutoSize = true, Text = T(mode == "Auto" ? "Авто" : mode == "Primary" ? "Основной" : "Резервный", mode) };
            routes.Controls.Add(button);
            button.Click += async (_, _) => await UpdateView(new XElement("route", new XAttribute("revision",revision),
                new XAttribute("device",index), new XAttribute("mode",mode)));
        }
        devices.CurrentCellChanged += async (_, _) =>
        {
            if (changing || busy || devices.CurrentRow == null || index == devices.CurrentRow.Index) return;
            index = devices.CurrentRow.Index;
            page = 0;
            await UpdateView();
        };
        prev.Click += async (_, _) => { page--; await UpdateView(); };
        next.Click += async (_, _) => { page++; await UpdateView(); };
        apply.Click += async (_, _) =>
        {
            timer.Stop();
            try
            {
                var project = capture();
                if (project.UaSessionLimit > 0 && !supportsLimit)
                    throw new InvalidOperationException(T("Для ограничения сеансов обновите службу до 0.1.89 или новее.",
                        "Update the service to 0.1.89 or later to enforce the session limit."));
                if ((project.RequireUaLogin || project.UaUsers?.Length > 0) && !supportsAccounts)
                    throw new InvalidOperationException(T("Сначала обновите службу до версии с поддержкой пользователей OPC UA.",
                        "Update the Windows service to a version supporting OPC UA users first."));
                var message = T("Заменить проект службы? Сервер OPC UA перезапустится, соединения клиентов прервутся.",
                    "Replace the service project? OPC UA will restart and disconnect clients.");
                if (MessageBox.Show(this, message + "\n\n" + project.EndpointUrl() + "\n" + T("Устройств — ","Devices — ") + project.Devices.Length,
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    await UpdateView(new XElement("apply", new XAttribute("revision",revision), ProjectFiles.Snapshot(project)));
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
            finally { if (!IsDisposed) timer.Start(); }
        };
        Shown += async (_, _) => await UpdateView();
        timer.Tick += async (_, _) => await UpdateView();
        FormClosing += (_, e) => e.Cancel = changing && e.CloseReason == CloseReason.UserClosing;
        FormClosed += (_, _) => timer.Dispose();
    }

    private async Task UpdateView(XElement command = null)
    {
        if (busy || IsDisposed) return;
        timer.Stop();
        busy = true;
        changing = command != null;
        projectActions.Enabled = routes.Enabled = apply.Enabled = prev.Enabled = next.Enabled = false;
        bool confirmed = false;
        try
        {
            if (command != null)
            {
                status.Text = T("Выполняется команда…", "Processing command…");
                var result = await Task.Run(() => ServicePipe.Call(command));
                if (result.Name != "ok") throw new InvalidOperationException(result.Value);
                confirmed = true;
            }
            var request = new XElement("read",new XAttribute("device",index),new XAttribute("page",page));
            var view = await Task.Run(() => ServicePipe.Call(request));
            if (IsDisposed) return;
            if (view.Name != "status") throw new InvalidOperationException(view.Value);
            revision = (string)view.Attribute("revision");
            supportsAccounts = (bool?)view.Attribute("uaAccounts") == true;
            supportsLimit = (bool?)view.Attribute("sessionLimit") == true;
            index = (int?)view.Attribute("device") ?? 0;
            page = (int?)view.Attribute("page") ?? 0;
            var count = (int?)view.Attribute("pages") ?? 0;
            Fill(devices, view.Elements("device").ToArray());
            Fill(tags, view.Elements("tag").ToArray());
            if (devices.RowCount > 0 && devices.CurrentRow?.Index != index)
                devices.CurrentCell = devices[0,index];
            routes.Enabled = devices.RowCount > 0 && !string.IsNullOrEmpty(devices["mode",index].Value as string);
            apply.Enabled = true;
            projectActions.Enabled = true;
            historyButton.Enabled = compareButton.Enabled = (bool?)view.Attribute("history") == true;
            writesButton.Enabled = (bool?)view.Attribute("writes") == true;
            clientsButton.Enabled = (bool?)view.Attribute("clients") == true;
            prev.Enabled = page > 0;
            next.Enabled = page + 1 < count;
            position.Text = count == 0 ? "" : $"{page + 1} / {count}";
            status.ForeColor = count == 0 ? Color.Firebrick : Color.DarkGreen;
            status.Text = $"{view.Attribute("endpoint").Value}   ·   {DateTime.Now:T}";
            if (command?.Name == "apply" || command?.Name == "restore") MessageBox.Show(this,T("Проект применён и сохранён.", "Project applied and saved."),Text);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            devices.Rows.Clear();
            tags.Rows.Clear();
            position.Text = "";
            status.ForeColor = Color.Firebrick;
            status.Text = T("Проверьте службу и её версию. ", "Check service status and version. ") + ex.Message;
            if (command != null) MessageBox.Show(this, (confirmed ? T("Команда принята. ", "Command accepted. ") :
                T("Нет подтверждения. Проверьте состояние службы. ", "No confirmation. Check service state. ")) + ex.Message, Text);
        }
        finally
        {
            changing = busy = false;
            if (!IsDisposed) timer.Start();
        }
    }

    private static DataGridView Grid() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false, BackgroundColor = SystemColors.Window
    };

    private static void Columns(DataGridView grid, string keys, string labels)
    {
        int i = 0;
        var captions = labels.Split('|');
        foreach (var key in keys.Split(' '))
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = key, HeaderText = captions[i++], MinimumWidth = 55,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = key == "detail" || key == "name" ? 190 : 90,
                SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    private static void Fill(DataGridView grid, XElement[] rows)
    {
        if (grid.RowCount != rows.Length) grid.RowCount = rows.Length;
        for (int i = 0; i < rows.Length; i++)
            foreach (DataGridViewColumn column in grid.Columns)
            {
                var cell = grid[column.Index,i];
                string text = (string)rows[i].Attribute(column.Name);
                if (!Equals(cell.Value,text)) cell.Value = text;
            }
    }
}
