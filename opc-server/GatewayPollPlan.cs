using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private bool CanShowPollPlan => selected >= 0 && !busy && !probingDevice &&
        SelectedProtocol != MbusDriver.Protocol && SelectedProtocol != Iec104Driver.Protocol &&
        !(SelectedProtocol == SiemensUaDriver.Protocol && siemensSubscribe.Checked);

    private void ShowPollPlan()
    {
        if (!CanShowPollPlan || !tags.EndEdit()) return;
        string T(string ru, string en) => UiLanguage.T(ru, en);
        var title = T("Группы и план опроса", "Scan groups and read plan");
        try
        {
            var editing = runtime == null;
            var device = editing ? GetConfiguration() : devices[selected];
            var original = device.Tags;
            var selectedRows = tags.SelectedCells.Cast<DataGridViewCell>()
                .Where(c => c.Visible && !c.OwningRow.IsNewRow)
                .Select(c => c.RowIndex).Distinct().OrderBy(i => i).ToArray();
            if (selectedRows.Length == 0 && tags.CurrentRow?.IsNewRow == false)
                selectedRows = new[] { tags.CurrentRow.Index };
            var s7 = device.Mode == "S7";
            var modbus = Drivers.IsModbus(device.Mode);
            var first = selectedRows.Length == 0 ? null : original[selectedRows[0]];
            using var dialog = new Form {
                Text = $"{title} — {device.Name}", Font = Font, StartPosition = FormStartPosition.CenterParent,
                MinimumSize = new Size(760, 460), ClientSize = new Size(980, 540), ShowInTaskbar = false
            };
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 6 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i=0; i<6; i++) root.RowStyles.Add(i==3 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(root);
            var header = new Label { AutoSize = true, ForeColor = Navy, Padding = new Padding(3,5,3,6) };
            root.Controls.Add(header,0,0);
            var form = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Visible = editing };
            root.Controls.Add(form,0,1);
            void Field(string label, Control control)
            {
                form.Controls.Add(new Label { AutoSize = true, Margin = new Padding(4,7,1,0), Text = label });
                form.Controls.Add(control);
            }
            var group = new ComboBox { Width = 150, MaxLength = 60, Text = first?.ScanGroup ?? "" };
            group.Items.AddRange(original.Select(t => t.ScanGroup).Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToArray());
            var period = new NumericUpDown { Width=88, Minimum=0, Maximum=3600000, Value=first?.ScanMs ?? 0 };
            var gap = new NumericUpDown { Width=52, Minimum=0, Maximum=32, Value=first?.ReadGap ?? 0 };
            Field(T("Группа","Group"),group);
            Field(T("Период, мс","Period, ms"),period);
            if (s7 || modbus) Field(T("Промежуток","Gap"),gap);
            var scope = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, Width=185 };
            scope.Items.AddRange(new object[] {
                T($"Выделено тегов — {selectedRows.Length}",$"Selected tags — {selectedRows.Length}"),
                T("Вся указанная группа","Entire named group") });
            scope.SelectedIndex=0;
            form.Controls.Add(scope);
            var preview = new Button { Text=T("Предпросмотр","Preview"), AutoSize=true };
            form.Controls.Add(preview);
            var info = new Label { AutoSize=true, ForeColor=Muted, Padding=new Padding(3,2,3,6),
                Text = editing ? T("Пустое имя снимает группу. 0 мс — период устройства. Для смены периода группы выберите всю группу.",
                    "Clear the name to ungroup. 0 ms uses device timing. Select the entire group to change its period.")
                    : T("План на момент запуска. Фактическое число запросов может отличаться.","Plan at startup. Actual request counts may vary.") };
            root.Controls.Add(info,0,2);
            var grid = new DataGridView {
                Dock=DockStyle.Fill, ReadOnly=true, AllowUserToAddRows=false, AllowUserToDeleteRows=false,
                AllowUserToResizeRows=false, RowHeadersVisible=false, BackgroundColor=Color.White,
                SelectionMode=DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None,
                ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
            };
            grid.RowTemplate.Height=23;
            void Column(string name, int width) => grid.Columns.Add(new DataGridViewTextBoxColumn {
                HeaderText=name, Width=width, SortMode=DataGridViewColumnSortMode.NotSortable });
            Column(T("Группа","Group"),115);
            Column(T("мс","ms"),70);
            Column(T("Область","Area"),105);
            Column(s7 ? T("Байты","Bytes") : T("Адреса","Addresses"),125);
            Column(T("Тегов","Tags"),60);
            Column(T("Лишних","Extra"),70);
            Column(T("Причина разделения","Split reason"),175);
            Column(T("Имена тегов","Tag names"),280);
            root.Controls.Add(grid,0,3);
            var hint = new Label { AutoSize=true, ForeColor=Muted, Padding=new Padding(3,4,3,4) };
            root.Controls.Add(hint,0,4);
            var commands = new FlowLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, FlowDirection=FlowDirection.RightToLeft };
            root.Controls.Add(commands,0,5);
            var close = new Button { Text=editing ? T("Отмена","Cancel") : T("Закрыть","Close"), AutoSize=true, DialogResult=DialogResult.Cancel };
            var apply = new Button { Text=T("Применить","Apply"), AutoSize=true, Visible=editing, Enabled=false };
            var copy = new Button { Text=T("Копировать план","Copy plan"), AutoSize=true };
            commands.Controls.AddRange(new Control[] { close, apply, copy });
            dialog.CancelButton=close;
            copy.Click += (_,_) => {
                try {
                    grid.SelectAll();
                    var data=grid.GetClipboardContent();
                    if (data!=null) Clipboard.SetDataObject(data,true);
                } catch (System.Runtime.InteropServices.ExternalException ex) { MessageBox.Show(dialog,ex.Message,title); }
            };
            TagConfiguration[] draft = null;
            void Render(TagConfiguration[] rows)
            {
                // The running configuration is never modified by this window.
                var plan = new DeviceConfiguration { Mode=device.Mode, Interval=device.Interval, Tags=rows };
                var blocks = PollBlock.Build(plan).Where(b=>b.Tags.Length>0 && TagProcessing.Timed(device,rows[b.Tags[0]])).ToArray();
                var rate = blocks.Sum(b=>1000d/TagProcessing.Period(device,rows[b.Tags[0]]));
                var count = blocks.Sum(b=>b.Tags.Length);
                header.Text = T($"Опрос по таймеру · тегов {count} · блоков {blocks.Length} · план {rate:0.##} блоков/с",
                    $"Timed polling · {count} tags · {blocks.Length} blocks · planned {rate:0.##} blocks/s");
                grid.Rows.Clear();
                foreach (var b in blocks)
                {
                    var tag=rows[b.Tags[0]];
                    var area=s7 ? (tag.S7Area==S7Area.DB ? $"DB{tag.DataBlock}" : tag.S7Area.ToString()) :
                        modbus ? new[]{"","01 Coils","02 Discrete","03 Holding","04 Input"}[tag.Function] :
                        device.Mode=="FINS/UDP" ? tag.FinsArea.ToString() :
                        device.Mode==McDriver.Protocol ? tag.McArea.ToString() : device.Mode;
                    var address=Drivers.UsesSymbol(device.Mode) ? tag.Symbol :
                        device.Mode==DlmsDriver.Protocol ? tag.DlmsObis : $"{b.Start}–{b.Start+b.Quantity-1}";
                    var names=string.Join(", ",b.Tags.Select(i=>s7 ? $"{rows[i].Name} [{TagCsv.S7Address(rows[i])}]" : rows[i].Name));
                    var row=grid.Rows.Add(string.IsNullOrEmpty(tag.ScanGroup) ? "—" : tag.ScanGroup,
                        TagProcessing.Period(device,tag),area,address,b.Tags.Length,b.ExtraAddresses,
                        string.IsNullOrEmpty(b.SplitReason) ? T("Отдельный тег","Single tag") : b.SplitReason,names);
                    if (b.ExtraAddresses>0) grid.Rows[row].DefaultCellStyle.BackColor=Color.LemonChiffon;
                }
                hint.Text = s7 || modbus ? T("Жёлтый блок читает промежуточные адреса. Промежуток 0 отключает такое чтение. Единицы — байты S7, регистры или биты Modbus.",
                    "Yellow blocks read extra addresses. A gap of 0 disables this. Units are S7 bytes, Modbus registers or bits.")
                    : T("Учитываются только теги с циклическим чтением.","Only periodically polled tags are included.");
            }
            group.SelectedIndexChanged += (_,_) => {
                var sample=original.FirstOrDefault(t=>string.Equals(t.ScanGroup,group.Text,StringComparison.OrdinalIgnoreCase));
                if (sample!=null) { period.Value=sample.ScanMs; gap.Value=sample.ReadGap; }
            };
            void Reset(object sender,EventArgs args) {
                apply.Enabled=false;
                if (draft!=null) { draft=null; Render(original); }
            }
            group.TextChanged+=Reset; scope.SelectedIndexChanged+=Reset; period.ValueChanged+=Reset; gap.ValueChanged+=Reset;
            group.TextChanged+=(_,_) => { if (string.IsNullOrWhiteSpace(group.Text)) gap.Value=0; };
            preview.Click += (_,_) => {
                try {
                    var name=group.Text.Trim();
                    var indices = scope.SelectedIndex==0 ? selectedRows : Enumerable.Range(0,original.Length)
                        .Where(i=>name.Length>0 && string.Equals(original[i].ScanGroup,name,StringComparison.OrdinalIgnoreCase)).ToArray();
                    draft=PollBlock.Assign(device,indices,name,(int)period.Value,(int)gap.Value);
                    Render(draft);
                    header.Text+=T($" · выбрано {indices.Length}",$" · selected {indices.Length}");
                    apply.Enabled=true;
                } catch (FormatException ex) { apply.Enabled=false; MessageBox.Show(dialog,ex.Message,title); }
            };
            apply.Click += (_,_) => { if (draft!=null) dialog.DialogResult=DialogResult.OK; };
            Render(original);
            if (dialog.ShowDialog(this)!=DialogResult.OK || !editing || draft==null) return;
            for (int i=0; i<draft.Length; i++) {
                if (draft[i].ScanGroup==original[i].ScanGroup && draft[i].ScanMs==original[i].ScanMs &&
                    draft[i].ReadGap==original[i].ReadGap) continue;
                tags.Rows[i].Cells["Processing"].Value=draft[i];
                tags.InvalidateRow(i);
            }
            status.Text=T("Группы опроса обновлены. Сохраните проект.","Scan groups updated. Save the project.");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
        {
            MessageBox.Show(this,ex.Message,title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
}
