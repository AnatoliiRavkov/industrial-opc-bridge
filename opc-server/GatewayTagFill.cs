using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private int fillRow = -1, fillOrigin;
    private string fillColumn;
    private const int FillSize = 9;
    private bool CanFillTags => runtime == null && !busy && SelectedProtocol != DlmsDriver.Protocol && !Drivers.UsesSymbol(SelectedProtocol) && tags.CurrentRow?.IsNewRow == false &&
        tags.CurrentCell?.OwningColumn.Name is "Name" or "Address";
    private bool CanDeleteTagRows => runtime == null && !busy && tags.SelectedRows.Cast<DataGridViewRow>().Any(row => !row.IsNewRow);

    private static Rectangle FillHandle(Rectangle cell) =>
        new(cell.Right - FillSize - 1, cell.Bottom - FillSize - 1, FillSize, FillSize);

    private bool OverFillHandle(Point location)
    {
        var cell = tags.CurrentCell;
        return CanFillTags && cell != null && !tags.IsCurrentCellInEditMode &&
            FillHandle(tags.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, false)).Contains(location);
    }

    private void WireTagFill()
    {
        var context = new ContextMenuStrip();
        var processing = context.Items.Add(UiLanguage.T("Параметры тега…", "Tag settings…"));
        DataGridViewRow clickedRow = null;
        DataGridViewRow settingsRow = null;
        processing.Click += (_,_) => EditProcessing(settingsRow);
        var plan = context.Items.Add(UiLanguage.T("Группы и план опроса…", "Scan groups and read plan…"));
        plan.Click += (_,_) => ShowPollPlan();
        tags.CellMouseDown += (_,e) =>
        {
            clickedRow = e.Button == MouseButtons.Right && e.RowIndex >= 0 ? tags.Rows[e.RowIndex] : null;
            if (clickedRow != null && e.ColumnIndex >= 0 &&
                !tags.Rows[e.RowIndex].Cells[e.ColumnIndex].Selected)
                tags.CurrentCell = tags.Rows[e.RowIndex].Cells[e.ColumnIndex];
        };
        context.Items.Add(new ToolStripSeparator());
        var paste = context.Items.Add(UiLanguage.T("Вставить", "Paste"));
        var fill = context.Items.Add(UiLanguage.T("Продолжить ряд…", "Fill series…"));
        var delete = context.Items.Add(UiLanguage.T("Удалить выделенные строки", "Delete selected rows"));
        fill.Click += (_, _) => AskFillCount();
        paste.Click += (_, _) => PasteTagClipboard();
        tags.PasteRequested = PasteTagClipboard;
        delete.Click += (_, _) => DeleteSelectedTagRows();
        context.Opening += (_, e) =>
        {
            fill.Enabled = CanFillTags;
            delete.Enabled = CanDeleteTagRows;
            paste.Enabled = CanPasteTags;
            settingsRow = clickedRow ?? tags.CurrentRow;
            clickedRow = null;
            processing.Enabled = runtime == null && !busy && settingsRow?.IsNewRow==false;
            plan.Enabled = CanShowPollPlan;
            e.Cancel = !plan.Enabled && !processing.Enabled && !fill.Enabled && !delete.Enabled && !paste.Enabled;
        };
        tags.ContextMenuStrip = context;
        tags.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Delete || !CanDeleteTagRows) return;
            e.SuppressKeyPress = true;
            DeleteSelectedTagRows();
        };
        tags.CurrentCellChanged += (_, _) => tags.Invalidate();
        tags.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || !CanFillTags || tags.CurrentCellAddress.X != e.ColumnIndex ||
                tags.CurrentCellAddress.Y != e.RowIndex || tags.IsCurrentCellInEditMode) return;
            if (!e.Handled) e.Paint(e.ClipBounds, e.PaintParts);
            using var brush = new SolidBrush(Accent);
            e.Graphics.FillRectangle(brush, FillHandle(e.CellBounds));
            e.Handled = true;
        };
        tags.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !OverFillHandle(e.Location)) return;
            fillRow = tags.CurrentCell.RowIndex;
            fillColumn = tags.CurrentCell.OwningColumn.Name;
            fillOrigin = e.Y;
            tags.Capture = true;
        };
        tags.CellBeginEdit += (_, e) => { if (fillRow >= 0) e.Cancel = true; };
        tags.MouseMove += (_, e) =>
        {
            tags.Cursor = fillRow >= 0 || OverFillHandle(e.Location) ? Cursors.Cross : Cursors.Default;
            if (fillRow < 0) return;
            var count = FillDistance(e.Y);
            status.Text = UiLanguage.T($"Продолжить ряд на {count} строк.", $"Fill series across {count} rows.");
        };
        tags.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || fillRow < 0) return;
            var row = fillRow;
            var count = FillDistance(e.Y);
            var column = fillColumn;
            fillRow = -1;
            tags.Capture = false;
            tags.Cursor = Cursors.Default;
            if (count != 0) FillTags(row, count, column);
        };
    }

    private int FillDistance(int y)
    {
        var target = tags.HitTest(tags.RowHeadersWidth + 5, y);
        if (target.RowIndex >= fillRow && !tags.Rows[target.RowIndex].IsNewRow)
            return Math.Min(1000, tags.Rows.Cast<DataGridViewRow>().Count(row => row.Visible && row.Index > fillRow && row.Index <= target.RowIndex));
        var height = tags.RowTemplate.Height;
        return Math.Max(0, Math.Min(1000, (y - fillOrigin + height - 1) / height));
    }

    private void DeleteSelectedTagRows()
    {
        if (!CanDeleteTagRows) return;
        tags.EndEdit();
        var selectedRows = tags.SelectedRows.Cast<DataGridViewRow>()
            .Where(row => !row.IsNewRow).OrderByDescending(row => row.Index).ToArray();
        foreach (var row in selectedRows) tags.Rows.Remove(row);
        status.Text = UiLanguage.T($"Удалено строк: {selectedRows.Length}.", $"Rows deleted: {selectedRows.Length}.");
    }

    private void AskFillCount()
    {
        if (!CanFillTags) return;
        var row = tags.CurrentRow.Index;
        var column = tags.CurrentCell.OwningColumn.Name;
        using var dialog = new Form
        {
            Text = UiLanguage.T("Продолжить ряд", "Fill series"), StartPosition = FormStartPosition.CenterParent,
            Font = Font, ClientSize = new Size(315, 100), FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false,
        };
        var label = new Label { Text = UiLanguage.T("Заполнить строк", "Rows to fill"), Left = 12, Top = 17, AutoSize = true };
        var input = new NumericUpDown { Left = 180, Top = 13, Width = 121, Minimum = 1, Maximum = 1000, Value = 10 };
        var ok = new Button { Text = UiLanguage.T("Заполнить", "Fill"), Left = 130, Top = 57, Width = 80, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = UiLanguage.T("Отмена", "Cancel"), Left = 221, Top = 57, Width = 80, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange(new Control[] { label, input, ok, cancel });
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) == DialogResult.OK) FillTags(row, (int)input.Value, column);
    }

    private void FillTags(int row, int count, string column)
    {
        try
        {
            var items = ReadTagGrid();
            if (row < 0 || row >= items.Length) return;
            var targets = tags.Rows.Cast<DataGridViewRow>()
                .Where(next => next.Visible && !next.IsNewRow && next.Index > row).Take(count).ToArray();
            var changingNames = column == "Name";
            var replacing = new HashSet<int>(targets.Select(target => target.Index));
            var names = new HashSet<string>(items.Where((_, index) => !changingNames || !replacing.Contains(index))
                .Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
            var seed = items[row];
            var changes = new object[targets.Length];
            var addressNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var series = TagAddress.SeriesNames(seed.Name).GetEnumerator();
            for (var index = 0; index < targets.Length; index++)
            {
                if (changingNames)
                {
                    do { series.MoveNext(); } while (!names.Add(series.Current));
                    changes[index] = series.Current;
                    continue;
                }
                var tag = items[targets[index].Index].Copy();
                if (!TagAddress.Advance(SelectedProtocol, seed, tag, index + 1))
                    throw new FormatException(UiLanguage.T("Достигнут предел адресов.", "Address limit reached."));
                TagCsv.Validate(tag, SelectedProtocol == "S7", addressNames, SelectedProtocol == "FINS/UDP",
                    SelectedProtocol == McDriver.Protocol, SelectedProtocol == MbusDriver.Protocol, SelectedProtocol == Iec104Driver.Protocol);
                changes[index] = TagCells(tag)[tags.Columns["Address"].Index];
            }
            var added = TagAddress.Extend(SelectedProtocol, seed, count - targets.Length, names, targets.Length + 1);
            for (var index = 0; index < targets.Length; index++) targets[index].Cells[column].Value = changes[index];
            var insertion = targets.Length == 0 ? row + 1 : targets[targets.Length - 1].Index + 1;
            foreach (var tag in added) tags.Rows.Insert(insertion++, TagCells(tag));
            FilterTags();
            status.Text = UiLanguage.T($"Обновлено: {targets.Length}. Добавлено: {added.Length}.",
                $"Updated: {targets.Length}. Added: {added.Length}.");
            if (targets.Length + added.Length < count) status.Text += UiLanguage.T(" Достигнут предел адресов.", " Address limit reached.");
        }
        catch (Exception error) when (error is FormatException || error is InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
