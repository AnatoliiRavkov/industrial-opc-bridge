using System;
using System.Drawing;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed class WritePermissionsForm : Form
{
    internal WritePermissionsForm()
    {
        Text = T("Права записи на этом компьютере","Write permissions on this computer");
        StartPosition = FormStartPosition.CenterParent;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(600,440);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        using var identity = WindowsIdentity.GetCurrent();
        bool admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var policy = WritePolicy.Read();
        var mode = new ComboBox { Left=14, Top=46, Width=570, DropDownStyle=ComboBoxStyle.DropDownList, Enabled=admin };
        mode.Items.AddRange(new object[] {
            T("По проекту — прежний режим, без ограничения пользователей","Project settings — legacy access, no user restrictions"),
            T("Операторы Windows и администраторы — OPC UA только чтение","Windows operators and administrators — read-only OPC UA"),
            T("Запретить запись всем, включая администраторов","Block all writes, including administrators")
        });
        var operators = new ListBox { Left=14, Top=146, Width=570, Height=128, HorizontalScrollbar=true };
        foreach (var sid in policy.Operators) operators.Items.Add(new Account(sid));
        var name = new TextBox { Left=14, Top=278, Width=338 };
        var add = new Button { Left=360, Top=276, Width=108, Text=T("Добавить","Add") };
        var remove = new Button { Left=476, Top=276, Width=108, Text=T("Удалить","Remove") };
        var save = new Button { Left=350, Top=396, Width=112, Text=T("Сохранить","Save"), Enabled=admin };
        var cancel = new Button { Left=470, Top=396, Width=114, Text=T("Закрыть","Close"),DialogResult=DialogResult.Cancel };
        var hint = new Label { Left=14, Top=78, Width=570, Height=64 };
        Controls.AddRange(new Control[] { mode,operators,name,add,remove,save,cancel,hint,
            new Label { Left=14,Top=14,Width=570,Text=identity.Name + "  ·  " +
                (admin ? T("Администратор","Administrator") : WritePolicy.Permitted(false) ? T("Запись разрешена","Write allowed") : T("Только чтение","Read only")) },
            new Label { Left=14,Top=314,Width=570,Height=76,Text=admin
                ? T("Для всех проектов и службы на этом компьютере. Ограничения действуют при следующей записи. Чтобы обновить права узлов OPC UA, перезапустите сервер.",
                    "Applies to all projects and the service on this computer. Restrictions apply to the next write. Restart the server to refresh OPC UA node permissions.")
                : T("Для изменения прав запустите Bridge от имени администратора.","Run Bridge as administrator to change permissions.") }
        });
        CancelButton = cancel;
        mode.SelectedIndexChanged += (_,_) =>
        {
            bool restricted = mode.SelectedIndex == (int)WritePolicy.Mode.Operators;
            add.Enabled = remove.Enabled = name.Enabled = admin && restricted;
            operators.Enabled = restricted;
            hint.Text = restricted ? T(@"Остальные пользователи могут только читать теги. Введите имя Windows в формате КОМПЬЮТЕР\пользователь или ДОМЕН\пользователь.",
                @"Other users can only read tags. Enter a Windows account as COMPUTER\user or DOMAIN\user.") :
                mode.SelectedIndex == 0 ? T("Любой пользователь Bridge и анонимные клиенты OPC UA могут записывать значения в пределах разрешений проекта.",
                    "Any Bridge user and anonymous OPC UA clients can write within the project's permissions.") :
                T("Запись тегов отключена в Bridge и для клиентов OPC UA.","Tag writes are disabled in Bridge and for OPC UA clients.");
        };
        mode.SelectedIndex = (int)policy.Access;
        add.Click += (_,_) =>
        {
            try
            {
                var sid = (SecurityIdentifier)new NTAccount(name.Text.Trim()).Translate(typeof(SecurityIdentifier));
                if (!sid.IsAccountSid()) throw new ArgumentException(T("Укажите учётную запись Windows.","Enter a Windows account."));
                if (!operators.Items.Cast<Account>().Any(a => a.Sid == sid.Value)) operators.Items.Add(new Account(sid.Value));
                name.Clear();
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,Text); }
        };
        remove.Click += (_,_) => { if (operators.SelectedIndex >= 0) operators.Items.RemoveAt(operators.SelectedIndex); };
        save.Click += (_,_) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(name.Text) && name.Enabled)
                {
                    MessageBox.Show(this,T("Нажмите «Добавить» или очистите поле имени.","Click Add or clear the account field."),Text);
                    return;
                }
                if (MessageBox.Show(this,T("Применить ко всем проектам и службе?","Apply to all projects and the service?") +
                    "\n\n" + mode.Text,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                new WritePolicy((WritePolicy.Mode)mode.SelectedIndex,operators.Items.Cast<Account>().Select(a => a.Sid).ToArray()).Save();
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,Text); }
        };
    }

    private sealed class Account
    {
        internal readonly string Sid;
        private readonly string label;
        internal Account(string sid)
        {
            Sid = sid;
            try { label = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch (IdentityNotMappedException) { label = sid; }
        }
        public override string ToString() => label;
    }
}

internal static class WriteLogForm
{
    internal static void Open(Form owner, Func<Task<XElement>> load)
    {
        using var form = new Form { Text=T("Журнал тегов · последние 500 записей","Tag log · latest 500 entries"),
            StartPosition=FormStartPosition.CenterParent,Font=SystemFonts.MessageBoxFont,ClientSize=new Size(1020,480),Padding=new Padding(8) };
        var grid = new DataGridView { Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BackgroundColor=SystemColors.Window };
        string[] fields = { "utc","user","device","tag","old","new","result","id" };
        string[] labels = T("Время|Источник|Устройство|Тег|Было|Запрошено|Результат|Операция",
            "Time|Source|Device|Tag|Previous|Requested|Result|Operation").Split('|');
        for (int i=0;i<fields.Length;i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name=fields[i],HeaderText=labels[i],Width=i==0 ? 172 : i==1 ? 150 : 110,
                SortMode=DataGridViewColumnSortMode.NotSortable });
        var refresh = new Button { Text=T("Обновить","Refresh"),Width=110 };
        var filter = new TextBox { Width=280 };
        var bar = new FlowLayoutPanel { Dock=DockStyle.Top,Height=34 };
        var view = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=245 };
        view.Items.AddRange(new object[] { T("Команды записи","Write commands"),T("Изменения с запуска сервера","Changes since server start") });
        view.SelectedIndex = 0;
        bar.Controls.AddRange(new Control[] { view,refresh,new Label { Text=T("Поиск","Search"),AutoSize=true,Padding=new Padding(6,5,0,0) },filter });
        form.Controls.Add(grid);
        form.Controls.Add(bar);
        XElement entries = null;
        void Fill()
        {
            grid.Rows.Clear();
            if (entries == null) return;
            bool changes = view.SelectedIndex == 1;
            grid.Columns["user"].Visible = grid.Columns["result"].Visible = grid.Columns["id"].Visible = !changes;
            grid.Columns["new"].HeaderText = changes ? T("Стало","New") : labels[5];
            foreach (var item in entries.Elements(changes ? "change" : "write"))
            {
                var cells = fields.Select(k => (string)item.Attribute(k) ?? "").ToArray();
                if (!DateTime.TryParse(cells[0],out var time)) continue;
                cells[0] = time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
                if (!changes)
                    cells[6] = cells[6] switch {
                        "Denied" => T("Запрещено",cells[6]), "Bad quality" => T("Нет Good",cells[6]),
                        "Changed" => T("Изменилось",cells[6]), "Exception" => T("Ошибка",cells[6]), _ => cells[6] };
                if (!cells.Any(c => c.IndexOf(filter.Text,StringComparison.OrdinalIgnoreCase)>=0)) continue;
                int index = grid.Rows.Add(cells);
                grid.Rows[index].DefaultCellStyle.BackColor = changes ? SystemColors.Window : cells[6] == "Good" ? Color.Honeydew :
                    cells[6] == "Requested" ? SystemColors.Window : Color.MistyRose;
            }
        }
        async Task Reload()
        {
            refresh.Enabled = false;
            try
            {
                var result = await load();
                if (form.IsDisposed) return;
                if (result.Name != "writes") throw new InvalidOperationException(result.Value);
                entries = result;
                Fill();
            }
            catch (Exception ex) { if (!form.IsDisposed) MessageBox.Show(form,ex.Message,form.Text); }
            finally { if (!form.IsDisposed) refresh.Enabled = true; }
        }
        refresh.Click += async (_,_) => await Reload();
        filter.TextChanged += (_,_) => Fill();
        view.SelectedIndexChanged += (_,_) => Fill();
        form.Shown += async (_,_) => await Reload();
        form.ShowDialog(owner);
    }
}
