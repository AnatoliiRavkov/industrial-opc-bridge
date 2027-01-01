using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private void CompareTiaDb()
    {
        if (selected < 0 || SelectedProtocol != "S7" || runtime != null || busy || probingDevice) return;
        using var file = new OpenFileDialog { Filter = "TIA Portal XML (*.xml)|*.xml" };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var current = ReadTagGrid();
            var imported = TiaDbImport.Import(file.FileName, ActiveTable);
            var changes = TiaDbComparison.Compare(current, imported.tags, imported.skipped == 0);
            using var dialog = new Form { Text = UiLanguage.T("Сравнение DB с TIA Portal", "Compare DB with TIA Portal"),
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(970, 500), Font = Font };
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            };
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Apply", HeaderText = "", FillWeight = 7 });
            void Column(string title, int weight) => grid.Columns.Add(new DataGridViewTextBoxColumn
                { HeaderText = title, FillWeight = weight, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            Column(UiLanguage.T("Тег", "Tag"), 25);
            Column(UiLanguage.T("Старый адрес и тип", "Old address and type"), 27);
            Column(UiLanguage.T("Новый адрес и тип", "New address and type"), 27);
            Column(UiLanguage.T("Изменение", "Change"), 20);
            string Describe(TagConfiguration tag) => tag == null ? "—" :
                $"{TagAddress.Format("S7", tag)} · {TagCodec.Resolve(new DeviceConfiguration { Mode = "S7" }, tag)}" +
                (tag.DataType == TagDataType.String ? $"[{tag.StringLength}]" : "");
            foreach (var change in changes)
            {
                var text = change.Before == null ? UiLanguage.T("Добавлен", "Added") : change.After == null
                    ? UiLanguage.T("Нет в экспорте", "Absent from export") : change.WritableTypeChange
                    ? UiLanguage.T("Тип изменён, запись разрешена", "Type changed, writes enabled")
                    : UiLanguage.T("Изменён", "Changed");
                var index = grid.Rows.Add(false, (change.After ?? change.Before).Name, Describe(change.Before), Describe(change.After), text);
                grid.Rows[index].Tag = change;
                if (change.WritableTypeChange) grid.Rows[index].DefaultCellStyle.BackColor = Color.LemonChiffon;
            }

            var header = new Label { Dock = DockStyle.Top, Height = 54, Padding = new Padding(8), Text =
                UiLanguage.T($"DB{imported.tags[0].DataBlock} · Изменений: {changes.Length}. Отметьте нужные строки.",
                    $"DB{imported.tags[0].DataBlock} · Changes: {changes.Length}. Check the rows to apply.") +
                (imported.skipped == 0 ? "" : Environment.NewLine +
                    UiLanguage.T($"Пропущено полей: {imported.skipped}. Удаление скрыто для неполного экспорта.",
                        $"Fields skipped: {imported.skipped}. Removals are hidden for an incomplete export.")) };
            var apply = new Button { Text = UiLanguage.T("Применить отмеченные", "Apply checked"), AutoSize = true, Enabled = false };
            var close = new Button { Text = UiLanguage.T("Отмена", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
            footer.Controls.AddRange(new Control[] { close, apply });
            dialog.Controls.AddRange(new Control[] { grid, header, footer });
            dialog.CancelButton = close;
            TagConfiguration[] result = null;
            grid.CurrentCellDirtyStateChanged += (_, _) =>
            {
                if (grid.IsCurrentCellDirty && grid.CurrentCell?.ColumnIndex == 0)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += (_, _) => apply.Enabled = grid.Rows.Cast<DataGridViewRow>().Any(row => row.Cells[0].Value is true);
            apply.Click += (_, _) =>
            {
                grid.EndEdit();
                var chosen = grid.Rows.Cast<DataGridViewRow>().Where(row => row.Cells[0].Value is true)
                    .Select(row => (TiaDbComparison.Change)row.Tag).ToArray();
                if (chosen.Length == 0) return;
                if (chosen.Any(change => change.WritableTypeChange) && MessageBox.Show(dialog,
                    UiLanguage.T("Вы изменяете тип тега, для которого разрешена запись. Разрешение сохранится. Применить изменения?",
                        "You are changing the type of a writable tag. Write permission will be retained. Apply changes?"),
                    dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                try { result = TiaDbComparison.Apply(current, chosen); dialog.DialogResult = DialogResult.OK; }
                catch (FormatException error) { MessageBox.Show(dialog, error.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            ShowTags(result);
            FilterTags();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or XmlException or ArgumentException)
        {
            MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
