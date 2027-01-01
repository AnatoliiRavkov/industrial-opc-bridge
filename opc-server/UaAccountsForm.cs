using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static ModbusOpcServer.UiLanguage;

namespace ModbusOpcServer;

internal sealed class UaAccountsForm : Form
{
    private readonly List<UaAccount> users;
    private readonly ListBox list = new() { Dock=DockStyle.Fill,DisplayMember="Name" };
    private readonly CheckBox required = new() { AutoSize=true,Text=T("Требовать логин и пароль · SignAndEncrypt","Require username and password · SignAndEncrypt") };
    private readonly CheckBox enabled = new() { AutoSize=true,Text=T("Активен","Enabled") };
    private readonly DataGridView grid = new() { Dock=DockStyle.Fill,RowHeadersVisible=false,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,BackgroundColor=SystemColors.Window,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
        EditMode=DataGridViewEditMode.EditOnEnter };
    private readonly Button remove = new() { Text=T("Удалить","Remove"),AutoSize=true };
    private readonly Button password = new() { Text=T("Сменить пароль…","Change password…"),AutoSize=true };
    private readonly string inherit = T("Как у устройства","Inherit from device");
    private readonly string[] options = { T("Нет доступа","No access"),T("Чтение","Read"),T("Чтение и запись","Read and write") };
    private UaAccount selected;
    internal UaAccount[] Accounts => users.ToArray();
    internal bool Required => required.Checked;

    internal UaAccountsForm(GatewayProject project)
    {
        users = (project.UaUsers ?? Array.Empty<UaAccount>()).Select(a => new UaAccount {
            Name=a.Name,Enabled=a.Enabled,PasswordSalt=a.PasswordSalt,PasswordVerifier=a.PasswordVerifier,Grants=a.Grants
        }).ToList();
        Text = T("Пользователи OPC UA","OPC UA users");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(890,540);
        MinimumSize = new Size(790,440);
        Padding = new Padding(10);
        required.Checked = project.RequireUaLogin;
        var split = new SplitContainer { Dock=DockStyle.Fill,Width=860,SplitterDistance=204 };
        var header = new FlowLayoutPanel { Dock=DockStyle.Top,Height=34 };
        header.Controls.AddRange(new Control[] { required,enabled,password });
        var buttons = new FlowLayoutPanel { Dock=DockStyle.Bottom,Height=36 };
        var add = new Button { Text=T("Добавить…","Add…"),AutoSize=true };
        buttons.Controls.AddRange(new Control[] { add,remove });
        split.Panel1.Controls.Add(list);
        split.Panel1.Controls.Add(buttons);
        split.Panel2.Controls.Add(grid);
        var save = new Button { Text=T("Применить","Apply"),AutoSize=true };
        var cancel = new Button { Text=T("Отмена","Cancel"),DialogResult=DialogResult.Cancel,AutoSize=true };
        var footer = new FlowLayoutPanel { Dock=DockStyle.Bottom,Height=36,FlowDirection=FlowDirection.RightToLeft };
        footer.Controls.AddRange(new Control[] { cancel,save });
        var note = new Label { Dock=DockStyle.Bottom,Height=54,TextAlign=ContentAlignment.MiddleLeft };
        void Explain() => note.Text = !required.Checked
            ? T("Анонимный вход включён. Список пользователей и ограничения таблиц не действуют.",
                "Anonymous access is enabled. User and table permissions are inactive.")
            : T("Права таблицы заменяют права устройства. Для записи также нужны разрешения на теге, в сетевых настройках и в правах записи компьютера.",
                "Table permissions override device permissions. Writing also requires tag, network and computer write permissions.");
        required.CheckedChanged += (_,_) => Explain();
        Explain();
        Controls.Add(split);
        Controls.Add(header);
        Controls.Add(note);
        Controls.Add(footer);
        CancelButton = cancel;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=T("Устройство","Device"),ReadOnly=true,SortMode=DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=T("Таблица","Table"),ReadOnly=true,SortMode=DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewComboBoxColumn { HeaderText=T("Доступ","Access"),FlatStyle=FlatStyle.Flat });
        foreach (var d in project.Devices)
        {
            void AddRow(string table)
            {
                var row = grid.Rows[grid.Rows.Add()];
                row.Tag = (d.Name,table);
                row.Cells[0].Value = d.Name;
                row.Cells[1].Value = table == null ? T("По умолчанию","Default") : table == "" ? T("Без таблицы","Ungrouped") : table;
                var combo = (DataGridViewComboBoxCell)row.Cells[2];
                if (table != null) combo.Items.Add(inherit);
                else row.DefaultCellStyle.BackColor = Color.AliceBlue;
                combo.Items.AddRange(options);
            }
            AddRow(null);
            AddRow("");
            foreach (var table in d.TagTables ?? Array.Empty<string>()) AddRow(table);
        }
        grid.CurrentCellDirtyStateChanged += (_,_) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        list.SelectedIndexChanged += (_,_) => { Store(); ShowUser(); };
        add.Click += (_,_) => EditPassword(null);
        password.Click += (_,_) => EditPassword(selected);
        remove.Click += (_,_) =>
        {
            if (selected == null || MessageBox.Show(this,T("Удалить пользователя ","Remove user ") + selected.Name + "?",Text,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            users.Remove(selected);
            list.Items.Remove(selected);
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            ShowUser();
        };
        save.Click += (_,_) =>
        {
            try
            {
                Store();
                _ = new UaAccounts(new GatewayProject { Devices=project.Devices,NetworkEnabled=project.NetworkEnabled, RequireUaLogin=Required, UaUsers=Accounts });
                if (project.RequireUaLogin && !Required && MessageBox.Show(this,T("Разрешить анонимный вход без ограничений по таблицам?",
                    "Allow anonymous access without table restrictions?"),Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,Text); }
        };
        foreach (var item in users) list.Items.Add(item);
        if (users.Count > 0) list.SelectedIndex = 0;
        ShowUser();
    }

    private void Store()
    {
        if (selected == null) return;
        grid.EndEdit();
        selected.Enabled = enabled.Checked;
        var grants = new List<UaGrant>();
        foreach (DataGridViewRow row in grid.Rows)
        {
            var (device,table) = ((string,string))row.Tag;
            var text = (string)row.Cells[2].Value;
            if (text == inherit) continue;
            int index = Array.IndexOf(options,text);
            if (index < 0) throw new InvalidOperationException("Invalid permission");
            if (table != null || index != 0) grants.Add(new UaGrant { Device=device,Table=table,Right=(UaRight)index });
        }
        selected.Grants = grants.ToArray();
    }

    private void ShowUser()
    {
        selected = list.SelectedItem as UaAccount;
        remove.Enabled = password.Enabled = grid.Enabled = enabled.Enabled = selected != null;
        enabled.Checked = selected?.Enabled == true;
        foreach (DataGridViewRow row in grid.Rows)
        {
            var (device,table) = ((string,string))row.Tag;
            var grant = selected?.Grants.FirstOrDefault(g => string.Equals(g.Device,device,StringComparison.OrdinalIgnoreCase) &&
                string.Equals(g.Table,table,StringComparison.OrdinalIgnoreCase));
            row.Cells[2].Value = grant != null ? options[(int)grant.Right] : table == null ? options[0] : inherit;
        }
    }

    private void EditPassword(UaAccount existing)
    {
        using var dialog = new Form { Text=Text,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(420,214),
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=Font };
        var name = new TextBox { Left=164,Top=16,Width=240,MaxLength=64,Text=existing?.Name ?? "",ReadOnly=existing!=null };
        var pass = new TextBox { Left=164,Top=54,Width=240,MaxLength=128,UseSystemPasswordChar=true };
        var again = new TextBox { Left=164,Top=92,Width=240,MaxLength=128,UseSystemPasswordChar=true };
        var ok = new Button { Text="OK",Left=224,Top=170,Width=84 };
        var cancel = new Button { Text=T("Отмена","Cancel"),Left=314,Top=170,Width=90,DialogResult=DialogResult.Cancel };
        dialog.Controls.AddRange(new Control[] { name,pass,again,ok,cancel,
            new Label { Left=14,Top=19,Width=144,Text=T("Логин","Username") },
            new Label { Left=14,Top=57,Width=144,Text=T("Пароль","Password") },
            new Label { Left=14,Top=95,Width=144,Text=T("Повторите пароль","Repeat password") },
            new Label { Left=14,Top=130,Width=390,Text=T("Пароль от 12 до 128 символов.","Use 12 to 128 characters.") } });
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        dialog.FormClosing += (_,e) => e.Cancel = !ok.Enabled;
        ok.Click += async (_,_) =>
        {
            try
            {
                var login = name.Text.Trim();
                if (login.Length == 0 || login.Any(char.IsControl) || users.Any(u => u != existing && u.Name == login))
                    throw new ArgumentException(T("Введите уникальный логин.","Enter a unique username."));
                string secret = pass.Text;
                if (secret != again.Text) throw new ArgumentException(T("Пароли не совпадают.","Passwords do not match."));
                var user = existing ?? new UaAccount { Name=login };
                ok.Enabled = cancel.Enabled = pass.Enabled = again.Enabled = name.Enabled = false;
                await Task.Run(() => user.SetPassword(secret));
                if (existing == null)
                {
                    users.Add(user);
                    list.Items.Add(user);
                    list.SelectedItem = user;
                }
                ok.Enabled = true;
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { MessageBox.Show(dialog,ex.Message,Text); }
            finally { ok.Enabled = cancel.Enabled = pass.Enabled = again.Enabled = name.Enabled = true; }
        };
        dialog.ShowDialog(this);
    }
}
