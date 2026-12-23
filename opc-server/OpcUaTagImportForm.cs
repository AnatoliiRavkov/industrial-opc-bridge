using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed class OpcUaTagImportForm : Form
{
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    private readonly Button add = new() { AutoSize = true, Enabled = false, Text = UiLanguage.T("Добавить отмеченные", "Add checked") };
    private readonly Label report = new() { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 4, 8, 0) };
    private readonly TextBox search = new() { Width = 280 };
    private readonly TextBox table = new() { Width = 190 };
    private readonly HashSet<string> existingNames;
    private readonly HashSet<string> existingNodes;
    private bool busy;
    internal TagConfiguration[] SelectedTags { get; private set; }

    internal OpcUaTagImportForm(DeviceConfiguration device, TagConfiguration[] existing, string targetTable)
    {
        existingNames = new HashSet<string>(existing.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
        existingNodes = new HashSet<string>(existing.Select(tag => tag.Symbol), StringComparer.Ordinal);
        Text = UiLanguage.T("Импорт тегов Siemens OPC UA", "Import Siemens OPC UA tags");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(850, 490);
        MinimumSize = new Size(700, 360);
        ShowInTaskbar = false;
        MinimizeBox = false;
        table.Text = targetTable == "" ? UiLanguage.T("Основная", "Default") : targetTable ?? "";
        table.ReadOnly = targetTable != null;
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "", FillWeight = 9, MinimumWidth = 32 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = UiLanguage.T("Имя", "Name"), FillWeight = 42 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Symbol", HeaderText = "Node ID", ReadOnly = true, FillWeight = 62 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Type", HeaderText = UiLanguage.T("Тип", "Type"), ReadOnly = true, FillWeight = 17 });
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        var browse = new Button { AutoSize = true, Text = UiLanguage.T("Обновить список", "Refresh list") };
        var read = new Button { AutoSize = true, Text = UiLanguage.T("Прочитать строку", "Read row") };
        var close = new Button { AutoSize = true, Text = UiLanguage.T("Закрыть", "Close"), DialogResult = DialogResult.Cancel };
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 45, Padding = new Padding(6) };
        header.Controls.AddRange(new Control[] { browse, new Label { Text = UiLanguage.T("Поиск", "Search"), AutoSize = true },
            search, new Label { Text = UiLanguage.T("Таблица", "Table"), AutoSize = true }, table });
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 43, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange(new Control[] { close, add, read });
        Controls.AddRange(new Control[] { grid, header, report, footer });
        CancelButton = close;
        FormClosing += (_, args) => args.Cancel = busy;
        search.TextChanged += (_, _) =>
        {
            grid.EndEdit();
            grid.CurrentCell = null;
            foreach (DataGridViewRow row in grid.Rows)
                row.Visible = NameOf(row).IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    ((TagConfiguration)row.Tag).Symbol.IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) >= 0;
        };
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell?.ColumnIndex == 0)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += (_, _) => { if (!busy) ValidateRows(); };
        add.Click += (_, _) =>
        {
            grid.EndEdit();
            if (!ValidateRows()) return;
            SelectedTags = CheckedRows().Select(row =>
            {
                var tag = ((TagConfiguration)row.Tag).Copy();
                tag.Name = NameOf(row);
                tag.Table = targetTable ?? table.Text.Trim();
                return tag;
            }).ToArray();
            DialogResult = DialogResult.OK;
        };
        read.Click += async (_, _) =>
        {
            if (grid.CurrentRow is not DataGridViewRow row) return;
            grid.EndEdit();
            var tag = ((TagConfiguration)row.Tag).Copy();
            tag.Name = NameOf(row);
            await Run(async () => report.Text = await Task.Run(() => DeviceSetupForm.ReadSample(device, tag)));
        };
        browse.Click += async (_, _) => await LoadNodes();
        Shown += async (_, _) => await LoadNodes();

        async Task LoadNodes()
        {
            await Run(async () =>
            {
                using var driver = new SiemensUaDriver(device);
                driver.SetTimeout(device.TimeoutMs);
                var tags = await driver.Browse();
                search.Clear();
                grid.Rows.Clear();
                foreach (var tag in tags.OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var index = grid.Rows.Add(false, NormalizeName(tag), tag.Symbol, tag.DataType);
                    grid.Rows[index].Tag = tag;
                }
                report.Text = UiLanguage.T($"Найдено тегов: {tags.Length}", $"Tags found: {tags.Length}");
            });
        }

        async Task Run(Func<Task> action)
        {
            busy = true;
            grid.Enabled = header.Enabled = footer.Enabled = false;
            report.ForeColor = SystemColors.ControlText;
            report.Text = UiLanguage.T("Подождите…", "Working…");
            try { await action(); }
            catch (Exception error) { report.Text = error.GetBaseException().Message; report.ForeColor = Color.Firebrick; }
            finally
            {
                busy = false;
                grid.Enabled = header.Enabled = footer.Enabled = true;
                ValidateRows();
            }
        }
    }

    private static string NormalizeName(TagConfiguration tag)
    {
        var source = string.IsNullOrWhiteSpace(tag.Name) ? tag.Symbol : tag.Name;
        return new string(source.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
    }

    private static string NameOf(DataGridViewRow row) => Convert.ToString(row.Cells["Name"].Value).Trim();
    private IEnumerable<DataGridViewRow> CheckedRows() =>
        grid.Rows.Cast<DataGridViewRow>().Where(row => row.Tag != null && row.Cells["Use"].Value is true);

    private bool ValidateRows()
    {
        var selected = CheckedRows().ToArray();
        var counts = selected.GroupBy(NameOf, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var nodes = selected.GroupBy(row => ((TagConfiguration)row.Tag).Symbol, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var hasErrors = false;
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Tag is not TagConfiguration tag) continue;
            var name = NameOf(row);
            var isChecked = row.Cells["Use"].Value is true;
            var duplicate = existingNames.Contains(name) ||
                counts.TryGetValue(name, out var count) && count > (isChecked ? 1 : 0);
            var hasNode = existingNodes.Contains(tag.Symbol) ||
                nodes.TryGetValue(tag.Symbol, out var nodeCount) && nodeCount > (isChecked ? 1 : 0);
            row.ErrorText = duplicate ? UiLanguage.T("Имя уже используется.", "Name already in use.")
                : hasNode ? UiLanguage.T("Узел уже добавлен.", "Node already added.")
                : name.Length == 0 ? UiLanguage.T("Укажите имя тега.", "Enter a tag name.") : "";
            row.DefaultCellStyle.BackColor = row.ErrorText.Length == 0 ? Color.Empty : Color.MistyRose;
            if (isChecked && row.ErrorText.Length != 0) hasErrors = true;
        }
        add.Enabled = !busy && selected.Length > 0 && !hasErrors;
        return add.Enabled;
    }
}